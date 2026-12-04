using System;
using System.Linq;
using System.Text;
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
            .Select(item => new { item.Title, item.SourceName, item.SourceUrl, item.Deadline, item.MatchScore })
            .ToListAsync(cancellationToken);
        var localEnd = TimeZoneInfo.ConvertTimeFromUtc(cutoff, DigestMail.Stockholm);
        var localStart = TimeZoneInfo.ConvertTimeFromUtc(since, DigestMail.Stockholm);
        var subject = $"Funding Radar – veckosammanfattning {localEnd:yyyy-MM-dd}";
        var body = new StringBuilder()
            .AppendLine($"Period: {localStart:yyyy-MM-dd HH:mm} till {localEnd:yyyy-MM-dd HH:mm} (svensk tid).")
            .AppendLine($"Nya utlysningar: {rows.Count}").AppendLine();
        if (rows.Count == 0) body.AppendLine("Ingen ny utlysning hittades under perioden.");
        foreach (var item in rows)
        {
            body.AppendLine(item.Title).AppendLine($"Källa: {item.SourceName}");
            if (item.Deadline is DateTime deadline)
                body.AppendLine($"Sista ansökningsdag: {TimeZoneInfo.ConvertTimeFromUtc(deadline, DigestMail.Stockholm):yyyy-MM-dd}");
            if (item.MatchScore is double score)
                body.AppendLine($"Matchning: {Math.Round(score)} %");
            if (Uri.TryCreate(item.SourceUrl, UriKind.Absolute, out var source) &&
                source.Scheme == "https" && source.Host != "data.vinnova.se")
                body.AppendLine(source.AbsoluteUri);
            body.AppendLine();
        }
        body.AppendLine("Öppna inkorgen: https://fundingradar.node2.3dinteractive.cloud/");

        foreach (var id in recipientIds)
            await SendToRecipientAsync(db, id, cutoff, subject, body.ToString(), cancellationToken);
    }

    private async Task SendToRecipientAsync(AppDbContext db, long id, DateTime cutoff, string subject, string body,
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

            await mail.SendAsync(recipients[0].Email, subject, body, cancellationToken);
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
