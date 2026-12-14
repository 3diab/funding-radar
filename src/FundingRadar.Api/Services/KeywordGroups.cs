#nullable enable

using System;
using System.Collections.Generic;

namespace FundingRadar.Api.Services;

/// <summary>
/// Groups matching keywords into readable tabs (one summary heading per group).
/// The order here is the display order; keywords missing from the map fall into
/// the last group so nothing ever becomes invisible.
/// </summary>
internal static class KeywordGroups
{
    internal static readonly string[] Order =
        ["Spel", "AI/ML", "Kärnteknik", "XR", "Finansiering & program", "Övrigt"];

    internal static string Classify(string keyword) =>
        Map.TryGetValue(keyword.Trim(), out var category) ? category : Order[^1];

    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Gaming"] = "Spel", ["Spelutveckling"] = "Spel", ["game dev"] = "Spel", ["indie game"] = "Spel",
        ["AAA gaming"] = "Spel", ["mobile games"] = "Spel", ["game jam"] = "Spel", ["Global Game Jam"] = "Spel",
        ["hackathon"] = "Spel", ["serious games"] = "Spel", ["simulation games"] = "Spel", ["training games"] = "Spel",
        ["game development"] = "Spel", ["game studio"] = "Spel", ["game publisher"] = "Spel", ["game engine"] = "Spel",
        ["video games"] = "Spel", ["video games and immersive content"] = "Spel", ["VR gaming"] = "Spel",
        ["AR gaming"] = "Spel", ["Swedish Game Awards"] = "Spel", ["Game Council Sweden"] = "Spel",

        ["generative AI"] = "AI/ML", ["artificial intelligence"] = "AI/ML", ["AI"] = "AI/ML",
        ["machine learning"] = "AI/ML", ["deep learning"] = "AI/ML", ["neural networks"] = "AI/ML",
        ["LLM"] = "AI/ML", ["large language model"] = "AI/ML", ["Transformer"] = "AI/ML", ["RAG"] = "AI/ML",
        ["stable diffusion"] = "AI/ML", ["controlnet"] = "AI/ML", ["LoRA"] = "AI/ML", ["embedding"] = "AI/ML",
        ["natural language processing"] = "AI/ML", ["computer vision"] = "AI/ML", ["object detection"] = "AI/ML",
        ["pose estimation"] = "AI/ML", ["scene understanding"] = "AI/ML",

        ["3D"] = "Kärnteknik", ["Gaussian Splatting"] = "Kärnteknik", ["Gaussian splats"] = "Kärnteknik",
        ["Photogrammetry"] = "Kärnteknik", ["Point Cloud"] = "Kärnteknik", ["NeRF"] = "Kärnteknik",
        ["Digital Twin"] = "Kärnteknik", ["Real-time rendering"] = "Kärnteknik", ["Spatial computing"] = "Kärnteknik",
        ["3D scanning"] = "Kärnteknik", ["3D reconstruction"] = "Kärnteknik", ["scene reconstruction"] = "Kärnteknik",
        ["3D asset"] = "Kärnteknik", ["simulation"] = "Kärnteknik", ["BIM"] = "Kärnteknik",
        ["Geospatial 3D"] = "Kärnteknik", ["Industrial Simulation"] = "Kärnteknik", ["LiDAR scanning"] = "Kärnteknik",
        ["depth sensor"] = "Kärnteknik", ["SLAM"] = "Kärnteknik", ["360 video"] = "Kärnteknik",
        ["360 degree video"] = "Kärnteknik", ["volumetric video"] = "Kärnteknik", ["volumetric capture"] = "Kärnteknik",
        ["local spatial databehandling"] = "Kärnteknik", ["virtuell idrifttagning"] = "Kärnteknik",

        ["AR"] = "XR", ["VR"] = "XR", ["MR"] = "XR", ["XR"] = "XR", ["extended reality"] = "XR",
        ["augmented reality"] = "XR", ["virtual reality"] = "XR", ["mixed reality"] = "XR",
        ["WebXR"] = "XR", ["OpenXR"] = "XR", ["immersive tech"] = "XR", ["immersive experiences"] = "XR",
        ["enterprise VR"] = "XR", ["VR training"] = "XR", ["VR education"] = "XR", ["industrial VR"] = "XR",
        ["VR healthcare"] = "XR", ["VR therapy"] = "XR", ["VR real estate"] = "XR", ["VR tourism"] = "XR",
        ["AR maintenance"] = "XR", ["AR construction"] = "XR", ["AR manufacturing"] = "XR", ["AR navigation"] = "XR",
        ["AR-stött underhåll"] = "XR", ["spatial audio"] = "XR", ["hand tracking"] = "XR", ["eye tracking"] = "XR",
        ["face tracking"] = "XR", ["full body tracking"] = "XR", ["haptic feedback"] = "XR", ["haptic"] = "XR",
        ["immersive samverkan"] = "XR", ["spatial anchors"] = "XR", ["remote assistance"] = "XR",

        ["Creative Europe MEDIA"] = "Finansiering & program", ["Horizon Europe"] = "Finansiering & program",
        ["EIC"] = "Finansiering & program", ["EIC Accelerator"] = "Finansiering & program",
        ["Digital Europe"] = "Finansiering & program", ["DigEU"] = "Finansiering & program",
        ["Creative Europe"] = "Finansiering & program", ["Nordic Innovation"] = "Finansiering & program",
        ["NordForsk"] = "Finansiering & program", ["Eurostars"] = "Finansiering & program",
        ["Eureka"] = "Finansiering & program", ["Cross-border innovation"] = "Finansiering & program",
        ["Vinnova"] = "Finansiering & program", ["Almi Innovationslån"] = "Finansiering & program",
        ["Tillväxtverket"] = "Finansiering & program", ["European Social Fund"] = "Finansiering & program",
        ["ESF+"] = "Finansiering & program", ["ERDF"] = "Finansiering & program", ["InvestEU"] = "Finansiering & program",
        ["AI Sweden"] = "Finansiering & program", ["Wallenberg Foundation"] = "Finansiering & program",
        ["KAW"] = "Finansiering & program", ["SSF"] = "Finansiering & program",
        ["Strategic Research Foundation"] = "Finansiering & program", ["Swedish Research Council"] = "Finansiering & program",
        ["RISE"] = "Finansiering & program", ["STING"] = "Finansiering & program",
        ["Swedish Media Fund"] = "Finansiering & program", ["SMF"] = "Finansiering & program",
        ["Konstnärsnämnden"] = "Finansiering & program", ["Creative Business Hub"] = "Finansiering & program",
        ["Regional innovation"] = "Finansiering & program", ["Region Stockholm"] = "Finansiering & program",
        ["Business Region Göteborg"] = "Finansiering & program", ["Unity Foundation Grants"] = "Finansiering & program",
        ["Epic MegaGrants"] = "Finansiering & program", ["game engine grants"] = "Finansiering & program",
        ["Spelindustins fond"] = "Finansiering & program",
    };
}