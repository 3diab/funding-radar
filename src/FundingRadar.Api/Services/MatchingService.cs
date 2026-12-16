#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
        "Vinnova", "Tillväxtverket",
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

    /// <summary>
    /// Keywords grouped into readable tabs. Stored assignments win; everything
    /// else falls back to the built-in classification and finally to "Övrigt"
    /// so nothing ever becomes invisible.
    /// </summary>
    public async Task<List<KeywordGroup>> GetGroupedAsync(CancellationToken cancellationToken)
    {
        var profile = await ProfileAsync(cancellationToken) ?? new CompanyProfile();
        var categories = ReadCategories(profile.KeywordCategories);
        return KeywordGroups.Order
            .Select(category => new KeywordGroup(category, Split(profile.Keywords)
                .Where(term => CategoryOf(term, categories) == category)
                .ToArray()))
            .Where(group => group.Keywords.Length > 0)
            .ToList();
    }

    public async Task<bool> AddKeywordAsync(string keyword, string? category, CancellationToken cancellationToken)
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

        profile.Keywords = string.Join("; ", Split(profile.Keywords)
            .Where(term => !string.Equals(term, keyword, StringComparison.OrdinalIgnoreCase)).Append(keyword));
        profile.RemovedKeywords = string.Join("; ", Split(profile.RemovedKeywords)
            .Where(term => !string.Equals(term, keyword, StringComparison.OrdinalIgnoreCase)));
        var categories = ReadCategories(profile.KeywordCategories);
        categories[keyword] = KeywordGroups.Order.Any(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase))
            ? category! : KeywordGroups.Classify(keyword);
        profile.KeywordCategories = JsonSerializer.Serialize(categories);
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

        profile.Keywords = string.Join("; ", Split(profile.Keywords)
            .Where(term => !string.Equals(term, keyword, StringComparison.OrdinalIgnoreCase)));
        profile.RemovedKeywords = string.Join("; ", Split(profile.RemovedKeywords).Append(keyword)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        var categories = ReadCategories(profile.KeywordCategories);
        categories.Remove(keyword);
        profile.KeywordCategories = JsonSerializer.Serialize(categories);
        await UpdateAsync(Keywords(profile), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> SetCategoryAsync(string keyword, string category, CancellationToken cancellationToken)
    {
        if (!KeywordGroups.Order.Any(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase))) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockMatchingAsync(cancellationToken);
        var profile = await ProfileAsync(cancellationToken);
        if (profile == null) return false;
        var current = Keywords(profile);
        if (!current.Contains(keyword, StringComparer.OrdinalIgnoreCase)) return false;

        var categories = ReadCategories(profile.KeywordCategories);
        var existing = categories.Keys.FirstOrDefault(key => string.Equals(key, keyword, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) categories.Remove(existing);
        categories[keyword] = category;
        profile.KeywordCategories = JsonSerializer.Serialize(categories);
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

    private static Dictionary<string, string> ReadCategories(string? json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json ?? "{}") is { } map
                ? new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private static string CategoryOf(string keyword, Dictionary<string, string> categories)
    {
        if (categories.TryGetValue(keyword, out var stored) &&
            KeywordGroups.Order.Any(c => string.Equals(c, stored, StringComparison.OrdinalIgnoreCase))) return stored;
        return KeywordGroups.Classify(keyword);
    }

    public sealed record KeywordGroup(string Category, string[] Keywords);

    private Task<CompanyProfile?> ProfileAsync(CancellationToken cancellationToken) =>
        db.CompanyProfiles.OrderBy(profile => profile.Id).FirstOrDefaultAsync(cancellationToken);

    private Task LockMatchingAsync(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157453)", cancellationToken);

    internal async Task<string[]> GetCustomSearchTermsAsync(CancellationToken cancellationToken)
    {
        var profile = await ProfileAsync(cancellationToken);
        var defaults = Defaults.Concat(OpportunityMatching.AddedKeywords).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = Split(profile?.RemovedKeywords).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Split(profile?.Keywords).Reverse()
            .Where(term => term.Length >= 4 && !defaults.Contains(term) && !removed.Contains(term) &&
                !OpportunityMatching.IsMetadata(term))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
    }

    private async Task UpdateAsync(string[] keywords, CancellationToken cancellationToken)
    {
        var matcher = new OpportunityMatching(keywords);
        var opportunities = await db.Opportunities.ToListAsync(cancellationToken);
        foreach (var opportunity in opportunities)
        {
            var (score, reason) = matcher.Score(opportunity.Title, opportunity.Description);
            if (score == 0 && opportunity.SourceName == EurostarsImporter.SourceName)
            {
                score = 10;
                reason = "Bevakat finansieringsprogram för internationella FoU-projekt med små och medelstora företag.";
            }
            opportunity.MatchScore = score;
            opportunity.ReasonForMatch = reason;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static string[] Keywords(CompanyProfile profile)
    {
        var removed = Split(profile.RemovedKeywords).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return Split(profile.Keywords)
            .Concat(Defaults)
            .Concat(OpportunityMatching.AddedKeywords)
            .Where(keyword => !removed.Contains(keyword))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] Split(string? value) =>
        (value ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
