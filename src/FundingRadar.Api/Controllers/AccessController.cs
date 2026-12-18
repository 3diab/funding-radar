#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/access")]
public class AccessController(AppDbContext db, SupabaseIdentity auth, IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    public IActionResult Status()
    {
        Response.Headers[GuestPilot.HeaderName] = GuestPilot.Enabled(configuration) ? "true" : "false";
        return NoContent();
    }

    /// <summary>
    /// Step 1: email + password against the shared PVT Supabase Auth project. Returns
    /// either the TOTP step or, for first-time users, a fresh authenticator secret.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [Consumes("application/json")]
    [EnableRateLimiting("unlock")]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken token)
    {
        if (request.Email is not { Length: > 0 and <= 256 } || !request.Email.Contains('@') ||
            request.Password is not { Length: > 0 and <= 256 })
            return BadRequest(new { message = "Ange e-post och lösenord." });

        var login = await auth.LoginAsync(request.Email, request.Password, token);
        if (login.Error is not null)
            return login.Error switch
            {
                "not-configured" => StatusCode(503, new { message = "Inloggningen är inte konfigurerad på servern." }),
                "unreachable" => StatusCode(503, new { message = "Kunde inte nå inloggningen. Försök igen." }),
                _ => Unauthorized(new { message = "E-post eller lösenord stämmer inte." }),
            };

        var user = await db.AppUsers.SingleOrDefaultAsync(existing => existing.Email == login.Email, token)
            ?? new AppUser { Email = login.Email!, CreatedAt = DateTime.UtcNow };
        if (!string.IsNullOrWhiteSpace(login.Name)) user.Name = login.Name;
        else if (string.IsNullOrWhiteSpace(user.Name)) user.Name = login.Email!.Split('@')[0];
        user.LastLoginAt = DateTime.UtcNow;
        if (user.Id == 0) db.AppUsers.Add(user);
        await db.SaveChangesAsync(token);

        if (!user.TotpEnabled)
        {
            var secret = TotpService.GenerateSecret();
            return Ok(new { status = "enroll", accessToken = login.AccessToken, secret,
                otpauth = TotpService.OtpauthUri(secret, user.Email) });
        }
        return Ok(new { status = "totp", accessToken = login.AccessToken,
            message = "Ange koden från autentiseringsappen." });
    }

    /// <summary>Step 2 for enrolled users: the six-digit authenticator code.</summary>
    [HttpPost("totp")]
    [AllowAnonymous]
    [Consumes("application/json")]
    [EnableRateLimiting("unlock")]
    public async Task<IActionResult> Totp(TotpRequest request, CancellationToken token)
    {
        var person = await VerifyAsync(request.AccessToken, token);
        if (person is null) return Unauthorized(new { message = "Inloggningen har upphört. Logga in igen." });
        var user = await db.AppUsers.SingleOrDefaultAsync(existing => existing.Email == person.Email, token);
        if (user is null || !user.TotpEnabled || !TotpService.Verify(user.TotpSecret, request.Code, DateTimeOffset.UtcNow))
            return Unauthorized(new { message = "Koden stämmer inte. Försök igen." });
        return await SignedIn(user);
    }

    /// <summary>First login: confirm the authenticator code, then the session is issued.</summary>
    [HttpPost("enroll")]
    [AllowAnonymous]
    [Consumes("application/json")]
    [EnableRateLimiting("unlock")]
    public async Task<IActionResult> Enroll(EnrollRequest request, CancellationToken token)
    {
        var person = await VerifyAsync(request.AccessToken, token);
        if (person is null) return Unauthorized(new { message = "Inloggningen har upphört. Logga in igen." });
        var user = await db.AppUsers.SingleOrDefaultAsync(existing => existing.Email == person.Email, token);
        if (user is null) return Unauthorized(new { message = "Inloggningen har upphört. Logga in igen." });
        if (user.TotpEnabled)
            return TotpService.Verify(user.TotpSecret, request.Code, DateTimeOffset.UtcNow)
                ? await SignedIn(user)
                : Unauthorized(new { message = "Koden stämmer inte. Försök igen." });
        if (!TotpService.Verify(request.Secret, request.Code, DateTimeOffset.UtcNow))
            return Unauthorized(new { message = "Koden stämmer inte. Försök igen." });
        user.TotpSecret = request.Secret;
        user.TotpEnabled = true;
        await db.SaveChangesAsync(token);
        return await SignedIn(user);
    }

    [HttpDelete]
    public async Task<IActionResult> Lock()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return NoContent();
    }

    public sealed record LoginRequest(string? Email, string? Password);
    public sealed record TotpRequest(string? AccessToken, string? Code);
    public sealed record EnrollRequest(string? AccessToken, string? Secret, string? Code);

    private Task<SupabaseIdentity.Identity?> VerifyAsync(string? accessToken, CancellationToken token) =>
        string.IsNullOrWhiteSpace(accessToken)
            ? Task.FromResult<SupabaseIdentity.Identity?>(null)
            : auth.VerifyAsync(accessToken, token);

    private async Task<IActionResult> SignedIn(AppUser user)
    {
        var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Email, user.Email),
        };
        // Destructive shared actions (deleting a proposal for everyone) are reserved
        // for the addresses listed in the AdminEmails server configuration.
        if (IsAdmin(user.Email)) claims.Add(new Claim(ClaimTypes.Role, "admin"));
        await HttpContext.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity(claims, scheme)));
        return Status();
    }

    private bool IsAdmin(string email) =>
        (configuration["AdminEmails"] ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(admin => string.Equals(admin, email, StringComparison.OrdinalIgnoreCase));
}
