#nullable enable

using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/keywords")]
public class KeywordsController(MatchingService matching) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken) =>
        Ok(await matching.GetKeywordsAsync(cancellationToken));

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Add(AddKeyword request, CancellationToken cancellationToken)
    {
        var keyword = request.Keyword?.Trim();
        if (string.IsNullOrEmpty(keyword) || keyword.Length > 80 || keyword.IndexOfAny([';', ',', '\r', '\n']) >= 0)
            return BadRequest(new { message = "Ange ett nyckelord eller en fras åt gången." });
        if (!await matching.AddKeywordAsync(keyword, cancellationToken))
            return Conflict(new { message = "Nyckelordet finns redan." });
        return Ok(await matching.GetKeywordsAsync(cancellationToken));
    }

    public sealed record AddKeyword(string? Keyword);
}
