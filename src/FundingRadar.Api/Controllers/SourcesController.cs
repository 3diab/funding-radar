#nullable enable

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Api.Services;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/sources")]
public class SourcesController(AppDbContext db, SourceCatalog catalog) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        await catalog.EnsureAsync(cancellationToken);
        return Ok(await db.FundingSources.AsNoTracking().Where(s => s.Active)
            .OrderBy(s => s.Name).ToListAsync(cancellationToken));
    }

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Add(AddSource request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 120 || request.Url?.Length > 2048 ||
            !Uri.TryCreate(request.Url, UriKind.Absolute, out var url) ||
            (url.Scheme != "https" && url.Scheme != "http") || url.UserInfo.Length != 0)
            return BadRequest(new { message = "Ange ett namn och en giltig webbadress." });

        var address = new UriBuilder(url) { Fragment = "" }.Uri.AbsoluteUri;
        if (address.TrimEnd('/') == SourceCatalog.VinnovaUrl.TrimEnd('/'))
            address = SourceCatalog.VinnovaUrl;
        if (address.TrimEnd('/') == SourceCatalog.EurostarsUrl.TrimEnd('/'))
            address = SourceCatalog.EurostarsUrl;

        await catalog.EnsureAsync(cancellationToken);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FundingSources" ("Name", "Url", "Kind", "Active")
            VALUES ({name}, {address}, 'reference', TRUE)
            ON CONFLICT ("Url") DO UPDATE SET "Name" = EXCLUDED."Name", "Active" = TRUE
            WHERE NOT "FundingSources"."Active";
            """, cancellationToken);
        if (inserted == 0) return Conflict(new { message = "Källan finns redan." });
        return NoContent();
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Remove(long id, CancellationToken cancellationToken)
    {
        await catalog.EnsureAsync(cancellationToken);
        var removed = await db.FundingSources.Where(s => s.Id == id && s.Active)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Active, false), cancellationToken);
        if (removed == 0) return NotFound();
        return NoContent();
    }

    public sealed record AddSource(string? Name, string? Url);
}
