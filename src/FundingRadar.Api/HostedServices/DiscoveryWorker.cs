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
            var now = DateTime.Now;
            
            // Planera för 05:00 varje morgon
            var nextRun = DateTime.Today.AddHours(5);
            if (now > nextRun)
            {
                nextRun = nextRun.AddDays(1);
            }

            var waitTime = nextRun - now;
            _logger.LogInformation($"Funding Radar Startar. Nästa uppdatering: {nextRun:yyyy-MM-dd HH:mm} (Väntar {waitTime}).");

            if (waitTime.TotalSeconds > 0)
            {
                await Task.Delay(waitTime, stoppingToken);
            }

            _logger.LogInformation("Startar daglig uppdatering och matchning...");

            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var matchingService = scope.ServiceProvider.GetRequiredService<MatchingService>();

                // 1. Skapa/Fyll företagsprofilen med godkända nyckelord
                if (!await db.CompanyProfiles.AnyAsync())
            {
                db.CompanyProfiles.Add(new CompanyProfile 
                { 
                    CompanyName = "3D Interactive Stockholm AB",
                    Keywords = "Gaussian Splatting; Gaming; Spelutveckling; 3D; Immersive; Unity; Unreal Engine; AR; VR; MR; Digital Twin; Photogrammetry; Point Cloud; Real-time rendering; Spatial computing; Nackademin; Tecosa; Global Game Jam; Industrial Simulation; Training Simulation; Geospatial 3D; BIM", 
                    Description = "Vi utvecklar 3D-lösningar, spel och immersive tech för industri och utbildning." 
                });
                await db.SaveChangesAsync(stoppingToken);
                _logger.LogInformation("Företagsprofil uppdaterad med nya nyckelord.");
            }

            // 2. Hitta nya utlysningar (För tillfället mock-data)
            var mockNewOpps = new List<Opportunity>
            {
                new() { 
                    Title = "Teknikprojekt inom spelutveckling", 
                    Description = "Stöd till projekt som utvecklar nya spelkoncept eller tekniker (Gaussian Splatting) för utbildningsändamål. Partner: Nackademin.",
                    SourceName = "STIM", 
                    Deadline = DateTime.Now.AddMonths(2), 
                    MatchScore = 0 
                }
            };

            if (mockNewOpps.Count > 0)
            {
                db.Opportunities.AddRange(mockNewOpps);
                await db.SaveChangesAsync(stoppingToken);
            }

            // 3. Kör den regelbaserade matchningen
            await matchingService.UpdateMatchesAsync();

            _logger.LogInformation("Dagens uppdatering klar!");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fel vid daglig uppdatering (ignorerat, försöker igen nästa cykel)");
            }
        }
    }
}
