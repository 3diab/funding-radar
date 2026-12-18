#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;

namespace FundingRadar.Api.HostedServices;

public class DiscoveryWorker(
    ILogger<DiscoveryWorker> logger,
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime) : BackgroundService
{
    private readonly object _runLock = new();
    private Task<DiscoveryResult>? _activeRun;
    private DateTimeOffset _nextManualRun;

    public Task<DiscoveryResult>? RequestRefresh()
    {
        lock (_runLock)
        {
            if (_activeRun is { IsCompleted: false })
                return _activeRun;

            var now = DateTimeOffset.UtcNow;
            if (now < _nextManualRun)
                return null;

            _nextManualRun = now.AddSeconds(30);
            return _activeRun = RunDiscoveryAsync(lifetime.ApplicationStopping);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            Task<DiscoveryResult> run;
            lock (_runLock)
            {
                if (_activeRun is not { IsCompleted: false })
                    _activeRun = RunDiscoveryAsync(lifetime.ApplicationStopping);
                run = _activeRun;
            }

            var result = await run.WaitAsync(stoppingToken);
            var delay = TimeSpan.FromMinutes(5);
            if (result.FailedSources.Length == 0)
            {
                var now = DateTime.Now;
                var nextRun = now.Date.AddHours(5);
                if (nextRun <= now)
                    nextRun = nextRun.AddDays(1);
                delay = nextRun - now;
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task<DiscoveryResult> RunDiscoveryAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var importer = scope.ServiceProvider.GetRequiredService<VinnovaImporter>();
            var matchingService = scope.ServiceProvider.GetRequiredService<MatchingService>();

            await db.Database.EnsureCreatedAsync(cancellationToken);
            await scope.ServiceProvider.GetRequiredService<SourceCatalog>().EnsureAsync(cancellationToken);
            var sources = await db.FundingSources.AsNoTracking().Where(source => source.Active).ToListAsync(cancellationToken);
            var active = sources.Select(source => source.Kind).ToHashSet();
            var websites = sources.Where(source => source.Kind is not ("eurostars" or "vinnova" or "eu" or "formas")).ToArray();
            var websiteImporter = scope.ServiceProvider.GetRequiredService<WebsiteSourceImporter>();
            var websiteScan = ScanWebsitesAsync(websites, websiteImporter, cancellationToken);
            var eurostarsLive = active.Contains("eurostars") && await RunSourceAsync("Eurostars",
                scope.ServiceProvider.GetRequiredService<EurostarsImporter>().ImportAsync, cancellationToken);
            db.ChangeTracker.Clear();
            var vinnovaLive = active.Contains("vinnova") &&
                await RunSourceAsync("Vinnova", importer.ImportAsync, cancellationToken);
            db.ChangeTracker.Clear();
            var euLive = active.Contains("eu") && await RunSourceAsync("EU Funding & Tenders",
                scope.ServiceProvider.GetRequiredService<EuropeanFundingImporter>().ImportAsync, cancellationToken);
            db.ChangeTracker.Clear();
            var formasLive = active.Contains("formas") && await RunSourceAsync("Formas",
                scope.ServiceProvider.GetRequiredService<FormasImporter>().ImportAsync, cancellationToken);
            db.ChangeTracker.Clear();
            var integrated = new Dictionary<string, bool> {
                ["eurostars"] = eurostarsLive, ["vinnova"] = vinnovaLive, ["eu"] = euLive, ["formas"] = formasLive
            };
            var fallbackSources = sources.Where(source => integrated.TryGetValue(source.Kind, out var success) && !success).ToArray();
            var fallbackScan = ScanWebsitesAsync(fallbackSources, websiteImporter, cancellationToken);
            var websiteResults = (await websiteScan).Concat(await fallbackScan).ToArray();
            await OpportunitiesFromRemovedSources(db.Opportunities, db.FundingSources, db.OpportunitySupplements)
                .ExecuteDeleteAsync(cancellationToken);
            await StoreWebsiteScansAsync(db, websites.Concat(fallbackSources).ToArray(), websiteResults, cancellationToken);
            // A fallback scan is not the primary feed: label it so the Sources tab
            // never presents a degraded check as a healthy one.
            var fallbackIds = fallbackSources.Select(source => source.Id).ToArray();
            if (fallbackIds.Length > 0)
                await db.FundingSources
                    .Where(source => fallbackIds.Contains(source.Id) && source.ScanStatus == "checked")
                    .ExecuteUpdateAsync(setters => setters.SetProperty(source => source.ScanStatus, "degraded"), cancellationToken);
            foreach (var source in sources.Where(source => integrated.TryGetValue(source.Kind, out var success) && success))
                await SaveScanStatusAsync(db, source.Id, "checked", cancellationToken);
            await matchingService.UpdateMatchesAsync(cancellationToken);
            await CollaborationExtraction.FillMissingAsync(db, cancellationToken);
            var failed = new List<string>();
            if (active.Contains("vinnova") && !vinnovaLive) failed.Add("Vinnova");
            if (active.Contains("eu") && !euLive) failed.Add("EU Funding & Tenders");
            if (active.Contains("eurostars") && !eurostarsLive) failed.Add("Eurostars");
            if (active.Contains("formas") && !formasLive) failed.Add("Formas");
            return new(vinnovaLive || euLive || eurostarsLive || formasLive ||
                websiteResults.Any(scan => scan.Status == "checked"), failed.ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sökningen efter utlysningar misslyckades.");
            return new(false, ["Funding Radar"]);
        }
    }

    internal static IQueryable<Opportunity> OpportunitiesFromRemovedSources(IQueryable<Opportunity> opportunities,
        IQueryable<FundingSource> sources, IQueryable<OpportunitySupplement> supplements)
    {
        var active = sources.Where(source => source.Active);
        var removed = sources.Where(source => !source.Active);
        var withImporter = opportunities.Select(item => new
        {
            Item = item,
            Kind = item.SourceReference != null && item.SourceReference.StartsWith("website:") ? null :
                item.SourceName == VinnovaImporter.SourceName ? "vinnova" :
                item.SourceName == EuropeanFundingImporter.SourceName ? "eu" :
                item.SourceName == EurostarsImporter.SourceName ? "eurostars" :
                item.SourceName == FormasImporter.SourceName ? "formas" : null
        });
        return withImporter.Where(row =>
                removed.Any(source => row.Item.SourceReference == "website:" + source.Id.ToString()) ||
                (row.Kind != null && removed.Any(source => source.Kind == row.Kind) &&
                    !active.Any(source => source.Kind == row.Kind)))
            .Select(row => row.Item)
            .Where(item => !supplements.Any(supplement => supplement.OpportunityId == item.Id));
    }

    private static async Task<WebsiteSourceImporter.Scan[]> ScanWebsitesAsync(FundingSource[] sources,
        WebsiteSourceImporter importer, CancellationToken token)
    {
        var scans = new WebsiteSourceImporter.Scan[sources.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, sources.Length),
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 8 },
            async (index, cancellation) => scans[index] = await importer.ScanAsync(sources[index], cancellation));
        return scans;
    }

    private static async Task StoreWebsiteScansAsync(AppDbContext db, FundingSource[] sources,
        WebsiteSourceImporter.Scan[] scans, CancellationToken token)
    {
        if (sources.Length == 0) return;
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157455)", token);
        var urls = scans.SelectMany(scan => scan.Items).Select(item => item.Url).Distinct().ToArray();
        var existing = (await db.Opportunities.Where(item => urls.Contains(item.SourceUrl))
            .OrderBy(item => item.Id).ToListAsync(token)).ToLookup(item => item.SourceUrl);
        var handled = new HashSet<string>();
        for (var index = 0; index < sources.Length; index++)
        {
            var source = sources[index];
            var scan = scans[index];
            if (await SaveScanStatusAsync(db, source.Id, scan.Status, token) == 0) continue;
            foreach (var candidate in scan.Items)
            {
                var reference = $"website:{source.Id}";
                var saved = existing[candidate.Url].FirstOrDefault();
                if (saved != null && saved.SourceReference != reference) continue;
                if (!handled.Add(candidate.Url)) continue;
                if (saved == null)
                {
                    saved = new Opportunity { SourceUrl = candidate.Url, SourceReference = reference };
                    db.Opportunities.Add(saved);
                }
                saved.SourceName = source.Name;
                saved.Title = candidate.Title;
                saved.Description = candidate.Description;
                if (candidate.Deadline.HasValue)
                {
                    saved.Deadline = candidate.Deadline;
                    saved.DeadlineDateOnly = candidate.DateOnly;
                }
                saved.RequiresSignIn = candidate.RequiresSignIn ?? saved.RequiresSignIn;
            }
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private static Task<int> SaveScanStatusAsync(AppDbContext db, long id, string status, CancellationToken token)
    {
        var now = DateTime.UtcNow;
        return db.FundingSources.Where(source => source.Id == id && source.Active)
            .ExecuteUpdateAsync(setters => setters.SetProperty(source => source.LastCheckedAt, now)
                .SetProperty(source => source.ScanStatus, status), token);
    }

    private async Task<bool> RunSourceAsync(string source, Func<CancellationToken, Task<bool>> import,
        CancellationToken cancellationToken)
    {
        try { return await import(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Källan {Source} kunde inte uppdateras.", source);
            return false;
        }
    }

    public sealed record DiscoveryResult(bool LiveImportSucceeded, string[] FailedSources);
}
