#nullable enable

using System;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/proposal-studio")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ProposalStudioController(IConfiguration configuration) : ControllerBase
{
    internal const string Scheme = "ProposalStudio";

    [HttpGet]
    public async Task<IActionResult> Rehearsal()
    {
        var session = await HttpContext.AuthenticateAsync(Scheme);
        if (!session.Succeeded || !Configured || session.Principal?.Identity?.Name != configuration["ProposalStudio:Username"])
            return Unauthorized(new { configured = Configured });

        return Ok(new
        {
            call = "Creative Europe MEDIA 2027 · Video games and immersive content",
            callUrl = "https://ec.europa.eu/info/funding-tenders/opportunities/portal/screen/opportunities/topic-details/CREA-MEDIA-2027-DEVVGIM",
            ficheUrl = "https://ec.europa.eu/info/funding-tenders/opportunities/docs/2021-2027/crea/wp-call/2027/call-fiche_crea-media-2027-devvgim_en.pdf",
            project = "Harbour Stories XR",
            checks = new[]
            {
                new { label = "Sista ansökningsdag", value = "2 februari 2027 kl. 17.00 CET", section = "§4" },
                new { label = "Sökande och partner", value = "En sökande är tillåten. Ett konsortium kräver minst två stödmottagare.", section = "§6" },
                new { label = "Stöd och medfinansiering", value = "Högst 200 000 EUR och 60 %. Vid en fiktiv budget på 300 000 EUR blir stödet 180 000 EUR.", section = "§10" },
                new { label = "Underlag saknas", value = "Tidigare kommersiell distribution, rättigheter, ägaruppgifter och kostnadsunderlag behöver styrkas.", section = "§§5–6" },
            },
            draft = "I den fiktiva övningen Harbour Stories XR utforskar besökaren en historisk hamn genom en sammanhängande interaktiv berättelse. Projektidén ska prövas i en första spelbar prototyp. Målmarknad, distributionspartner och rättigheter återstår att bekräfta."
        });
    }

    [HttpPost("access")]
    [EnableRateLimiting("unlock")]
    [Consumes("application/json")]
    public async Task<IActionResult> Unlock(Credentials request)
    {
        if (!Configured || request.Username != configuration["ProposalStudio:Username"] ||
            request.Password is not { Length: > 0 and <= 256 } ||
            !CryptographicOperations.FixedTimeEquals(Hash(request.Password), Hash(configuration["ProposalStudio:Password"]!)))
            return Unauthorized(new { configured = Configured });

        await HttpContext.SignInAsync(Scheme, new ClaimsPrincipal(
            new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, request.Username!) }, Scheme)));
        return NoContent();
    }

    [HttpDelete("access")]
    public async Task<IActionResult> Lock()
    {
        await HttpContext.SignOutAsync(Scheme);
        return NoContent();
    }

    private bool Configured => !string.IsNullOrWhiteSpace(configuration["ProposalStudio:Username"]) &&
        configuration["ProposalStudio:Password"] is { Length: >= 16 and <= 256 };

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    public sealed record Credentials(string? Username, string? Password);
}
