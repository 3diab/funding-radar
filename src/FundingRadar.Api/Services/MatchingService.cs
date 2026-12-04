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
        // Gaming & Game Dev
        "video games", "game development", "game dev", "game studio", "game publisher",
        "game jam", "hackathon", "indie game", "AAA gaming", "mobile games",
        "serious games", "simulation games", "training games",
        "Unity Foundation Grants", "Epic MegaGrants", "game engine grants",
        "Swedish Game Awards", "Game Council Sweden", "Spelindustins fond",
        "Creative Europe MEDIA", "video games and immersive content",
        "VR gaming", "AR gaming",

        // VR/AR/XR
        "XR", "extended reality", "augmented reality", "virtual reality", "mixed reality",
        "spatial computing", "WebXR", "OpenXR", "immersive tech", "immersive experiences",
        "enterprise VR", "VR training", "VR education", "industrial VR",
        "VR healthcare", "VR therapy", "VR real estate", "VR tourism",
        "AR maintenance", "AR construction", "AR manufacturing", "AR navigation",
        "VIVE X", "HTC Vive", "Oculus", "Quest", "HoloLens", "Microsoft MR",
        "Apple Vision Pro", "ARKit", "ARCore", "mixed reality",
        "volumetric video", "volumetric capture", "spatial audio",
        "hand tracking", "eye tracking", "face tracking", "full body tracking",
        "haptic feedback", "haptic",
        "LiDAR scanning", "depth sensor", "scene understanding", "SLAM",
        "360 video", "360 degree video",

        // 3D & Real-Time Rendering
        "3D reconstruction", "photogrammetry", "point cloud", "Gaussian splats",
        "Gaussian Splatting", "NeRF", "Neural Rendering", "3D scanning",
        "real-time rendering", "scene reconstruction", "3D asset",
        "game engine", "Unity", "Unreal Engine",
        "digital twin", "simulation", "training simulation", "industrial simulation",
        "computer vision", "object detection", "pose estimation",

        // AI / ML (only where it directly relates to their products)
        "AI", "artificial intelligence", "generative AI", "machine learning",
        "deep learning", "neural networks", "neural rendering",
        "LLM", "large language model", "Transformer", "RAG",
        "stable diffusion", "controlnet", "LoRA", "embedding",
        "computer vision", "natural language processing",

        // EU / Funding programs (high signal)
        "Horizon Europe", "EIC", "EIC Accelerator", "Digital Europe", "DigEU",
        "Creative Europe", "Nordic Innovation", "NordForsk",
        "Eurostars", "Eureka", "Cross-border innovation",
        "Vinnova", "Almi Innovationslån", "Tillväxtverket",
        "European Social Fund", "ESF+", "ERDF",
        "InvestEU",

        // Swedish institutions & networks
        "AI Sweden", "Wallenberg Foundation", "KAW",
        "SSF", "Strategic Research Foundation", "VR", "Swedish Research Council",
        "RISE", "STING", "Swedish Media Fund", "SMF",
        "Konstnärsnämnden", "Creative Business Hub",
        "Regional innovation", "Region Stockholm", "Business Region Göteborg", "Region Skåne"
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

    public async Task<bool> RemoveKeywordAsync(string keyword, CancellationToken cancellationToken)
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
        if (!current.Contains(keyword, StringComparer.OrdinalIgnoreCase)) return false;

        var removed = profile.RemovedKeywords
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Trim())
            .Where(r => !string.Equals(r, keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();
        removed.Add(keyword);
        profile.RemovedKeywords = string.Join("; ", removed);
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

    private static string[] Keywords(CompanyProfile profile)
    {
        var removed = (profile.RemovedKeywords ?? "")
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Trim().ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return (profile.Keywords ?? "")
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
            .Concat(Defaults)
            .Select(keyword => keyword.Trim())
            .Where(keyword => keyword.Length > 0)
            .Where(keyword => !removed.Contains(keyword.ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsMatch(string text, string keyword) => keyword.Length <= 3
        ? Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(keyword) + @"(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        : text.Contains(keyword, StringComparison.OrdinalIgnoreCase);
}
