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

public class DiscoveryWorker : BackgroundService
{
    private readonly ILogger<DiscoveryWorker> _logger;
    private readonly IServiceScopeFactory _scopeFactory;

    public DiscoveryWorker(ILogger<DiscoveryWorker> logger, IServiceScopeFactory scopeFactory)
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var retryDelay = TimeSpan.FromMinutes(5);
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var importer = scope.ServiceProvider.GetRequiredService<VinnovaImporter>();
                var matchingService = scope.ServiceProvider.GetRequiredService<MatchingService>();

                await db.Database.EnsureCreatedAsync(stoppingToken);
                if (!await db.CompanyProfiles.AnyAsync(stoppingToken))
                {
                    db.CompanyProfiles.Add(new CompanyProfile
                    {
                        CompanyName = "3D Interactive Stockholm AB",
                        Keywords = "Gaussian Splatting; Gaming; Spelutveckling; 3D; Immersive; Unity; Unreal Engine; AR; VR; MR; Digital Twin; Photogrammetry; Point Cloud; Real-time rendering; Spatial computing; Nackademin; Tecosa; Global Game Jam; Industrial Simulation; Training Simulation; Geospatial 3D; BIM",
                        Description = "Vi utvecklar 3D-lösningar, spel och immersive tech för industri och utbildning."
                    });
                    await db.SaveChangesAsync(stoppingToken);
                }

                var liveImportSucceeded = await importer.ImportAsync(stoppingToken);
                await matchingService.UpdateMatchesAsync();
                if (liveImportSucceeded)
                {
                    var now = DateTime.Now;
                    var nextRun = now.Date.AddHours(5);
                    if (nextRun <= now)
                        nextRun = nextRun.AddDays(1);
                    retryDelay = nextRun - now;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Uppdatering misslyckades. Försöker igen om fem minuter.");
            }

            await Task.Delay(retryDelay, stoppingToken);
        }
    }
}
