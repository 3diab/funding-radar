#nullable enable

using System;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/access")]
public class AccessController : ControllerBase
{
    // Salted verifier for the shared password. The password itself is never sent to the frontend.
    private static readonly byte[] Salt = Convert.FromHexString("f95399dbc8f4074bdd065084330cbe0c50cd8161d915bbac");
    private static readonly byte[] Verifier = Convert.FromHexString("54074806250e4166c3773f65c5a70bcf614016f7d2cb83e7d776bb902e84303f");

    [HttpGet]
    public IActionResult Status() => NoContent();

    [HttpPost]
    [AllowAnonymous]
    [Consumes("application/json")]
    [EnableRateLimiting("unlock")]
    public async Task<IActionResult> Unlock(UnlockRequest request)
    {
        if (request.Password is not { Length: > 0 and <= 256 })
            return Unauthorized();

        var candidate = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(request.Password),
            Salt, 600_000, HashAlgorithmName.SHA256, Verifier.Length);
        if (!CryptographicOperations.FixedTimeEquals(candidate, Verifier))
            return Unauthorized();

        var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        await HttpContext.SignInAsync(scheme, new ClaimsPrincipal(
            new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "Funding Radar") }, scheme)));
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> Lock()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignOutAsync(ProposalStudioController.Scheme);
        return NoContent();
    }

    public sealed record UnlockRequest(string? Password);
}
