using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.Services;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/johnbot")]
[Authorize(AuthenticationSchemes = JohnBotAuthenticationHandler.SchemeName)]
[EnableRateLimiting(JohnBotAuthenticationHandler.SchemeName)]
public class JohnBotController(AppDbContext db, ILogger<JohnBotController> logger) : ControllerBase
{
    [HttpGet("opportunities")]
    public async Task<IActionResult> Opportunities(CancellationToken token) => Ok(await OpportunitiesController
        .WithOpenDeadline(OpportunitiesController.Published(db), DateTime.UtcNow)
        .OrderByDescending(call => call.MatchScore ?? 0)
        .Select(call => new
        {
            call.Id, call.Title, call.Description, call.SourceName, call.SourceUrl, call.SourceReference,
            call.RequiresSignIn, call.OpensAt, call.Deadline, call.DeadlineDateOnly, call.Eligibility,
            call.TotalBudget, call.GrantAmount, call.GrantMinimum, call.GrantCurrency, call.GrantScope,
            call.GrantIsEstimate, call.FundingRate, call.CoFundingRate, call.FundingNote,
            call.Status, call.MatchScore, call.ReasonForMatch, call.CreatedAt
        })
        .ToListAsync(token));

    [HttpGet("company-library")]
    public async Task<IActionResult> LibraryEntries(CancellationToken token) => Ok(await db.CompanyLibraryEntries
        .AsNoTracking().OrderByDescending(entry => entry.UpdatedAt)
        .Select(entry => new { entry.Id, entry.Kind, entry.Title, entry.Approved, entry.UpdatedAt })
        .ToListAsync(token));

    [HttpGet("company-library/{entryId:long}")]
    public async Task<IActionResult> LibraryEntry(long entryId, CancellationToken token)
    {
        var entry = await db.CompanyLibraryEntries.AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == entryId, token);
        return entry is null ? NotFound() : Ok(entry);
    }

    [HttpGet("company-library/{entryId:long}/files")]
    public async Task<IActionResult> LibraryFiles(long entryId, CancellationToken token) => Ok(await db.CompanyLibraryFiles
        .AsNoTracking().Where(file => file.EntryId == entryId).OrderBy(file => file.Id)
        .Select(file => new { file.Id, file.Name, file.Size }).ToListAsync(token));

    [HttpGet("company-library/{entryId:long}/files/{fileId:long}/text")]
    public async Task<IActionResult> LibraryFileText(long entryId, long fileId, CancellationToken token)
    {
        var file = await db.CompanyLibraryFiles.AsNoTracking().Where(file => file.EntryId == entryId && file.Id == fileId)
            .Select(file => new { file.Id, file.Name, file.Size, file.Data }).SingleOrDefaultAsync(token);
        if (file is null) return NotFound();

        try
        {
            var text = await LibraryAttachmentText.ReadAsync(file.Name, file.Data, token);
            return Ok(new { file.Id, file.Name, file.Size, text });
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            logger.LogWarning("Could not extract text from company library attachment {FileId}.", fileId);
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Unable to extract attachment text.");
        }
    }

    [HttpGet("proposal-drafts")]
    public async Task<IActionResult> Drafts(CancellationToken token) => Ok(await db.ProposalDrafts.AsNoTracking()
        .OrderByDescending(draft => draft.UpdatedAt)
        .Select(draft => new { draft.OpportunityId, draft.Title, draft.SourceName, draft.Version, draft.UpdatedAt })
        .ToListAsync(token));

    [HttpGet("proposal-drafts/{opportunityId:long}")]
    public async Task<IActionResult> Draft(long opportunityId, CancellationToken token)
    {
        var draft = await db.ProposalDrafts.AsNoTracking().Where(draft => draft.OpportunityId == opportunityId)
            .Select(draft => new
            {
                draft.OpportunityId, draft.Title, draft.SourceName, draft.Description,
                draft.Content, draft.Version, draft.UpdatedAt
            })
            .SingleOrDefaultAsync(token);
        return draft is null ? NotFound() : Ok(draft);
    }
}
