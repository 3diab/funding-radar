#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Authentication;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/guest/drafts")]
[Authorize(AuthenticationSchemes = FundingRadarAuthentication.GuestScheme)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GuestDraftsController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    private long GuestId => long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

    private IQueryable<GuestDraft> Owned => db.GuestDrafts.AsNoTracking().Where(draft => draft.GuestId == GuestId);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken token) => Ok(await Owned
        .OrderByDescending(draft => draft.UpdatedAt)
        .Select(draft => new { draft.OpportunityId, draft.Title, draft.SourceName, draft.SourceUrl, draft.UpdatedAt })
        .ToListAsync(token));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken token)
    {
        var draft = await Owned.Where(draft => draft.OpportunityId == id)
            .Select(draft => new { draft.OpportunityId, draft.Title, draft.SourceName, draft.SourceUrl,
                draft.Content, draft.Version, draft.UpdatedAt })
            .SingleOrDefaultAsync(token);
        return draft is null ? NotFound() : Ok(draft);
    }

    [HttpPut("{id:long}")]
    [Consumes("application/json")]
    [RequestSizeLimit(ProposalDraftsController.DraftContentLimit * 6 + 1_024)]
    public async Task<IActionResult> Save(long id, ProposalDraftsController.DraftUpdate request, CancellationToken token)
    {
        if (request.Content is not { Length: <= ProposalDraftsController.DraftContentLimit } content ||
            content.Contains('\0') || request.Version is < 0 or int.MaxValue ||
            (request.Version == 0 && string.IsNullOrWhiteSpace(content)))
            return BadRequest(new { message = "Utkastet är för långt eller har ett ogiltigt format." });

        var now = clock.GetUtcNow().UtcDateTime;
        var owned = Owned.Where(draft => draft.OpportunityId == id);
        if (request.Version == 0)
        {
            if (await owned.AnyAsync(token)) return Stale();
            var call = await GuestController.PublicCalls(db.Opportunities.AsNoTracking().Where(call => call.Id == id), now)
                .SingleOrDefaultAsync(token);
            if (call is null) return Missing();
            // The public snapshot is intentionally independent of the importer's opportunity row.
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO guest."GuestDrafts" ("GuestId", "OpportunityId", "Title", "SourceName", "SourceUrl",
                    "Content", "Version", "UpdatedAt")
                VALUES ({GuestId}, {id}, {call.Title}, {call.SourceName}, {call.SourceUrl}, {content}, 1, {now})
                ON CONFLICT ("GuestId", "OpportunityId") DO NOTHING
                """, token);
            return inserted == 0 ? Stale() : Ok(new { version = 1, updatedAt = now });
        }

        var updated = await owned.Where(draft => draft.Version == request.Version)
            .ExecuteUpdateAsync(set => set.SetProperty(draft => draft.Content, content)
                .SetProperty(draft => draft.Version, draft => draft.Version + 1)
                .SetProperty(draft => draft.UpdatedAt, now), token);
        if (updated > 0) return Ok(new { version = request.Version + 1, updatedAt = now });
        return await owned.AnyAsync(token) ? Stale() : Missing();
    }

    private ConflictObjectResult Stale() => Conflict(new { message = "En nyare version finns sparad." });
    private NotFoundObjectResult Missing() => NotFound(new { message = "Utkastet eller utlysningen är inte tillgänglig." });
}
