#nullable enable

using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Services;

public class MatchingService(AppDbContext db)
{
    private static readonly string[] Defaults =
    [
        "AI", "artificial intelligence", "generative AI", "XR", "extended reality", "augmented reality",
        "virtual reality", "video games", "Gaussian splats", "3D reconstruction", "hackathon", "game jam"
    ];

    public async Task<string[]> GetKeywordsAsync(CancellationToken cancellationToken) =>
        Keywords(await ProfileAsync(cancellationToken) ?? new CompanyProfile());

    public async Task<bool> AddKeywordAsync(string keyword, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockMatchingAsync(cancellationToken);
        var profile = await ProfileAsync(cancellationToken);
        if (profile == null)
        {
            profile = new CompanyProfile();
            db.CompanyProfiles.Add(profile);
        }

        var current = Keywords(profile);
        if (current.Contains(keyword, StringComparer.OrdinalIgnoreCase)) return false;

        profile.Keywords = string.Join("; ", current.Append(keyword));
        await UpdateAsync(Keywords(profile), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task UpdateMatchesAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockMatchingAsync(cancellationToken);
        await UpdateAsync(await GetKeywordsAsync(cancellationToken), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private Task<CompanyProfile?> ProfileAsync(CancellationToken cancellationToken) =>
        db.CompanyProfiles.OrderBy(profile => profile.Id).FirstOrDefaultAsync(cancellationToken);

    private Task LockMatchingAsync(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157453)", cancellationToken);

    private async Task UpdateAsync(string[] keywords, CancellationToken cancellationToken)
    {
        var opportunities = await db.Opportunities.ToListAsync(cancellationToken);
        foreach (var opportunity in opportunities)
        {
            var text = opportunity.Title + " " + opportunity.Description;
            var matches = keywords.Where(keyword => IsMatch(text, keyword)).ToArray();
            opportunity.MatchScore = keywords.Length == 0 ? 0 : matches.Length * 100d / keywords.Length;
            opportunity.ReasonForMatch = matches.Length > 0
                ? $"Matchade: {string.Join(", ", matches)}."
                : "Inga matchande nyckelord.";
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static string[] Keywords(CompanyProfile profile) =>
        profile.Keywords.Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
            .Concat(Defaults).Select(keyword => keyword.Trim()).Where(keyword => keyword.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static bool IsMatch(string text, string keyword) => keyword.Length <= 3
        ? Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(keyword) + @"(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        : text.Contains(keyword, StringComparison.OrdinalIgnoreCase);
}
