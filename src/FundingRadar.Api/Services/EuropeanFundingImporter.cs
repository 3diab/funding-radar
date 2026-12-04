#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Services;

public class EuropeanFundingImporter(HttpClient client, AppDbContext db, ILogger<EuropeanFundingImporter> logger)
{
    internal const string SourceName = "EU Funding & Tenders";
    private const string Search = "https://api.tech.ec.europa.eu/search-api/prod/rest/search?apiKey=SEDIA";
    private const string TopicPath = "https://ec.europa.eu/info/funding-tenders/opportunities/portal/screen/opportunities/topic-details/";
    private const string Filter = """
        {"bool":{"must":[{"terms":{"type":["1","2","8"]}},{"terms":{"status":["31094501","31094502"]}}]}}
        """;
    private static readonly string[] Queries =
    [
        "artificial intelligence", "generative AI", "extended reality", "immersive", "video games",
        "Gaussian splatting", "3D reconstruction", "digital twin", "spatial computing", "EIC Accelerator"
    ];

    public async Task<bool> ImportAsync(CancellationToken cancellationToken)
    {
        var batches = new ConcurrentBag<SearchResults>();
        await Parallel.ForEachAsync(Queries, new ParallelOptions
        {
            MaxDegreeOfParallelism = 3,
            CancellationToken = cancellationToken
        }, async (query, token) =>
        {
            try
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(Filter, Encoding.UTF8, "application/json"), "query");
                form.Add(new StringContent("[\"en\"]", Encoding.UTF8, "application/json"), "languages");
                using var response = await client.PostAsync(
                    $"{Search}&text={Uri.EscapeDataString(query)}&pageSize=35&pageNumber=1", form, token);
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<SearchResults>(token);
                if (result?.Results == null) throw new JsonException("EU:s söksvar saknar resultatlistan.");
                batches.Add(result);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "EU Funding & Tenders kunde inte sökas för {Query}.", query);
            }
        });

        if (batches.Count == 0) return false;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var candidates = batches.SelectMany(batch => batch.Results!)
            .Select(result => ToCandidate(result, today)).OfType<Candidate>()
            .DistinctBy(item => item.Url).ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157452)", cancellationToken);
        var stored = (await db.Opportunities.Where(o => o.SourceName == SourceName)
                .ToListAsync(cancellationToken)).ToDictionary(o => o.SourceUrl);
        foreach (var candidate in candidates)
        {
            if (!stored.TryGetValue(candidate.Url, out var item))
            {
                item = new Opportunity { SourceName = SourceName, SourceUrl = candidate.Url };
                db.Opportunities.Add(item);
            }

            item.Title = candidate.Title;
            item.Description = candidate.Description;
            item.OpensAt = candidate.Opening?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            item.Deadline = candidate.Deadline.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            item.DeadlineDateOnly = true;
            item.GrantAmount = candidate.Maximum;
            item.GrantMinimum = candidate.Minimum;
            item.GrantCurrency = candidate.Maximum.HasValue ? "EUR" : null;
            item.GrantIsEstimate = candidate.IsEstimate;
            item.FundingRate = candidate.Rate;
            item.CoFundingRate = candidate.Rate.HasValue ? 100 - candidate.Rate.Value : null;
            item.FundingNote = candidate.Note;
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("EU Funding & Tenders: {Count} aktuella ämnen från {Queries} sökningar.",
            candidates.Count, batches.Count);
        return batches.Count == Queries.Length;
    }

    private static Candidate? ToCandidate(SearchHit hit, DateOnly today)
    {
        var fields = hit.Metadata;
        if (fields == null || !fields.TryGetValue("type", out var type) || !type.Contains("1") ||
            !fields.TryGetValue("deadlineDate", out var dates)) return null;

        var identifier = First(fields, "identifier");
        if (identifier == null || !Regex.IsMatch(identifier, @"^(?:HORIZON|DIGITAL|CREA)-[A-Z0-9-]+$",
            RegexOptions.CultureInvariant)) return null;

        var deadline = dates.Select(ParseDate).Where(date => date.HasValue && date.Value >= today).Min();
        var title = First(fields, "title") ?? hit.Summary;
        if (!deadline.HasValue || string.IsNullOrWhiteSpace(title)) return null;

        var description = PlainText(First(fields, "descriptionByte") ?? hit.Summary ?? "");
        var opening = ParseDate(First(fields, "startDate"));
        if (identifier == "CREA-MEDIA-2027-DEVVGIM")
        {
            // Call document, section 10. The budget summary describes the whole call.
            return new(TopicPath + identifier, title, description, deadline.Value, opening, null, 200_000, false, 60,
                "Högst 200 000 EUR per projekt. EU finansierar 60 % av den stödberättigande projektbudgeten enligt avsnitt 10 i utlysningsdokumentet.");
        }

        var (minimum, maximum) = ReadExpectedContribution(First(fields, "budgetOverview"));
        return new(TopicPath + identifier, title, description, deadline.Value, opening, minimum, maximum, maximum.HasValue, null, null);
    }

    private static (decimal? Minimum, decimal? Maximum) ReadExpectedContribution(string? budget)
    {
        if (string.IsNullOrWhiteSpace(budget)) return (null, null);
        try
        {
            using var json = JsonDocument.Parse(budget);
            if (!json.RootElement.TryGetProperty("budgetTopicActionMap", out var map) ||
                map.ValueKind != JsonValueKind.Object) return (null, null);
            var actions = map.EnumerateObject().Where(entry => entry.Value.ValueKind == JsonValueKind.Array)
                .SelectMany(entry => entry.Value.EnumerateArray()).ToArray();
            if (actions.Length != 1) return (null, null);
            var action = actions[0];
            return (ReadAmount(action, "minContribution"), ReadAmount(action, "maxContribution"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static decimal? ReadAmount(JsonElement action, string field) =>
        action.ValueKind == JsonValueKind.Object && action.TryGetProperty(field, out var element) &&
        decimal.TryParse(element.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount > 0
            ? amount : null;

    private static string? First(Dictionary<string, string[]> fields, string key) =>
        fields.TryGetValue(key, out var values) ? values.FirstOrDefault() : null;

    private static DateOnly? ParseDate(string? value) =>
        value?.Length >= 10 && DateOnly.TryParseExact(value[..10], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static string PlainText(string html) => WebUtility.HtmlDecode(
        Regex.Replace(Regex.Replace(html, @"</(?:p|li|h[1-6])>", "\n", RegexOptions.IgnoreCase), "<[^>]*>", "")).Trim();

    private sealed record SearchResults(SearchHit[]? Results);
    private sealed record SearchHit(string? Summary, Dictionary<string, string[]>? Metadata);
    private sealed record Candidate(string Url, string Title, string Description, DateOnly Deadline, DateOnly? Opening,
        decimal? Minimum, decimal? Maximum, bool IsEstimate, decimal? Rate, string? Note);
}
