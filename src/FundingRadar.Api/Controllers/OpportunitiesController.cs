using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Core.Models;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/opportunities")]
public class OpportunitiesController : ControllerBase
{
    private readonly AppDbContext _db;

    public OpportunitiesController(AppDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        try
        {
            var opportunities = await _db.Opportunities
                .OrderByDescending(o => o.MatchScore ?? 0)
                .ToListAsync();
            return Ok(opportunities);
        }
        catch (Exception)
        {
            // Returnera mock-data om databasen inte är tillgänglig
            return Ok(new List<Opportunity>
            {
                new() 
                { 
                    Title = "Teknikprojekt inom spelutveckling", 
                    Description = "Stöd till projekt som utvecklar nya spelkoncept eller tekniker för utbildningsändamål.",
                    SourceName = "STIM (mock)", 
                    Deadline = DateTime.Now.AddMonths(2), 
                    MatchScore = 75 
                }
            });
        }
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(long id)
    {
        try
        {
            var op = await _db.Opportunities.FindAsync(id);
            if (op == null) return NotFound();
            return Ok(op);
        }
        catch (Exception)
        {
            return Ok(new Opportunity 
            { 
                Title = "Teknikprojekt inom spelutveckling", 
                Description = "Stöd till projekt som utvecklar nya spelkoncept.",
                SourceName = "STIM (mock)", 
                Deadline = DateTime.Now.AddMonths(2), 
                MatchScore = 75 
            });
        }
    }
}
