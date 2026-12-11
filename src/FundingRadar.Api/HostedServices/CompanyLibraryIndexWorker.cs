#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using FundingRadar.Api.Services;

namespace FundingRadar.Api.HostedServices;

/// <summary>
/// Keeps the company library vector index filled in the background so assistant
/// requests never block on embedding whole library files (see CompanyLibraryRetrieval).
/// </summary>
public class CompanyLibraryIndexWorker(
    ILogger<CompanyLibraryIndexWorker> logger,
    IServiceScopeFactory scopeFactory) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Give the API and database time to finish starting before the first run.
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var retrieval = scope.ServiceProvider.GetRequiredService<CompanyLibraryRetrieval>();
                await retrieval.IndexMissingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Company library index run failed. Will retry.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}