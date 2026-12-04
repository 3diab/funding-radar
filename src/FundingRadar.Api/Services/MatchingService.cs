using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Services;

public class MatchingService
{
    private readonly AppDbContext _db;

    public MatchingService(AppDbContext db) => _db = db;

    public async Task UpdateMatchesAsync(CancellationToken cancellationToken)
    {
        var profile = await _db.CompanyProfiles.FirstOrDefaultAsync(cancellationToken);
        if (profile == null) return;

        var keywords = profile.Keywords.Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
            .Concat(["AI", "artificial intelligence", "generative AI", "XR", "extended reality", "augmented reality",
                "virtual reality", "video games", "Gaussian splats", "3D reconstruction", "hackathon", "game jam"])
            .Select(keyword => keyword.Trim()).Where(keyword => keyword.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var opportunities = await _db.Opportunities.ToListAsync(cancellationToken);

        foreach (var opp in opportunities)
        {
            var searchText = opp.Title + " " + opp.Description;
            int matches = 0;
            
            foreach (var keyword in keywords)
            {
                // Kollar om nyckelordet finns i texten
                if (keyword.Length <= 3
                    ? Regex.IsMatch(searchText, @"(?<![\p{L}\p{N}])" + Regex.Escape(keyword) + @"(?![\p{L}\p{N}])",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                    : searchText.Contains(keyword, StringComparison.OrdinalIgnoreCase))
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

        await _db.SaveChangesAsync(cancellationToken);
    }
}
