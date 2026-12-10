#nullable enable

using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/proposal-drafts")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ProposalDraftsController(AppDbContext db) : ControllerBase
{
    private const string RichDraftPrefix = "<!--fundingradar-draft-html:v1-->";
    private const int RichDraftLimit = 600_000;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken token) => Ok(await db.ProposalDrafts.AsNoTracking()
        .OrderByDescending(draft => draft.UpdatedAt)
        .Select(draft => new { draft.OpportunityId, draft.Title, draft.SourceName, draft.Version, draft.UpdatedAt })
        .ToListAsync(token));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken token)
    {
        var draft = await db.ProposalDrafts.AsNoTracking().SingleOrDefaultAsync(draft => draft.OpportunityId == id, token);
        return draft is null ? NotFound() : Ok(new
        {
            draft.OpportunityId, draft.Title, draft.SourceName, draft.Description, draft.Content,
            draft.Version, draft.UpdatedAt, notes = draft.WorkingNotes,
            turns = JsonSerializer.Deserialize<JsonElement>(draft.ChatLog)
        });
    }

    [HttpGet("{id:long}/notes")]
    public async Task<IActionResult> DownloadNotes(long id, CancellationToken token)
    {
        var notes = await db.ProposalDrafts.AsNoTracking().Where(draft => draft.OpportunityId == id)
            .Select(draft => draft.WorkingNotes).SingleOrDefaultAsync(token);
        return notes is null ? NotFound()
            : File(Encoding.UTF8.GetBytes(notes), "text/plain; charset=utf-8", $"arbetsanteckningar-{id}.txt");
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Remove(long id, [FromQuery] int version, CancellationToken token)
    {
        if (version < 1) return BadRequest();
        var removed = await db.ProposalDrafts
            .Where(draft => draft.OpportunityId == id && draft.Version == version)
            .ExecuteDeleteAsync(token);
        if (removed > 0) return NoContent();

        return await db.ProposalDrafts.AnyAsync(draft => draft.OpportunityId == id, token)
            ? Conflict(new { message = "En nyare version finns sparad." })
            : NoContent();
    }

    [HttpPut("{id:long}")]
    [Consumes("application/json")]
    [RequestSizeLimit(RichDraftLimit * 6 + 1_024)]
    public async Task<IActionResult> Save(long id, DraftUpdate request, CancellationToken token)
    {
        if (request.Content is not { } content ||
            content.Length > (content.StartsWith(RichDraftPrefix, System.StringComparison.Ordinal) ? RichDraftLimit : 100_000) ||
            request.Version is < 0 or int.MaxValue ||
            (request.Version == 0 && string.IsNullOrWhiteSpace(content)))
            return BadRequest(new { message = "Utkastet är för långt eller har ett ogiltigt format." });

        var now = DateTime.UtcNow;
        if (request.Version == 0)
        {
            // Snapshot the call so deleting its source cannot delete or orphan the draft.
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "ProposalDrafts" ("OpportunityId", "Title", "SourceName", "Description", "Content", "Version", "UpdatedAt", "WorkingNotes", "NotesVersion", "ChatLog")
                SELECT "Id", "Title", "SourceName", "Description", {content}, 1, {now}, {ProposalDraft.InitialNotes}, gen_random_uuid(), '[]'::jsonb
                FROM "Opportunities" WHERE "Id" = {id}
                ON CONFLICT ("OpportunityId") DO NOTHING;
                """, token);
            if (inserted > 0) return Ok(new { version = 1, updatedAt = now, notes = ProposalDraft.InitialNotes });
        }
        else
        {
            var updated = await db.ProposalDrafts.Where(draft => draft.OpportunityId == id && draft.Version == request.Version)
                .ExecuteUpdateAsync(setters => setters.SetProperty(draft => draft.Content, content)
                    .SetProperty(draft => draft.Version, draft => draft.Version + 1)
                    .SetProperty(draft => draft.UpdatedAt, now), token);
            if (updated > 0) return Ok(new { version = request.Version + 1, updatedAt = now });
        }

        return await db.ProposalDrafts.AnyAsync(draft => draft.OpportunityId == id, token)
            ? Conflict(new { message = "En nyare version finns sparad." })
            : NotFound(new { message = "Utlysningen finns inte längre i inkorgen." });
    }

    public sealed record DraftUpdate(string? Content, int Version);
}
