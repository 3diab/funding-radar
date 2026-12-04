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
using FundingRadar.Core.Models;
using FundingRadar.Api.Services;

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
            var active = await db.FundingSources.Where(source => source.Active)
                .Select(source => source.Kind).ToListAsync(cancellationToken);
            if (!active.Contains("vinnova") && !active.Contains("eu"))
                return new(false, []);
            if (!await db.CompanyProfiles.AnyAsync(cancellationToken))
            {
                db.CompanyProfiles.Add(new CompanyProfile
                {
                    CompanyName = "3D Interactive Stockholm AB",
                    Keywords = "Gaussian Splatting; Gaming; Spelutveckling; 3D; Immersive; Unity; Unreal Engine; AR; VR; MR; Digital Twin; Photogrammetry; Point Cloud; Real-time rendering; Spatial computing; Nackademin; Tecosa; Global Game Jam; Industrial Simulation; Training Simulation; Geospatial 3D; BIM",
                    Description = "Vi utvecklar 3D-lösningar, spel och immersive tech för industri och utbildning."
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            var vinnovaLive = active.Contains("vinnova") &&
                await RunSourceAsync("Vinnova", importer.ImportAsync, cancellationToken);
            db.ChangeTracker.Clear();
            var euLive = active.Contains("eu") && await RunSourceAsync("EU Funding & Tenders",
                scope.ServiceProvider.GetRequiredService<EuropeanFundingImporter>().ImportAsync, cancellationToken);
            db.ChangeTracker.Clear();
            await matchingService.UpdateMatchesAsync(cancellationToken);
            var failed = new List<string>();
            if (active.Contains("vinnova") && !vinnovaLive) failed.Add("Vinnova");
            if (active.Contains("eu") && !euLive) failed.Add("EU Funding & Tenders");
            return new(vinnovaLive || euLive, failed.ToArray());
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
