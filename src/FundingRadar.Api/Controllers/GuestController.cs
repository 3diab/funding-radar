#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/guest")]
[Authorize(AuthenticationSchemes = FundingRadarAuthentication.GuestScheme)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GuestController : ControllerBase
{
    [HttpGet]
    public IActionResult Status() => NoContent();

    [HttpDelete]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(FundingRadarAuthentication.GuestScheme);
        return NoContent();
    }

    [HttpGet("opportunities")]
    public async Task<IActionResult> Opportunities([FromServices] AppDbContext db, CancellationToken token) =>
        Ok(await PublicCalls(db.Opportunities.AsNoTracking(), DateTime.UtcNow).ToListAsync(token));

    [HttpGet("opportunities/{id:long}/requirements")]
    public async Task<IActionResult> Requirements(long id, [FromServices] AppDbContext db,
        [FromServices] VinnovaRequirements requirements, CancellationToken token)
    {
        var call = await PublicCalls(db.Opportunities.AsNoTracking().Where(item => item.Id == id), DateTime.UtcNow)
            .SingleOrDefaultAsync(token);
        return call is null ? NotFound() : Ok(await requirements.LoadAsync(call.SourceUrl, token));
    }

    internal static long AccountId(ClaimsPrincipal user) =>
        long.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

    internal static IQueryable<PublicCall> PublicCalls(IQueryable<Opportunity> opportunities, DateTime utcNow) =>
        PublicFacts(OpportunitiesController.WithOpenDeadline(opportunities, utcNow));

    internal static IQueryable<PublicCall> PublicFacts(IQueryable<Opportunity> opportunities) => opportunities
            .Where(call => call.SourceReference == null || !call.SourceReference.StartsWith("website:"))
            .Where(call =>
                (call.SourceName == VinnovaImporter.SourceName && call.SourceUrl.StartsWith(VinnovaImporter.Feed)) ||
                (call.SourceName == EuropeanFundingImporter.SourceName && call.SourceUrl.StartsWith(EuropeanFundingImporter.TopicPath)))
            .OrderBy(call => call.Deadline == null).ThenBy(call => call.Deadline).ThenBy(call => call.Title)
            .Select(call => new PublicCall(call.Id, call.Title, call.SourceName, call.SourceUrl,
                call.Deadline, call.DeadlineDateOnly, call.Description, call.OpensAt, call.GrantAmount,
                call.GrantMinimum, call.GrantCurrency, call.GrantScope, call.GrantIsEstimate, call.FundingRate,
                call.CoFundingRate, call.FundingNote, call.Eligibility, call.CollaborationFacts));

    internal sealed record PublicCall(long Id, string Title, string SourceName, string SourceUrl,
        DateTime? Deadline, bool DeadlineDateOnly, string Description, DateTime? OpensAt, decimal? GrantAmount,
        decimal? GrantMinimum, string? GrantCurrency, string? GrantScope, bool GrantIsEstimate, decimal? FundingRate,
        decimal? CoFundingRate, string? FundingNote, string? Eligibility, string? CollaborationFacts);
}
