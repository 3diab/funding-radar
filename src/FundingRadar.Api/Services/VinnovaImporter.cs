#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Services;

public class VinnovaImporter(HttpClient client, AppDbContext db, ILogger<VinnovaImporter> logger)
{
    internal const string SourceName = "Vinnova";
    internal const string Feed = "https://data.vinnova.se/api/ansokningsomgangar/";
    private static readonly Uri Website = new("https://www.vinnova.se");
    private const string Search = "https://www.vinnova.se/sok-finansiering/hitta-finansiering/Search/";
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    public async Task<bool> ImportAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var hasStoredRounds = await db.Opportunities.AnyAsync(o => o.SourceName == SourceName, cancellationToken);
        // Use a full fetch for an empty database. Once populated, re-read a rolling
        // modification window so routine refreshes don't depend on the slow bulk endpoint.
        var modifiedSince = hasStoredRounds ? now.AddDays(-60) : new DateTime(now.Year - 1, 1, 1);
        ApplicationRound[] rounds;
        var live = true;
        var website = false;
        try
        {
            rounds = await client.GetFromJsonAsync<ApplicationRound[]>(
                FormattableString.Invariant($"{Feed}{modifiedSince:yyyy-MM-dd}"), cancellationToken)
                ?? throw new JsonException("Vinnovas API returnerade ingen lista.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                                    ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Vinnovas API kunde inte läsas. Hämtar Vinnovas webböversikt.");
            try
            {
                rounds = await ReadWebsiteAsync(cancellationToken);
                website = true;
            }
            catch (Exception fallbackError) when (fallbackError is HttpRequestException or JsonException ||
                fallbackError is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(fallbackError, "Vinnovas webböversikt kunde inte läsas.");
                if (hasStoredRounds)
                    return false;

                await using var snapshot = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "vinnova-bootstrap.json"));
                rounds = await JsonSerializer.DeserializeAsync<ApplicationRound[]>(snapshot, cancellationToken: cancellationToken)
                    ?? throw new JsonException("Vinnovas startdata saknar en lista.");
                live = false;
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157450)", cancellationToken);
        var existing = (await db.Opportunities.Where(o => o.SourceName == SourceName)
            .ToListAsync(cancellationToken))
            .ToLookup(o => o.SourceUrl);
        var eurostarsTitles = await db.Opportunities.Where(o => o.SourceName == EurostarsImporter.SourceName)
            .Select(o => o.Title).ToListAsync(cancellationToken);
        var eurostarsRounds = eurostarsTitles.Select(EurostarsImporter.GetRound).OfType<string>().ToHashSet();

        var imported = 0;
        foreach (var round in rounds.Where(r => !string.IsNullOrWhiteSpace(r.Diarienummer))
                     .DistinctBy(r => r.Diarienummer))
        {
            var sourceUrl = Feed + Uri.EscapeDataString(round.Diarienummer!);
            var deadline = ToUtc(round.Stangningsdatum);
            var opening = ToUtc(round.Oppningsdatum);
            var stored = existing[sourceUrl].FirstOrDefault();

            if (round.Publik != 1 || string.IsNullOrWhiteSpace(round.Titel))
                continue;
            if (EurostarsImporter.GetRound(round.Titel) is { } number && eurostarsRounds.Contains(number))
                continue;

            if (stored == null)
            {
                if (deadline == null || deadline <= now || (!website && (opening == null || opening > now)))
                    continue;

                stored = new Opportunity { SourceName = SourceName, SourceUrl = sourceUrl };
                db.Opportunities.Add(stored);
                imported++;
            }

            if (!website || string.IsNullOrWhiteSpace(stored.Title))
                stored.Title = round.Titel;
            if (!website || string.IsNullOrWhiteSpace(stored.Description))
                stored.Description = round.Beskrivning ?? string.Empty;
            stored.Deadline = deadline;
            if (opening.HasValue) stored.OpensAt = opening;
            FundingTerms.ApplyVinnova(stored, round.Funding ??
                round.WebTextLista?.FirstOrDefault(section => section.TextID == "3")?.TextSv);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Vinnova: {Count} nya utlysningar importerades via {Source}.",
            imported, website ? "webböversikten" : live ? "data-API:t" : "startdata");
        return live;
    }

    private async Task<ApplicationRound[]> ReadWebsiteAsync(CancellationToken cancellationToken)
    {
        var listing = await client.GetFromJsonAsync<WebsiteListing>(Search, cancellationToken);
        if (listing?.FindHitList != null && listing.TotalCount > listing.FindHitList.Length)
            listing = await client.GetFromJsonAsync<WebsiteListing>(
                FormattableString.Invariant($"{Search}?take={listing.TotalCount}"), cancellationToken);

        if (listing?.FindHitList == null || !string.IsNullOrEmpty(listing.ErrorMessage))
            throw new JsonException("Vinnovas webböversikt returnerade inget giltigt sökresultat.");

        if (listing.TotalCount > listing.FindHitList.Length)
            throw new JsonException("Vinnovas webböversikt returnerade ett ofullständigt sökresultat.");

        var stored = (await db.Opportunities.AsNoTracking().Where(o => o.SourceName == SourceName)
            .Select(o => new { o.SourceUrl, o.Deadline }).ToListAsync(cancellationToken))
            .ToLookup(o => o.SourceUrl);

        var rounds = new List<ApplicationRound>();
        foreach (var hit in listing.FindHitList)
        {
            var info = hit.UtlysningSearchFindHit;
            if (info?.AnsokomgangStatus != "is-open" ||
                !Regex.IsMatch(info.AoDiarienummer ?? "", @"^\d{4}-\d{5}$") ||
                !DateOnly.TryParseExact(info.AnsokomgangStatusDate, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate))
                continue;

            var reference = info.AoDiarienummer!;
            var oldDeadline = stored[Feed + reference].FirstOrDefault()?.Deadline;
            var localDeadline = oldDeadline.HasValue ? TimeZoneInfo.ConvertTimeFromUtc(oldDeadline.Value, Stockholm) : (DateTime?)null;

            if (!localDeadline.HasValue || DateOnly.FromDateTime(localDeadline.Value) != endDate)
            {
                if (!Uri.TryCreate(Website, hit.Url, out var page) || !Website.IsBaseOf(page) ||
                    !page.AbsolutePath.StartsWith("/e/", StringComparison.Ordinal))
                    continue;

                var html = await client.GetStringAsync(page, cancellationToken);
                var match = Regex.Match(html, $@"<time\b[^>]*\bdatetime=""{endDate:yyyy-MM-dd} (?<time>\d{{2}}:\d{{2}})""",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!match.Success || !TimeOnly.TryParseExact(match.Groups["time"].Value, "HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var endTime))
                    continue;
                localDeadline = endDate.ToDateTime(endTime);
            }

            var description = info.Description1 ?? hit.Teaser;
            rounds.Add(new ApplicationRound(reference, hit.Heading, description, null, localDeadline, 1,
                Funding: info.Description3));
        }

        if (listing.FindHitList.Any(hit => hit.UtlysningSearchFindHit?.AnsokomgangStatus == "is-open") && rounds.Count == 0)
            throw new JsonException("Vinnovas öppna utlysningar saknade användbara uppgifter.");
        return rounds.ToArray();
    }

    private static DateTime? ToUtc(DateTime? date) => date switch
    {
        null => null,
        { Kind: DateTimeKind.Utc } utc => utc,
        { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        { } local => TimeZoneInfo.ConvertTimeToUtc(local, Stockholm)
    };

    private sealed record ApplicationRound(
        string? Diarienummer, string? Titel, string? Beskrivning,
        DateTime? Oppningsdatum, DateTime? Stangningsdatum, int? Publik,
        WebText[]? WebTextLista = null, string? Funding = null);

    private sealed record WebText(string? TextID, string? TextSv);

    private sealed record WebsiteListing(WebsiteHit[]? FindHitList, int TotalCount, string? ErrorMessage);
    private sealed record WebsiteHit(string? Heading, string? Teaser, string? Url, WebsiteCall? UtlysningSearchFindHit);
    private sealed record WebsiteCall(
        string? AoDiarienummer, string? AnsokomgangStatus, string? AnsokomgangStatusDate,
        string? Description1, string? Description3);
}
