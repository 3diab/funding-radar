using System;
using System.Collections.Generic;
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
    private readonly AppDbContext _db;

    public OpportunitiesController(AppDbContext db) => _db = db;

    private IQueryable<Opportunity> PublishedOpportunities => _db.Opportunities.AsNoTracking()
        .Where(o => o.SourceName != "STIM (mock)" &&
            !(o.SourceName == "STIM" && o.Title == "Teknikprojekt inom spelutveckling" &&
              o.SourceUrl == "" && o.Description.Contains("Partner: Nackademin.")));

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var opportunities = await PublishedOpportunities
            .OrderByDescending(o => o.MatchScore ?? 0)
            .ToListAsync();
        return Ok(opportunities);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(long id)
    {
        var op = await PublishedOpportunities.SingleOrDefaultAsync(o => o.Id == id);
        if (op == null) return NotFound();
        return Ok(op);
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromServices] DiscoveryWorker worker, CancellationToken cancellationToken)
    {
        var run = worker.RequestRefresh();
        if (run == null)
            return StatusCode(429);

        var liveImportSucceeded = await run.WaitAsync(cancellationToken);
        return Ok(new { liveImportSucceeded });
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
