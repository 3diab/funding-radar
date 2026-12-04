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
        var opportunities = await _db.Opportunities
            .OrderByDescending(o => o.MatchScore ?? 0)
            .ToListAsync();
        return Ok(opportunities);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(long id)
    {
        var op = await _db.Opportunities.FindAsync(id);
        if (op == null) return NotFound();
        return Ok(op);
    }
}
