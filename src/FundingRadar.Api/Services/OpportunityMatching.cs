#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FundingRadar.Api.Services;

internal sealed class OpportunityMatching
{
    private static readonly Regex Separators = new(@"[^\p{L}\p{M}\p{N}]+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[][] StrongGroups =
    [
        ["video games", "videogame", "videogames", "game development", "spelutveckling", "dataspel",
            "video games and immersive content", "game prototype", "spelprototyp", "games for learning", "serious games"],
        ["XR", "extended reality", "augmented reality", "virtual reality", "mixed reality", "WebXR", "OpenXR",
            "spatial computing", "virtual worlds", "virtuella världar", "immersive experiences", "immersive tech",
            "immersive content", "immersivt innehåll", "immersive training", "virtuell verklighet", "förstärkt verklighet"],
        ["Gaussian Splatting", "Gaussian splats", "3D Gaussian splatting", "3DGS", "novel view synthesis",
            "neural radiance fields", "NeRF", "neural rendering"],
        ["3D reconstruction", "3D-rekonstruktion", "3D scanning", "reality capture", "point cloud", "point clouds",
            "punktmoln", "photogrammetry", "fotogrammetri", "scene reconstruction", "real-time rendering",
            "realtidsrendering", "volumetric capture", "volumetric video"],
        ["digital twin", "digital twins", "digital tvilling", "digitala tvillingar"],
        ["industrial simulation", "training simulation", "simuleringsbaserad utbildning"],
        ["3D generation", "AI-assisted game development", "multimodal AI", "synthetic data for simulation"],
        ["game engine", "Unreal Engine", "Unity Engine"],
        ["game jam", "game jams", "Global Game Jam", "hackathon", "hackathons"],
        ["brokerage event", "partner search", "consortium building", "partnersök", "samverkanspart"]
    ];

    private static readonly string[][] WeakGroups =
    [
        ["AI", "artificial intelligence", "artificiell intelligens", "generative AI", "machine learning", "deep learning",
            "neural networks", "LLM", "large language model", "RAG", "embedding", "Transformer", "LoRA"],
        ["AR", "VR", "MR", "immersive"],
        ["3D", "BIM", "simulation", "simulering"],
        ["gaming"], ["computer vision", "object detection", "pose estimation"]
    ];

    private static readonly HashSet<string> Metadata = new(StringComparer.OrdinalIgnoreCase)
    {
        "STING", "RISE", "Unity", "Nackademin", "Tecosa", "Horizon Europe", "EIC", "EIC Accelerator",
        "Digital Europe", "DigEU", "Creative Europe", "Creative Europe MEDIA", "Nordic Innovation", "NordForsk",
        "Eurostars", "Eureka", "Vinnova", "Almi Innovationslån", "Tillväxtverket", "European Social Fund", "ESF+",
        "ERDF", "InvestEU", "AI Sweden", "Wallenberg Foundation", "KAW", "SSF", "Strategic Research Foundation",
        "Swedish Research Council", "Swedish Media Fund", "SMF", "Konstnärsnämnden", "Creative Business Hub",
        "Regional innovation", "Region Stockholm", "Business Region Göteborg", "Region Skåne", "Cross-border innovation",
        "Unity Foundation Grants", "Epic MegaGrants", "Swedish Game Awards", "Game Council Sweden", "Spelindustins fond"
    };

    public static IEnumerable<string> AddedKeywords => StrongGroups.SelectMany(group => group)
        .Concat(WeakGroups.SelectMany(group => group));

    public static bool IsMetadata(string keyword) => Metadata.Contains(keyword);

    private readonly (string Keyword, string Phrase, int Group, int Weight)[] _terms;

    public OpportunityMatching(IEnumerable<string> keywords)
    {
        var groups = StrongGroups.Concat(WeakGroups)
            .SelectMany((group, index) => group.Select(term => (Term: Normalize(term), Index: index)))
            .ToLookup(item => item.Term, item => item.Index, StringComparer.Ordinal);
        _terms = keywords.Where(keyword => !IsMetadata(keyword)).Select((keyword, index) =>
        {
            var phrase = Normalize(keyword);
            var group = groups[phrase].DefaultIfEmpty(StrongGroups.Length + WeakGroups.Length + index).First();
            var weight = group < StrongGroups.Length ? 15 : group < StrongGroups.Length + WeakGroups.Length ? 3 : 8;
            return (Keyword: keyword, Phrase: phrase, Group: group, Weight: weight);
        }).Where(term => term.Phrase.Length > 2).ToArray();
    }

    public (double Score, string Reason) Score(string title, string? description)
    {
        var normalizedTitle = Normalize(title);
        var normalizedDescription = Normalize(description ?? "");
        var matches = _terms.Select(term =>
            (term.Keyword, term.Group, Points: normalizedTitle.Contains(term.Phrase, StringComparison.Ordinal)
                ? term.Weight * 3 : normalizedDescription.Contains(term.Phrase, StringComparison.Ordinal) ? term.Weight : 0))
            .Where(term => term.Points > 0)
            .GroupBy(term => term.Group)
            .Select(group => group.OrderByDescending(term => term.Points).ThenByDescending(term => term.Keyword.Length).First())
            .OrderByDescending(term => term.Points)
            .ToArray();

        return (Math.Min(100, matches.Sum(match => match.Points)), matches.Length == 0
            ? "Inga matchande nyckelord."
            : $"Matchade: {string.Join(", ", matches.Select(match => match.Keyword))}.");
    }

    private static string Normalize(string value) =>
        " " + Separators.Replace(value.Normalize(NormalizationForm.FormC).ToUpperInvariant(), " ").Trim() + " ";
}
