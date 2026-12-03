using System;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Services;

public class MatchingService
{
    private readonly AppDbContext _db;

    public MatchingService(AppDbContext db) => _db = db;

    public async Task UpdateMatchesAsync()
    {
        var profile = await _db.CompanyProfiles.FirstOrDefaultAsync();
        if (profile == null) return;

        var keywords = profile.Keywords.ToLower().Split([';', ','], StringSplitOptions.RemoveEmptyEntries);
        var opportunities = await _db.Opportunities.ToListAsync();

        foreach (var opp in opportunities)
        {
            var searchText = (opp.Title + " " + opp.Description).ToLower();
            int matches = 0;
            
            foreach (var keyword in keywords)
            {
                if (string.IsNullOrWhiteSpace(keyword)) continue;
                
                // Kollar om nyckelordet finns i texten
                if (searchText.Contains(keyword.Trim().ToLower()))
                {
                    matches++;
                }
            }

            // Beräkna matchprocent (0-100%)
            var score = keywords.Length > 0 ? (matches / (double)keywords.Length) * 100 : 0;
            
            // Uppdatera DB
            opp.MatchScore = Math.Min(score, 100);
            opp.ReasonForMatch = matches > 0 ? $"Matchade {matches} nyckelord." : "Låg prioritet.";
        }

        await _db.SaveChangesAsync();
    }
}
