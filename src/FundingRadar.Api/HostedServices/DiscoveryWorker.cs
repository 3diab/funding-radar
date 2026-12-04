#nullable enable

using System;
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
    private Task<bool>? _activeRun;
    private DateTimeOffset _nextManualRun;

    public Task<bool>? RequestRefresh()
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
            Task<bool> run;
            lock (_runLock)
            {
                if (_activeRun is not { IsCompleted: false })
                    _activeRun = RunDiscoveryAsync(lifetime.ApplicationStopping);
                run = _activeRun;
            }

            var live = await run.WaitAsync(stoppingToken);
            var delay = TimeSpan.FromMinutes(5);
            if (live)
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

    private async Task<bool> RunDiscoveryAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var importer = scope.ServiceProvider.GetRequiredService<VinnovaImporter>();
            var matchingService = scope.ServiceProvider.GetRequiredService<MatchingService>();

            await db.Database.EnsureCreatedAsync(cancellationToken);
            await scope.ServiceProvider.GetRequiredService<SourceCatalog>().EnsureAsync(cancellationToken);
            if (!await db.FundingSources.AnyAsync(source => source.Active && source.Kind == "vinnova", cancellationToken))
                return true;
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

            var live = await importer.ImportAsync(cancellationToken);
            await matchingService.UpdateMatchesAsync(cancellationToken);
            return live;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sökningen efter utlysningar misslyckades.");
            return false;
        }
    }
}
