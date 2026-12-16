#nullable enable

using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/company-library")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class CompanyLibraryController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken token) => Ok(await db.CompanyLibraryEntries.AsNoTracking()
        .OrderByDescending(entry => entry.UpdatedAt)
        .Select(entry => new { entry.Id, entry.Kind, entry.Title, entry.Approved, entry.UpdatedAt })
        .ToListAsync(token));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken token)
    {
        var entry = await db.CompanyLibraryEntries.AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == id, token);
        return entry is null ? NotFound() : Ok(entry);
    }

    [HttpPost]
    [RequestSizeLimit(1_000_000)]
    public async Task<IActionResult> Add(EntryInput input, CancellationToken token)
    {
        var entry = Validate(input);
        if (entry == null) return InvalidEntry();
        db.CompanyLibraryEntries.Add(entry);
        await db.SaveChangesAsync(token);
        return CreatedAtAction(nameof(Get), new { entry.Id }, entry);
    }

    [HttpPut("{id:long}")]
    [RequestSizeLimit(1_000_000)]
    public async Task<IActionResult> Update(long id, EntryInput input, CancellationToken token)
    {
        var entry = Validate(input);
        if (entry == null || input.Version is < 1 or int.MaxValue) return InvalidEntry();
        var updated = await db.CompanyLibraryEntries.Where(row => row.Id == id && row.Version == input.Version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Kind, entry.Kind)
                .SetProperty(row => row.Title, entry.Title).SetProperty(row => row.Content, entry.Content)
                .SetProperty(row => row.SourceUrl, entry.SourceUrl).SetProperty(row => row.Approved, entry.Approved)
                .SetProperty(row => row.Version, row => row.Version + 1)
                .SetProperty(row => row.UpdatedAt, entry.UpdatedAt), token);
        if (updated == 0) return Conflict(new { message = "Underlaget har ändrats eller tagits bort. Öppna den sparade versionen igen." });
        entry.Id = id;
        entry.Version = input.Version + 1;
        return Ok(entry);
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Remove(long id, [FromQuery] int version, CancellationToken token)
    {
        if (version < 1) return InvalidEntry();
        var deleted = await db.CompanyLibraryEntries.Where(row => row.Id == id && row.Version == version)
            .ExecuteDeleteAsync(token);
        if (deleted > 0)
        {
            db.AuditLogs.Add(new AuditEntry
            {
                At = DateTime.UtcNow, Email = User.FindFirst(ClaimTypes.Email)?.Value ?? "okänd",
                Action = "Ta bort företagsunderlag", Detail = $"Underlag {id}, version {version}",
            });
            await db.SaveChangesAsync(token);
            return NoContent();
        }
        return Conflict(new { message = "Underlaget har ändrats eller tagits bort. Öppna den sparade versionen igen." });
    }

    private BadRequestObjectResult InvalidEntry() =>
        BadRequest(new { message = "Ange kategori och titel. En källänk måste börja med http eller https." });

    private static CompanyLibraryEntry? Validate(EntryInput input)
    {
        var title = input.Title?.Trim();
        if (input.Kind is not ("profile" or "project" or "proposal") ||
            title is not { Length: > 0 and <= 200 } || input.Content?.Length > 120_000) return null;

        var source = input.SourceUrl?.Trim();
        if (!string.IsNullOrEmpty(source) && (source.Length > 2048 || !Uri.TryCreate(source, UriKind.Absolute, out var url) ||
            url.Scheme is not ("https" or "http") || url.UserInfo.Length != 0)) return null;

        return new CompanyLibraryEntry { Kind = input.Kind, Title = title, Content = input.Content ?? "",
            SourceUrl = string.IsNullOrEmpty(source) ? null : source, Approved = input.Approved };
    }

    public sealed record EntryInput(string? Kind, string? Title, string? Content, string? SourceUrl, bool Approved, int Version);
}
