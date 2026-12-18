#nullable enable

using System;
using System.Linq;
using System.Text;
using System.Text.Json;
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
    private long GuestId => GuestController.AccountId(User);

    private IQueryable<GuestDraft> Owned => OwnedDrafts(db.GuestDrafts.AsNoTracking(), GuestId);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken token) => Ok(await Owned
        .OrderByDescending(draft => draft.UpdatedAt)
        .Select(draft => new { draft.OpportunityId, draft.Title, draft.SourceName, draft.SourceUrl, draft.Version, draft.UpdatedAt })
        .ToListAsync(token));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken token)
    {
        var draft = await Owned.Where(draft => draft.OpportunityId == id)
            .Select(draft => new { draft.OpportunityId, draft.Title, draft.SourceName, draft.SourceUrl,
                draft.Content, draft.Version, draft.UpdatedAt, draft.WorkingNotes, draft.ChatLog })
            .SingleOrDefaultAsync(token);
        return draft is null ? NotFound() : Ok(new { draft.OpportunityId, draft.Title, draft.SourceName,
            draft.SourceUrl, draft.Content, draft.Version, draft.UpdatedAt, notes = draft.WorkingNotes,
            turns = JsonSerializer.Deserialize<JsonElement>(draft.ChatLog) });
    }

    [HttpGet("{id:long}/notes")]
    public async Task<IActionResult> Notes(long id, CancellationToken token)
    {
        var notes = await Owned.Where(draft => draft.OpportunityId == id)
            .Select(draft => draft.WorkingNotes).SingleOrDefaultAsync(token);
        return notes is null ? NotFound() : File(Encoding.UTF8.GetBytes(notes), "text/plain; charset=utf-8",
            $"arbetsanteckningar-{id}.txt");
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
            var inserted = await CreateAsync(db, GuestId, call, content, ProposalDraft.InitialNotes, "[]", now, token);
            return inserted == 0 ? Stale() : Ok(new { version = 1, updatedAt = now });
        }

        var updated = await owned.Where(draft => draft.Version == request.Version)
            .ExecuteUpdateAsync(set => set.SetProperty(draft => draft.Content, content)
                .SetProperty(draft => draft.Version, draft => draft.Version + 1)
                .SetProperty(draft => draft.UpdatedAt, now), token);
        if (updated > 0) return Ok(new { version = request.Version + 1, updatedAt = now });
        return await owned.AnyAsync(token) ? Stale() : Missing();
    }

    internal static IQueryable<GuestSupplement> OwnedSupplements(IQueryable<GuestSupplement> items, long guestId, long id) =>
        items.Where(item => item.GuestId == guestId && item.OpportunityId == id);

    internal static IQueryable<GuestDraft> OwnedDrafts(IQueryable<GuestDraft> drafts, long guestId) =>
        drafts.Where(item => item.GuestId == guestId);

    internal static async Task<bool> CanUseCallAsync(AppDbContext db, long guestId, long id, DateTime now, CancellationToken token) =>
        await GuestController.PublicCalls(db.Opportunities.Where(call => call.Id == id), now).AnyAsync(token) ||
        await OwnedDrafts(db.GuestDrafts, guestId).AnyAsync(draft => draft.OpportunityId == id, token);

    internal static Task<int> CreateAsync(AppDbContext db, long guestId, GuestController.PublicCall call,
        string content, string notes, string chat, DateTime now, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO guest."GuestDrafts" ("GuestId", "OpportunityId", "Title", "SourceName", "SourceUrl",
                "Content", "Version", "UpdatedAt", "WorkingNotes", "ChatLog")
            VALUES ({guestId}, {call.Id}, {call.Title}, {call.SourceName}, {call.SourceUrl}, {content}, 1, {now}, {notes}, {chat}::jsonb)
            ON CONFLICT ("GuestId", "OpportunityId") DO NOTHING
            """, token);

    private ConflictObjectResult Stale() => Conflict(new { message = "En nyare version finns sparad." });
    private NotFoundObjectResult Missing() => NotFound(new { message = "Utkastet eller utlysningen är inte tillgänglig." });
}
