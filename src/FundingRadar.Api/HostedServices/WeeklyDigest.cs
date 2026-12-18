using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.HostedServices;

public class WeeklyDigest(DigestMail mail, IServiceScopeFactory scopes, ILogger<WeeklyDigest> logger) : BackgroundService
{
    internal static IQueryable<DigestOpportunity> Upcoming(AppDbContext db, DateTime utcNow)
    {
        // Calls the team actively works on must not leave the digest just because
        // they were created weeks ago: list deadlines within the next 14 days.
        var today = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(utcNow, DigestMail.Stockholm).Date, DateTimeKind.Utc);
        var horizon = today.AddDays(14);
        return db.Opportunities.AsNoTracking()
            .Where(item => (item.Status == "Pursue" || item.Status == "SeekingPartner" || item.Status == "Applying")
                && item.Deadline != null && item.Deadline >= today && item.Deadline < horizon
                && item.SourceName != "STIM (mock)")
            .OrderBy(item => item.Deadline)
            .Select(item => new DigestOpportunity(item.Title, item.SourceName, item.SourceUrl, item.Deadline, item.DeadlineDateOnly, item.MatchScore));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!mail.Configured)
        {
            logger.LogInformation("Veckomejlet väntar på SMTP-inställningar.");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await SendDueAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Veckomejlet kunde inte behandlas.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SendDueAsync(CancellationToken cancellationToken)
    {
        var cutoff = DigestMail.LatestCutoff(DateTime.UtcNow);
        var since = DigestMail.PreviousCutoff(cutoff);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var recipientIds = await db.DigestRecipients.AsNoTracking()
            .Where(recipient => recipient.AddedAt < cutoff && !db.DigestDeliveries
                .Any(delivery => delivery.RecipientId == recipient.Id && delivery.WeekEnd == cutoff))
            .Select(recipient => recipient.Id).ToListAsync(cancellationToken);
        if (recipientIds.Count == 0) return;

        var rows = await db.Opportunities.AsNoTracking()
            .Where(item => item.CreatedAt >= since && item.CreatedAt < cutoff && item.SourceName != "STIM (mock)")
            .OrderByDescending(item => item.MatchScore).ThenBy(item => item.Title)
            .Select(item => new DigestOpportunity(item.Title, item.SourceName, item.SourceUrl, item.Deadline, item.DeadlineDateOnly, item.MatchScore))
            .ToListAsync(cancellationToken);
        var upcoming = await Upcoming(db, cutoff).ToListAsync(cancellationToken);
        var content = DigestContent.Create(since, cutoff, rows, upcoming: upcoming);

        foreach (var id in recipientIds)
            await SendToRecipientAsync(db, id, cutoff, content, cancellationToken);
    }

    private async Task SendToRecipientAsync(AppDbContext db, long id, DateTime cutoff, DigestContent content,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Lock the recipient so simultaneous deployments cannot send the same digest twice.
            var recipients = await db.DigestRecipients.FromSqlInterpolated(
                $"SELECT * FROM \"DigestRecipients\" WHERE \"Id\" = {id} FOR UPDATE")
                .AsNoTracking().ToListAsync(cancellationToken);
            if (recipients.Count == 0 || await db.DigestDeliveries.AnyAsync(
                delivery => delivery.RecipientId == id && delivery.WeekEnd == cutoff, cancellationToken)) return;

            await mail.SendAsync(recipients[0].Email, content, cancellationToken);
            db.DigestDeliveries.Add(new DigestDelivery { RecipientId = id, WeekEnd = cutoff });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Veckomejl till mottagare {RecipientId} misslyckades ({ErrorType}).", id, ex.GetType().Name);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }
}
