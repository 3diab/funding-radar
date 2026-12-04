#nullable enable

using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Services;

public class VinnovaImporter(HttpClient client, AppDbContext db, ILogger<VinnovaImporter> logger)
{
    private const string SourceName = "Vinnova";
    private const string Feed = "https://data.vinnova.se/api/ansokningsomgangar/";
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    public async Task ImportAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        // Use the previous calendar year so this full snapshot URL is stable across daily runs.
        // The API filters by last modification, not by opening date.
        var modifiedSince = new DateTime(now.Year - 1, 1, 1);
        var rounds = await client.GetFromJsonAsync<ApplicationRound[]>(
            FormattableString.Invariant($"{Feed}{modifiedSince:yyyy-MM-dd}"), cancellationToken)
            ?? throw new InvalidOperationException("Vinnovas API returnerade ingen lista.");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157450)", cancellationToken);
        var existing = (await db.Opportunities.Where(o => o.SourceName == SourceName)
            .ToListAsync(cancellationToken))
            .ToLookup(o => o.SourceUrl);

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

            if (stored == null)
            {
                if (opening == null || deadline == null || opening > now || deadline <= now)
                    continue;

                stored = new Opportunity { SourceName = SourceName, SourceUrl = sourceUrl };
                db.Opportunities.Add(stored);
                imported++;
            }

            stored.Title = round.Titel;
            stored.Description = round.Beskrivning ?? string.Empty;
            stored.Deadline = deadline;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Vinnova: {Count} nya utlysningar importerades.", imported);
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
        DateTime? Oppningsdatum, DateTime? Stangningsdatum, int? Publik);
}
