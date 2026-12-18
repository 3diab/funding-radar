#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/guest-invitations")]
[Authorize(AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GuestInvitationsController(AppDbContext db, GuestAccounts accounts, GuestSecrets secrets,
    DigestMail mail, IConfiguration configuration, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken token)
    {
        var actor = await CompanyUserAsync(token);
        if (actor is null) return Forbid();
        var admin = User.IsInRole("admin");
        var now = clock.GetUtcNow().UtcDateTime;
        var invitations = await db.GuestChallenges.AsNoTracking().Where(item =>
                (admin || item.InvitedBy == actor.Id) && item.Kind != GuestChallengeKind.SignIn &&
                item.UsedAt == null && item.ExpiresAt > now)
            .OrderByDescending(item => item.Id).Take(100)
            .Select(item => new { item.Id, item.Email, item.ExpiresAt }).ToListAsync(token);
        var guests = await db.GuestAccounts.AsNoTracking().Where(guest => admin || guest.InvitedBy == actor.Id)
            .OrderByDescending(guest => guest.Id).Take(100)
            .Select(guest => new { guest.Id, guest.Email, guest.RevokedAt }).ToListAsync(token);
        return Ok(new { invitations, guests, canRecover = admin });
    }

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Invite(InvitationInput input, CancellationToken token)
    {
        var actor = await CompanyUserAsync(token);
        if (actor is null) return Forbid();
        var email = GuestAccounts.NormalizeEmail(input.Email);
        if (email is null) return BadRequest(new { message = "Ange en giltig e-postadress." });
        return await SendAsync(actor, email, null, token);
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Cancel(long id, CancellationToken token)
    {
        var actor = await CompanyUserAsync(token);
        if (actor is null) return Forbid();
        var admin = User.IsInRole("admin");
        var now = clock.GetUtcNow().UtcDateTime;
        var query = db.GuestChallenges.Where(item => item.Id == id && (admin || item.InvitedBy == actor.Id) &&
            item.Kind != GuestChallengeKind.SignIn && item.UsedAt == null);
        var email = await query.Select(item => item.Email).SingleOrDefaultAsync(token);
        if (email is null) return NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await accounts.LockAsync(email, token);
        if (await query.ExecuteUpdateAsync(set => set.SetProperty(item => item.UsedAt, now)
            .SetProperty(item => item.ProtectedTotp, (string?)null), token) == 0) return NotFound();
        accounts.Audit(actor.Email, "GuestInvitationCancelled", $"ChallengeId={id}", now);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return NoContent();
    }

    [HttpDelete("accounts/{id:long}")]
    public async Task<IActionResult> Revoke(long id, CancellationToken token)
    {
        var actor = await CompanyUserAsync(token);
        if (actor is null) return Forbid();
        var admin = User.IsInRole("admin");
        var query = db.GuestAccounts.Where(guest => guest.Id == id && (admin || guest.InvitedBy == actor.Id));
        var email = await query.Select(item => item.Email).SingleOrDefaultAsync(token);
        if (email is null) return NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await accounts.LockAsync(email, token);
        var now = clock.GetUtcNow().UtcDateTime;
        var guest = await query.SingleAsync(token);
        guest.RevokedAt ??= now;
        guest.SessionVersion++;
        await accounts.CloseChallengesAsync(email, 0, now, token);
        accounts.Audit(actor.Email, "GuestRevoked", $"GuestId={id}", now);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return NoContent();
    }

    [HttpPost("accounts/{id:long}/recover")]
    [Authorize(Policy = "Admin")]
    [Consumes("application/json")]
    public async Task<IActionResult> Recover(long id, RecoveryInput input, CancellationToken token)
    {
        var actor = await CompanyUserAsync(token);
        if (actor is null) return Forbid();
        if (!input.IdentityVerified) return BadRequest(new { message = "Verifiera gästens identitet först." });
        var email = await db.GuestAccounts.Where(guest => guest.Id == id)
            .Select(guest => guest.Email).SingleOrDefaultAsync(token);
        return email is null ? NotFound() : await SendAsync(actor, email, id, token);
    }

    private async Task<IActionResult> SendAsync(AppUser actor, string email, long? recoveryId, CancellationToken token)
    {
        var origin = PublicOrigin(configuration["Guests:PublicOrigin"]);
        if (origin is null || !mail.Configured || secrets.Protector is null)
            return StatusCode(503, new { message = "Gästinbjudningar är inte konfigurerade." });

        var value = GuestAccounts.NewToken();
        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            // Serialize the send quotas across concurrent invitations, including different addresses.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157461)", token);
            await accounts.LockAsync(email, token);
            var now = clock.GetUtcNow().UtcDateTime;
            var recent = db.GuestChallenges.Where(item => item.Kind != GuestChallengeKind.SignIn);
            if (await recent.CountAsync(item => item.InvitedBy == actor.Id && item.CreatedAt >= now.AddDays(-1), token) >= 20 ||
                await recent.CountAsync(item => item.Email == email && item.CreatedAt >= now.AddHours(-1), token) >= 3)
                return StatusCode(429, new { message = "För många inbjudningar. Försök igen senare." });
            var guest = await db.GuestAccounts.SingleOrDefaultAsync(item => item.Email == email, token);
            if (guest != null && recoveryId == null)
                return Conflict(new { message = "Adressen har redan ett gästkonto." });
            if (recoveryId != null && (guest is null || guest.Id != recoveryId)) return NotFound();
            if (guest != null)
            {
                guest.RevokedAt ??= now;
                guest.SessionVersion++;
                await accounts.CloseChallengesAsync(email, 0, now, token);
            }
            var item = new GuestChallenge
            {
                Email = email, InvitedBy = actor.Id, GuestId = guest?.Id, SessionVersion = guest?.SessionVersion,
                Kind = guest is null ? GuestChallengeKind.Invitation : GuestChallengeKind.Recovery,
                TokenHash = GuestAccounts.Hash(value), CreatedAt = now, ExpiresAt = now.AddHours(48),
            };
            db.GuestChallenges.Add(item);
            await db.SaveChangesAsync(token);
            accounts.Audit(actor.Email, guest is null ? "GuestInvitationCreated" : "GuestRecoveryStarted",
                $"ChallengeId={item.Id}" + (guest is null ? "" : $"; GuestId={guest.Id}"), now);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
        }

        try
        {
            await mail.SendGuestInvitationAsync(email, new Uri(origin, "/guest#" + value), recoveryId != null, token);
        }
        catch (Exception ex) when (ex is SmtpException or IOException || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return StatusCode(502, new { message = "Mejlet kunde inte bekräftas. Kontrollera listan eller försök igen." });
        }
        return NoContent();
    }

    internal static Uri? PublicOrigin(string? input) =>
        Uri.TryCreate(input, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.UserInfo.Length == 0 && url.AbsolutePath == "/" && url.Query.Length == 0 && url.Fragment.Length == 0
        ? url : null;

    private Task<AppUser?> CompanyUserAsync(CancellationToken token)
    {
        var email = User.FindFirstValue(ClaimTypes.Email);
        return email is null ? Task.FromResult<AppUser?>(null) :
            db.AppUsers.AsNoTracking().SingleOrDefaultAsync(user => user.Email == email, token);
    }

    public sealed record InvitationInput(string? Email);
    public sealed record RecoveryInput(bool IdentityVerified);
}
