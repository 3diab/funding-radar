#nullable enable

using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/guest/auth")]
[AllowAnonymous]
[EnableRateLimiting("guest-auth")]
[Consumes("application/json")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GuestAccessController(AppDbContext db, GuestAccounts accounts, GuestSecrets secrets,
    IPasswordHasher<GuestAccount> passwords, TimeProvider clock) : ControllerBase
{
    private static readonly GuestAccount UnknownAccount = new();
    private static readonly string UnknownPasswordHash =
        new PasswordHasher<GuestAccount>().HashPassword(UnknownAccount, GuestAccounts.NewToken());

    [HttpPost("accept")]
    public async Task<IActionResult> Accept(TokenInput input, CancellationToken token)
    {
        if (secrets.Protector is null) return Unavailable();
        var email = await accounts.FindEmailAsync(input.Token, token);
        if (email is null) return InvalidInvite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await accounts.LockAsync(email, token);
        var now = clock.GetUtcNow().UtcDateTime;
        var item = await accounts.FindAsync(input.Token, token);
        if (item is null || !GuestAccounts.IsLive(item, now) ||
            item.Kind is not (GuestChallengeKind.Invitation or GuestChallengeKind.Recovery)) return InvalidInvite();
        var guest = await db.GuestAccounts.AsNoTracking().SingleOrDefaultAsync(user => user.Email == email, token);
        if (item.Kind == GuestChallengeKind.Invitation ? guest != null :
            guest is null || guest.Id != item.GuestId || guest.SessionVersion != item.SessionVersion ||
            guest.RevokedAt == null) return InvalidInvite();

        var secret = TotpService.GenerateSecret();
        var next = GuestAccounts.NewToken();
        item.Kind = GuestChallengeKind.Enrollment;
        item.TokenHash = GuestAccounts.Hash(next);
        item.ExpiresAt = now.AddMinutes(15);
        item.ProtectedTotp = secrets.Protector.Protect(secret);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return Ok(new { token = next, secret, otpauth = TotpService.OtpauthUri(secret, email, "Funding Radar Gäst") });
    }

    [HttpPost("enroll")]
    public async Task<IActionResult> Enroll(EnrollInput input, CancellationToken token)
    {
        if (secrets.Protector is null) return Unavailable();
        if (input.Password is not { Length: >= 12 and <= 256 } || string.IsNullOrWhiteSpace(input.Password))
            return BadRequest(new { message = "Välj ett lösenord med minst 12 tecken." });
        var email = await accounts.FindEmailAsync(input.Token, token);
        if (email is null) return InvalidInvite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await accounts.LockAsync(email, token);
        var now = clock.GetUtcNow();
        var item = await accounts.FindAsync(input.Token, token);
        if (item is null || !GuestAccounts.IsLive(item, now.UtcDateTime) ||
            item.Kind != GuestChallengeKind.Enrollment || item.ProtectedTotp is null) return InvalidInvite();
        var guest = await db.GuestAccounts.SingleOrDefaultAsync(user => user.Email == email, token);
        if (item.GuestId == null ? guest != null :
            guest is null || guest.Id != item.GuestId || guest.SessionVersion != item.SessionVersion ||
            guest.RevokedAt == null) return InvalidInvite();
        var step = TotpService.MatchStep(secrets.Protector.Unprotect(item.ProtectedTotp), input.Code, now);
        if (step is null)
            return await RejectCodeAsync(item, tx, token);

        var recovery = guest != null;
        if (guest is null)
        {
            guest = new GuestAccount { Email = email, InvitedBy = item.InvitedBy, CreatedAt = now.UtcDateTime };
            db.GuestAccounts.Add(guest);
        }
        guest.PasswordHash = passwords.HashPassword(guest, input.Password);
        guest.ProtectedTotp = item.ProtectedTotp;
        guest.LastTotpStep = step.Value;
        guest.RevokedAt = null;
        item.UsedAt = now.UtcDateTime;
        item.ProtectedTotp = null;
        await accounts.CloseChallengesAsync(email, item.Id, now.UtcDateTime, token);
        await db.SaveChangesAsync(token);
        accounts.Audit(email, recovery ? "GuestRecoveryCompleted" : "GuestInvitationAccepted",
            $"GuestId={guest.Id}; ChallengeId={item.Id}", now.UtcDateTime);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await SignedInAsync(guest);
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginInput input, CancellationToken token)
    {
        if (secrets.Protector is null) return Unavailable();
        var email = GuestAccounts.NormalizeEmail(input.Email);
        if (email is null || input.Password is not { Length: > 0 and <= 256 }) return InvalidLogin();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await accounts.LockAsync(email, token);
        var guest = await db.GuestAccounts.SingleOrDefaultAsync(user => user.Email == email && user.RevokedAt == null, token);
        var verified = passwords.VerifyHashedPassword(guest ?? UnknownAccount, guest?.PasswordHash ?? UnknownPasswordHash,
            input.Password);
        if (guest is null || verified == PasswordVerificationResult.Failed) return InvalidLogin();
        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
            guest.PasswordHash = passwords.HashPassword(guest, input.Password);

        var now = clock.GetUtcNow().UtcDateTime;
        var next = GuestAccounts.NewToken();
        db.GuestChallenges.Add(new GuestChallenge
        {
            Email = email, GuestId = guest.Id, InvitedBy = guest.InvitedBy, SessionVersion = guest.SessionVersion,
            Kind = GuestChallengeKind.SignIn, TokenHash = GuestAccounts.Hash(next), CreatedAt = now, ExpiresAt = now.AddMinutes(5),
        });
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return Ok(new { token = next });
    }

    [HttpPost("totp")]
    public async Task<IActionResult> Totp(CodeInput input, CancellationToken token)
    {
        if (secrets.Protector is null) return Unavailable();
        var email = await accounts.FindEmailAsync(input.Token, token);
        if (email is null) return InvalidLogin();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await accounts.LockAsync(email, token);
        var now = clock.GetUtcNow();
        var item = await accounts.FindAsync(input.Token, token);
        if (item is null || !GuestAccounts.IsLive(item, now.UtcDateTime) || item.Kind != GuestChallengeKind.SignIn)
            return InvalidLogin();
        var guest = await db.GuestAccounts.SingleOrDefaultAsync(user => user.Id == item.GuestId, token);
        if (guest is null || guest.RevokedAt != null || guest.SessionVersion != item.SessionVersion) return InvalidLogin();
        var step = TotpService.MatchStep(secrets.Protector.Unprotect(guest.ProtectedTotp), input.Code, now);
        if (step is null || step <= guest.LastTotpStep)
            return await RejectCodeAsync(item, tx, token);

        guest.LastTotpStep = step.Value;
        item.UsedAt = now.UtcDateTime;
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await SignedInAsync(guest);
    }

    private async Task<IActionResult> RejectCodeAsync(GuestChallenge item,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, CancellationToken token)
    {
        item.Attempts++;
        if (item.Attempts >= GuestAccounts.MaxCodeAttempts) item.ProtectedTotp = null;
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return Unauthorized(new { message = item.Attempts >= GuestAccounts.MaxCodeAttempts
            ? "För många försök. Börja om." : "Koden kunde inte verifieras. Försök med en ny kod." });
    }

    private async Task<IActionResult> SignedInAsync(GuestAccount guest)
    {
        var scheme = FundingRadarAuthentication.GuestScheme;
        var identity = new ClaimsIdentity([
            new(ClaimTypes.NameIdentifier, guest.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(FundingRadarAuthentication.GuestVersionClaim, guest.SessionVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ], scheme);
        await HttpContext.SignInAsync(scheme, new ClaimsPrincipal(identity));
        return NoContent();
    }

    private IActionResult InvalidInvite() => BadRequest(new { message = "Länken är ogiltig eller har gått ut. Be om en ny inbjudan." });
    private IActionResult InvalidLogin() => Unauthorized(new { message = "Gästinloggningen kunde inte verifieras." });
    private IActionResult Unavailable() => StatusCode(503, new { message = "Gästinloggningen är inte konfigurerad." });

    public sealed record TokenInput(string? Token);
    public sealed record LoginInput(string? Email, string? Password);
    public sealed record CodeInput(string? Token, string? Code);
    public sealed record EnrollInput(string? Token, string? Password, string? Code);
}
