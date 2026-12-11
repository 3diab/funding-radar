using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Core.Models;
using FundingRadar.Api.HostedServices;
using FundingRadar.Api.Services;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/opportunities")]
public class OpportunitiesController : ControllerBase
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
    private readonly AppDbContext _db;

    public OpportunitiesController(AppDbContext db) => _db = db;

    private IQueryable<Opportunity> PublishedOpportunities => Published(_db);

    internal static IQueryable<Opportunity> Published(AppDbContext db) => db.Opportunities.AsNoTracking()
        .Where(o => o.SourceName != "STIM (mock)" &&
            !(o.SourceName == "STIM" && o.Title == "Teknikprojekt inom spelutveckling" &&
              o.SourceUrl == "" && o.Description.Contains("Partner: Nackademin.")));

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var opportunities = await WithOpenDeadline(PublishedOpportunities, DateTime.UtcNow)
            .OrderByDescending(o => o.MatchScore ?? 0)
            .ToListAsync();
        return Ok(opportunities);
    }

    internal static IQueryable<Opportunity> WithOpenDeadline(IQueryable<Opportunity> opportunities, DateTime utcNow)
    {
        // Date-only deadlines are stored as UTC midnight for their calendar date.
        var today = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(utcNow, Stockholm).Date, DateTimeKind.Utc);
        return opportunities.Where(o => o.Deadline == null ||
            (o.DeadlineDateOnly ? o.Deadline >= today : o.Deadline > utcNow));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(long id)
    {
        var op = await PublishedOpportunities.SingleOrDefaultAsync(o => o.Id == id);
        if (op == null) return NotFound();
        return Ok(op);
    }

    [HttpPatch("{id:long}/status")]
    [Consumes("application/json")]
    public async Task<IActionResult> SetStatus(long id, StatusUpdate request, CancellationToken cancellationToken)
    {
        var status = request.Status;
        if (status is not ("New" or "Pursue" or "SeekingPartner" or "Applying" or "Skip"))
            return BadRequest(new { message = "Välj en giltig status." });

        var updated = await PublishedOpportunities.Where(opportunity => opportunity.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(opportunity => opportunity.Status, status),
                cancellationToken);
        return updated == 0 ? NotFound() : NoContent();
    }

    public sealed record StatusUpdate(string Status);

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromServices] DiscoveryWorker worker, CancellationToken cancellationToken)
    {
        var run = worker.RequestRefresh();
        if (run == null)
            return StatusCode(429);

        return Ok(await run.WaitAsync(cancellationToken));
    }

    [HttpGet("{id:long}/requirements")]
    public async Task<IActionResult> Requirements(long id, [FromServices] VinnovaRequirements requirements,
        CancellationToken cancellationToken)
    {
        var op = await PublishedOpportunities.SingleOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (op == null) return NotFound();
        return Ok(await requirements.LoadAsync(op.SourceUrl, cancellationToken));
    }
}
