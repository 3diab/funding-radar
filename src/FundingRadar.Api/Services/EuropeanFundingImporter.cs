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

public class EuropeanFundingImporter(HttpClient client, AppDbContext db, MatchingService matching,
    ILogger<EuropeanFundingImporter> logger)
{
    internal const string SourceName = "EU Funding & Tenders";
    private const string Search = "https://api.tech.ec.europa.eu/search-api/prod/rest/search?apiKey=SEDIA";
    internal const string TopicPath = "https://ec.europa.eu/info/funding-tenders/opportunities/portal/screen/opportunities/topic-details/";
    private const int PageSize = 35;
    private const int MaxPages = 2;
    private static readonly Regex IndividualAward = new(
        @"\b(?:scholarships?|students?\s+(?:incoming|outgoing)|mobility grants?|internships?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] Queries =
    [
        "artificial intelligence", "generative AI", "extended reality", "immersive", "video games",
        "Gaussian splatting", "3D reconstruction", "digital twin", "spatial computing", "EIC Accelerator",
        "virtual worlds", "immersive training", "CREA-MEDIA-2027-DEVVGIM", "video games and immersive content"
    ];

    public async Task<bool> ImportAsync(CancellationToken cancellationToken)
    {
        var terms = await matching.GetCustomSearchTermsAsync(cancellationToken);
        var matcher = new OpportunityMatching(await matching.GetKeywordsAsync(cancellationToken));
        var searches = Queries.Concat(terms).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(query => (Query: query, Type: "1"))
            .Concat(new[] { "extended reality", "video games", "artificial intelligence", "3D reconstruction",
                "virtual worlds", "Gaussian splatting", "cascade funding" }.Concat(terms).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(query => (Query: query, Type: "8")))
            .ToArray();
        var batches = new ConcurrentBag<SearchHit[]>();
        await Parallel.ForEachAsync(searches, new ParallelOptions
        {
            MaxDegreeOfParallelism = 3,
            CancellationToken = cancellationToken
        }, async (search, token) =>
        {
            try
            {
                var hits = new List<SearchHit>();
                for (var page = 1; page <= MaxPages; page++)
                {
                    var result = await SearchAsync(search.Query, search.Type, page, token);
                    hits.AddRange(result.Results!);
                    if (result.Results!.Length < PageSize || page * PageSize >= result.TotalResults) break;
                }
                batches.Add(hits.ToArray());
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "EU Funding & Tenders kunde inte sökas för {Query}, typ {Type}.", search.Query, search.Type);
            }
        });

        if (batches.Count == 0) return false;

        var utcNow = DateTime.UtcNow;
        var candidates = batches.SelectMany(batch => batch)
            .Select(result => ToCandidate(result, utcNow, matcher)).OfType<Candidate>()
            .DistinctBy(item => item.Reference ?? item.Url).ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157452)", cancellationToken);
        var stored = (await db.Opportunities.Where(o => o.SourceName == SourceName)
                .ToListAsync(cancellationToken)).ToLookup(o => o.SourceReference ?? o.SourceUrl, StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            var item = stored[candidate.Reference ?? candidate.Url].FirstOrDefault();
            if (item == null)
            {
                item = new Opportunity { SourceName = SourceName, SourceReference = candidate.Reference };
                db.Opportunities.Add(item);
            }

            item.SourceUrl = candidate.Url;
            item.Title = candidate.Title;
            item.Description = candidate.Description;
            item.OpensAt = candidate.Opening?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            item.Deadline = candidate.ExactDeadline ?? candidate.Deadline.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            item.DeadlineDateOnly = !candidate.ExactDeadline.HasValue;
            item.GrantAmount = candidate.Maximum;
            item.GrantMinimum = candidate.Minimum;
            item.GrantCurrency = candidate.Maximum.HasValue ? "EUR" : null;
            item.GrantIsEstimate = candidate.IsEstimate;
            item.FundingRate = candidate.Rate;
            item.CoFundingRate = candidate.Rate.HasValue ? 100 - candidate.Rate.Value : null;
            item.FundingNote = candidate.Note;
            item.Eligibility = candidate.Eligibility;
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("EU Funding & Tenders: {Count} aktuella ämnen från {Queries} sökningar.",
            candidates.Count, batches.Count);
        return batches.Count == searches.Length;
    }

    private async Task<SearchResults> SearchAsync(string query, string type, int page, CancellationToken token)
    {
        var filter = $$$"""
            {"bool":{"must":[{"terms":{"type":["{{{type}}}"]}},{"terms":{"status":["31094501","31094502"]}}]}}
            """;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(filter, Encoding.UTF8, "application/json"), "query");
        form.Add(new StringContent("[\"en\"]", Encoding.UTF8, "application/json"), "languages");
        using var response = await client.PostAsync(
            $"{Search}&text={Uri.EscapeDataString(query)}&pageSize={PageSize}&pageNumber={page}", form, token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SearchResults>(token);
        return result?.Results != null ? result : throw new JsonException("EU:s söksvar saknar resultatlistan.");
    }

    private static Candidate? ToCandidate(SearchHit hit, DateTime utcNow, OpportunityMatching matcher)
    {
        var fields = hit.Metadata;
        if (fields == null || !fields.TryGetValue("type", out var type) ||
            !fields.TryGetValue("deadlineDate", out var dates)) return null;

        if (type.Contains("8"))
        {
            var url = hit.Url ?? First(fields, "url");
            var callTitle = PlainText(First(fields, "callTitle") ?? First(fields, "caName") ?? hit.Summary ?? "");
            var scope = string.Join("\n\n", new[] { "description", "duration", "destinationDetails" }
                .Select(key => CallDescription(First(fields, key) ?? "")).Where(value => value.Length > 0).Distinct());
            var assessment = matcher.Score(callTitle, scope);
            var reference = First(fields, "callccm2Id");
            var nextDeadline = dates.Select(ParseTimestamp)
                .Where(date => date.HasValue && date.Value >= utcNow).Min();
            if (nextDeadline == null || string.IsNullOrWhiteSpace(callTitle) || IndividualAward.IsMatch(callTitle) ||
                assessment.Score < 8 ||
                reference == null || !Regex.IsMatch(reference, @"^\d+$", RegexOptions.CultureInvariant) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var link) || link.Scheme != Uri.UriSchemeHttps ||
                link.Host != "ec.europa.eu" || !Regex.IsMatch(link.AbsolutePath,
                    @"^/info/funding-tenders/opportunities/portal/screen/opportunities/competitive-calls-cs/\d+/?$"))
                return null;

            var eligibility = PlainText(First(fields, "beneficiaryAdministration") ?? "");
            return new(link.GetLeftPart(UriPartial.Path).TrimEnd('/'), callTitle, scope,
                DateOnly.FromDateTime(nextDeadline.Value), ParseDate(First(fields, "startDate")), null, null,
                false, null, "Projektutlysning (cascade funding). Se källan för belopp och stödnivå.",
                nextDeadline, eligibility, "cascade:" + reference);
        }

        if (!type.Contains("1")) return null;
        var identifier = First(fields, "identifier");
        if (identifier == null || !Regex.IsMatch(identifier, @"^(?:HORIZON|DIGITAL|CREA)-[A-Z0-9-]+$",
            RegexOptions.CultureInvariant)) return null;

        var today = DateOnly.FromDateTime(utcNow);
        var deadline = dates.Select(ParseDate).Where(date => date.HasValue && date.Value >= today).Min();
        var exact = dates.Select(TryExactDeadline).Where(date => date.HasValue && date.Value >= utcNow).Min();
        if (exact.HasValue) deadline = DateOnly.FromDateTime(exact.Value);
        var title = First(fields, "title") ?? hit.Summary;
        if (!deadline.HasValue || string.IsNullOrWhiteSpace(title)) return null;

        var description = CallDescription(First(fields, "descriptionByte") ?? hit.Summary ?? "");
        var opening = ParseDate(First(fields, "startDate"));
        var topicUrl = TopicPath + identifier.ToLowerInvariant();
        if (identifier == "CREA-MEDIA-2027-DEVVGIM")
        {
            // Call document, section 10. The budget summary describes the whole call.
            return new(topicUrl, title, description, deadline.Value, opening, null, 200_000, false, 60,
                "Högst 200 000 EUR per projekt. EU finansierar 60 % av den stödberättigande projektbudgeten enligt avsnitt 10 i utlysningsdokumentet.",
                ExactDeadline: exact);
        }

        var (minimum, maximum) = ReadExpectedContribution(First(fields, "budgetOverview"));
        return new(topicUrl, title, description, deadline.Value, opening, minimum, maximum, maximum.HasValue, null, null,
            ExactDeadline: exact);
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

    private static DateTime? ParseTimestamp(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date.UtcDateTime : null;

    // SEDIA sometimes carries the real submission time (e.g. 17:00). Trust it only
    // when a non-midnight time is present; date-only stays a date-only fact.
    internal static DateTime? TryExactDeadline(string value)
    {
        var match = Regex.Match(value, @"^\d{4}-\d{2}-\d{2}T(\d{2}):(\d{2})");
        if (!match.Success || (match.Groups[1].Value == "00" && match.Groups[2].Value == "00")) return null;
        return ParseTimestamp(value);
    }

    private static string PlainText(string html) => WebUtility.HtmlDecode(
        Regex.Replace(Regex.Replace(html, @"</(?:p|li|h[1-6])>", "\n", RegexOptions.IgnoreCase), "<[^>]*>", "")).Trim();

    private static string CallDescription(string html)
    {
        var text = PlainText(html);
        var links = Regex.Matches(html, """<a\b[^>]*\bhref\s*=\s*["']([^"'<>]+)["']""", RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(1))
            .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value))
            .Select(value => Uri.TryCreate(new Uri(TopicPath), value, out var url) &&
                url.Scheme is ("http" or "https") && string.IsNullOrEmpty(url.UserInfo) ? url.AbsoluteUri : null)
            .OfType<string>().Where(url => !text.Contains(url, StringComparison.Ordinal)).Distinct().Take(8).ToArray();
        return links.Length == 0 ? text : text + "\n\nKällänkar:\n" + string.Join('\n', links);
    }

    private sealed record SearchResults(SearchHit[]? Results, int TotalResults);
    private sealed record SearchHit(string? Summary, Dictionary<string, string[]>? Metadata, string? Url);
    private sealed record Candidate(string Url, string Title, string Description, DateOnly Deadline, DateOnly? Opening,
        decimal? Minimum, decimal? Maximum, bool IsEstimate, decimal? Rate, string? Note,
        DateTime? ExactDeadline = null, string? Eligibility = null, string? Reference = null);
}
