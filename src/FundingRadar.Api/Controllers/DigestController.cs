#nullable enable

using System;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Services;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/digest")]
public class DigestController(AppDbContext db, DigestMail mail) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken) => Ok(new
    {
        configured = mail.Configured,
        nextSend = DigestMail.NextCutoff(DateTime.UtcNow),
        recipients = await db.DigestRecipients.AsNoTracking().OrderBy(row => row.Email)
            .Select(row => new { row.Id, row.Email }).ToListAsync(cancellationToken)
    });

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Add(AddRecipient request, CancellationToken cancellationToken)
    {
        var email = request.Email?.Trim();
        if (email is not { Length: > 0 and <= 254 } || email.Contains('\r') || email.Contains('\n') ||
            !MailAddress.TryCreate(email, out var address) || !string.Equals(email, address.Address, StringComparison.Ordinal))
            return BadRequest(new { message = "Ange en giltig e-postadress." });

        var normalized = address.Address.ToLowerInvariant();
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "DigestRecipients" ("Email", "AddedAt") VALUES ({normalized}, {DateTime.UtcNow})
            ON CONFLICT ("Email") DO NOTHING;
            """, cancellationToken);
        if (rows == 0) return Conflict(new { message = "Adressen finns redan på listan." });
        return NoContent();
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Remove(long id, CancellationToken cancellationToken)
    {
        var rows = await db.DigestRecipients.Where(row => row.Id == id).ExecuteDeleteAsync(cancellationToken);
        return rows == 0 ? NotFound() : NoContent();
    }

    [HttpPost("send")]
    public async Task<IActionResult> SendTest(CancellationToken cancellationToken)
    {
        if (!mail.Configured)
            return BadRequest(new { message = "Veckomejlet är inte konfigurerat. Konfigurera SMTP-inställningarna först." });

        var recipients = await db.DigestRecipients.AsNoTracking()
            .OrderBy(row => row.Email).ToListAsync(cancellationToken);
        if (recipients.Count == 0)
            return BadRequest(new { message = "Inga mottagare har lagts till." });

        var since = DigestMail.PreviousCutoff(DateTime.UtcNow);
        var cutoff = DigestMail.LatestCutoff(DateTime.UtcNow);
        var weeks = await db.Opportunities.AsNoTracking()
            .Where(item => item.CreatedAt >= since && item.CreatedAt < cutoff && item.SourceName != "STIM (mock)")
            .Select(item => new { item.Title, item.SourceName, item.SourceUrl, item.Deadline, item.MatchScore })
            .ToListAsync(cancellationToken);

        var localEnd = TimeZoneInfo.ConvertTimeFromUtc(cutoff, DigestMail.Stockholm);
        var localStart = TimeZoneInfo.ConvertTimeFromUtc(since, DigestMail.Stockholm);
        var subject = $"Funding Radar – testutskick {localEnd:yyyy-MM-dd}";
        var body = new StringBuilder()
            .AppendLine($"Period: {localStart:yyyy-MM-dd HH:mm} till {localEnd:yyyy-MM-dd HH:mm} (svensk tid).")
            .AppendLine($"Nya utlysningar: {weeks.Count}").AppendLine()
            .AppendLine("Detta är ett testutskick.").AppendLine();
        foreach (var w in weeks)
        {
            body.AppendLine(w.Title).AppendLine($"Källa: {w.SourceName}");
            if (w.Deadline is DateTime dl)
                body.AppendLine($"Sista ansökningsdag: {TimeZoneInfo.ConvertTimeFromUtc(dl, DigestMail.Stockholm):yyyy-MM-dd}");
            if (w.MatchScore is double score)
                body.AppendLine($"Matchning: {Math.Round(score)} %");
            if (Uri.TryCreate(w.SourceUrl, UriKind.Absolute, out var source) && source.Scheme == "https")
                body.AppendLine(source.AbsoluteUri);
            body.AppendLine();
        }
        body.AppendLine("Öppna inkorgen: https://fundingradar.node2.3dinteractive.cloud/");

        foreach (var r in recipients)
            await mail.SendAsync(r.Email, subject, body.ToString(), cancellationToken);

        return Ok(new { message = $"Testutskick skickat till {recipients.Count} mottagare." });
    }

    public sealed record AddRecipient(string? Email);
}
