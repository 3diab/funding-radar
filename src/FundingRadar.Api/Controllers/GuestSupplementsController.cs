#nullable enable

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/guest/opportunities/{id:long}/supplements")]
[Authorize(AuthenticationSchemes = FundingRadarAuthentication.GuestScheme)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GuestSupplementsController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    private IQueryable<GuestSupplement> Owned(long id) =>
        GuestDraftsController.OwnedSupplements(db.GuestSupplements, GuestController.AccountId(User), id);

    [HttpGet]
    public async Task<IActionResult> List(long id, CancellationToken token)
    {
        var rows = await Owned(id).AsNoTracking().OrderBy(item => item.AddedAt).ThenBy(item => item.Id).ToListAsync(token);
        return Ok(rows.Select(item => new { item.Id, item.Text, item.FileName, item.SourceUrl, item.AddedAt,
            AddedBy = "Du", Facts = SupplementFacts.Read(item.Facts, item.Text) }));
    }

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(50L * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 50L * 1024 * 1024)]
    public async Task<IActionResult> Add(long id, [FromForm] OpportunitiesController.SupplementUpdate request,
        IFormFile? file, CancellationToken token)
    {
        var guestId = GuestController.AccountId(User);
        if (!await GuestDraftsController.CanUseCallAsync(db, guestId, id, clock.GetUtcNow().UtcDateTime, token))
            return NotFound();
        var (item, error) = await OpportunitiesController.ReadSupplementAsync(request, file, token);
        if (error is not null) return error;
        var saved = new GuestSupplement { GuestId = guestId, OpportunityId = id, Text = item!.Text,
            FileName = item.FileName, Facts = item.Facts, SourceUrl = item.SourceUrl };
        db.GuestSupplements.Add(saved);
        await db.SaveChangesAsync(token);
        return CreatedAtAction(nameof(List), new { id }, new { saved.Id });
    }

    [HttpDelete("{supplementId:long}")]
    public async Task<IActionResult> Remove(long id, long supplementId, CancellationToken token) =>
        await Owned(id).Where(item => item.Id == supplementId).ExecuteDeleteAsync(token) > 0 ? NoContent() : NotFound();
}
