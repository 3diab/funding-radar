#nullable enable

using System;
using System.Linq;
using System.Net.Mail;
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

    public sealed record AddRecipient(string? Email);
}
