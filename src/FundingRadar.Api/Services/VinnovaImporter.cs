#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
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

    public async Task<bool> ImportAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var hasStoredRounds = await db.Opportunities.AnyAsync(o => o.SourceName == SourceName, cancellationToken);
        // Use a full fetch for an empty database. Once populated, re-read a rolling
        // modification window so routine refreshes don't depend on the slow bulk endpoint.
        var modifiedSince = hasStoredRounds ? now.AddDays(-60) : new DateTime(now.Year - 1, 1, 1);
        ApplicationRound[] rounds;
        var live = true;
        try
        {
            rounds = await client.GetFromJsonAsync<ApplicationRound[]>(
                FormattableString.Invariant($"{Feed}{modifiedSince:yyyy-MM-dd}"), cancellationToken)
                ?? throw new JsonException("Vinnovas API returnerade ingen lista.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                                    ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Vinnovas API kunde inte läsas. Försöker igen om fem minuter.");
            if (hasStoredRounds)
                return false;

            await using var snapshot = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "vinnova-bootstrap.json"));
            rounds = await JsonSerializer.DeserializeAsync<ApplicationRound[]>(snapshot, cancellationToken: cancellationToken)
                ?? throw new JsonException("Vinnovas startdata saknar en lista.");
            live = false;
        }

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
        logger.LogInformation("Vinnova: {Count} nya utlysningar importerades (direkt från API: {Live}).", imported, live);
        return live;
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
