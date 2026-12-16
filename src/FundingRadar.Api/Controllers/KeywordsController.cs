#nullable enable

using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/keywords")]
public class KeywordsController(MatchingService matching, AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken) =>
        Ok(await matching.GetGroupedAsync(cancellationToken));

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Add(AddKeyword request, CancellationToken cancellationToken)
    {
        var keyword = request.Keyword?.Trim();
        if (string.IsNullOrEmpty(keyword) || keyword.Length > 80 || keyword.IndexOfAny([';', ',', '\r', '\n']) >= 0)
            return BadRequest(new { message = "Ange ett nyckelord eller en fras åt gången." });
        if (!await matching.AddKeywordAsync(keyword, request.Category, cancellationToken))
            return Conflict(new { message = "Nyckelordet finns redan." });
        return Ok(await matching.GetGroupedAsync(cancellationToken));
    }

    [HttpDelete]
    public async Task<IActionResult> Remove([FromQuery] string keyword, CancellationToken cancellationToken)
    {
        var trimmed = keyword?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return BadRequest(new { message = "Ange ett nyckelord att ta bort." });
        if (!await matching.RemoveKeywordAsync(trimmed, cancellationToken))
            return NotFound(new { message = "Nyckelordet hittades inte." });
        db.AuditLogs.Add(new AuditEntry
        {
            At = DateTime.UtcNow, Email = User.FindFirst(ClaimTypes.Email)?.Value ?? "okänd",
            Action = "Ta bort nyckelord", Detail = trimmed,
        });
        await db.SaveChangesAsync(cancellationToken);
        return Ok(await matching.GetGroupedAsync(cancellationToken));
    }

    [HttpPut]
    [Consumes("application/json")]
    public async Task<IActionResult> Move(MoveKeyword request, CancellationToken cancellationToken)
    {
        var keyword = request.Keyword?.Trim();
        if (string.IsNullOrEmpty(keyword) || keyword.Length > 80)
            return BadRequest(new { message = "Ange ett nyckelord att flytta." });
        if (!await matching.SetCategoryAsync(keyword, request.Category ?? string.Empty, cancellationToken))
            return NotFound(new { message = "Nyckelordet eller gruppen finns inte." });
        return Ok(await matching.GetGroupedAsync(cancellationToken));
    }

    public sealed record AddKeyword(string? Keyword, string? Category);
    public sealed record MoveKeyword(string? Keyword, string? Category);
}
