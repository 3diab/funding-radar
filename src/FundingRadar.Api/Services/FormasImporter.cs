#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Services;

public class FormasImporter(HttpClient client, AppDbContext db)
{
    internal const string SourceName = "Formas";
    private const string Listing = "https://formas.se/soka-finansiering/alla-utlysningar.html";
    private const string Portlet = "12.42239a9c1666b7348d25b3c5";
    private const string Archive = "3.42239a9c1666b7348d2535a7";
    private static readonly Uri Website = new(SourceCatalog.FormasUrl);

    public async Task<bool> ImportAsync(CancellationToken cancellationToken)
    {
        var calls = new List<Call>();
        int total;
        do
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{Listing}?sv.{Portlet}.route=/items&sv.target={Portlet}&path={Archive}&showFilter=true&start={calls.Count}&num=100");
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<Page>(cancellationToken);
            if (page?.Hits == null || page.HitCount == null || (page.Hits.Length == 0 && calls.Count < page.HitCount))
                throw new JsonException("Formas returnerade en ofullständig utlysningslista.");
            total = page.HitCount.Value;
            calls.AddRange(page.Hits);
        } while (calls.Count < total);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, DigestMail.Stockholm));
        var candidates = SelectOpenCalls(calls, today);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157454)", cancellationToken);
        var stored = (await db.Opportunities.Where(item => item.SourceName == SourceName)
            .ToListAsync(cancellationToken)).ToLookup(item => item.SourceReference ?? item.SourceUrl);

        foreach (var call in candidates)
        {
            var item = stored[call.Reference].FirstOrDefault() ?? stored[call.Url].FirstOrDefault();
            if (item == null)
            {
                item = new Opportunity { SourceName = SourceName };
                db.Opportunities.Add(item);
            }
            item.SourceReference = call.Reference;
            item.SourceUrl = call.Url;
            item.Title = call.Title;
            item.Description = call.Description;
            item.OpensAt = call.Opening;
            item.Deadline = call.Deadline;
            item.DeadlineDateOnly = true;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    internal static IReadOnlyList<Candidate> SelectOpenCalls(IEnumerable<Call> calls, DateOnly today)
    {
        var candidates = new List<Candidate>();
        foreach (var call in calls)
        {
            var deadline = ReadDate(call.ApplyDate);
            if (call.Status is not ("Öppen" or "Kommande") || deadline == null || DateOnly.FromDateTime(deadline.Value) < today ||
                string.IsNullOrWhiteSpace(call.Id) || string.IsNullOrWhiteSpace(call.Title) ||
                !Uri.TryCreate(Website, call.Uri, out var link) || !Website.IsBaseOf(link) ||
                !link.AbsolutePath.StartsWith("/soka-finansiering/alla-utlysningar/utlysningar/", StringComparison.Ordinal))
                continue;

            candidates.Add(new Candidate("formas:" + call.Id, link.GetLeftPart(UriPartial.Path),
                call.Title, call.Desc ?? "", ReadDate(call.FirstApplyDate), deadline.Value));
        }
        return candidates.DistinctBy(item => item.Reference).ToArray();
    }

    private static DateTime? ReadDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : null;

    private sealed record Page(Call[]? Hits, int? HitCount);
    internal sealed record Call(string? Id, string? Title, string? Uri, string? Desc, string? Status,
        string? ApplyDate, string? FirstApplyDate);
    internal sealed record Candidate(string Reference, string Url, string Title, string Description, DateTime? Opening,
        DateTime Deadline);
}
