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
        // Core Tech
        "AI", "artificial intelligence", "generative AI", "machine learning", "deep learning", "neural networks",
        "XR", "extended reality", "augmented reality", "virtual reality", "mixed reality", "spatial computing",
        "video games", "game development", "Gaussian splats", "3D reconstruction", "photogrammetry", "point cloud",
        "real-time rendering", "game engine", "Unity", "Unreal Engine", "Oculus", "Quest", "PICO", "HMD", "headset",
        "digital twin", "simulation", "training simulation", "industrial simulation",
        "hackathon", "game jam", "hackathons", "game jams",

        // Gaming & Game Dev
        "game dev", "game studio", "game publisher", "indie game", "AAA gaming", "mobile games", "hyper-casual",
        "game monetization", "in-app purchases", "microtransactions", "freemium", "game analytics", "player retention",
        "multiplayer", "server architecture", "netcode", "matchmaking", "game servers", "dedicated servers",
        "Unity Foundation Grants", "Epic MegaGrants", "Unreal Engine grants", "game engine licensing",
        "Swedish Game Awards", "Nordic Game Association", "Game Council Sweden", "Spelindustins fond",
        "Creative Europe MEDIA", "video games and immersive content development", "game co-production",
        "game publishing", "game marketing", "game localization", "game distribution", "Steam", "Epic Games Store",
        "itch.io", "game storefront", "mobile gaming", "iOS games", "Android games", "console games",
        "Nintendo", "PlayStation", "Xbox", "Switch", "gaming hardware", "VR gaming", "AR gaming",
        "serious games", "gamification", "educational games", "training games", "simulation games",
        "game audio", "procedural generation", "procedural content", "NPC AI", "behavior trees",
        "game physics", "collision detection", "ragdoll physics", "cloth simulation", "fluid dynamics",

        // VR/AR/XR Specific
        "VR training", "AR maintenance", "AR navigation", "industrial VR", "enterprise VR", "VR for education",
        "VR healthcare", "VR therapy", "VR real estate", "VR tourism", "VR shopping", "VR social",
        "AR overlay", "AR retail", "AR construction", "AR manufacturing", "AR logistics",
        "VIVE X", "HTC Vive", "Oculus Startup Fund", "Meta Reality Labs", "Quest developer program",
        "HoloLens", "Microsoft MR", "Apple Vision Pro", "Apple spatial computing", "iOS ARKit", "Android ARCore",
        "OpenXR", "WebXR", "immersive web", "immersive tech", "immersive experiences", "immersive media",
        "XR Association", "immersive lab", "XR centre of excellence", "XR innovation hub", "XR testbed",
        "mixed reality training", "MR simulation", "holographic guides", "remote assistance AR",
        "spatial audio", "360 video", "360 degree video", "volumetric video", "volumetric capture",
        "eye tracking", "hand tracking", "finger tracking", "facial tracking", "full body tracking",
        "haptic feedback", "haptic gloves", "haptic suit", "force feedback", "tactile rendering",
        "depth sensor", "LiDAR scanning", "structured light", "time of flight", "ToF sensor",
        "scene understanding", "plane detection", "world tracking", "slam", "simultaneous localization and mapping",
        "occlusion", "light estimation", "environmental HDR", "AR anchors", "AR clouds",

        // Web & SaaS / B2B Platform
        "SaaS", "B2B", "B2B SaaS", "enterprise software", "cloud platform", "web platform", "PaaS", "IaaS",
        "API-first", "headless CMS", "content API", "GraphQL", "REST API", "microservices architecture",
        "Next.js", "React", "Vue.js", "Angular", "Svelte", "SolidJS", "Astro", "Nuxt", "Remix",
        "TypeScript", "JavaScript", "Node.js", "deno", "bun", "serverless", "edge computing",
        "Vercel", "Netlify", "Cloudflare Pages", "AWS Amplify", "Firebase", "Supabase",
        "PostgreSQL", "MySQL", "MongoDB", "Redis", "Elasticsearch", "DynamoDB", "CockroachDB",
        "Stripe", "Stripe Atlas", "payment gateway", "subscription billing", "revenue management",
        "RapidAPI", "API marketplace", "API monetization", "developer portal", "API documentation",
        "Cloudflare", "Vercel for Startups", "Netlify Startup", "AWS Activate", "Google for Startups",
        "Aiven", "DigitalOcean Startup", "Railway", "Render", "Fly.io", "Heroku",
        "CI/CD", "GitHub Actions", "GitLab CI", "Jenkins", "Docker", "Kubernetes", "Terraform",
        "observability", "monitoring", "APM", "logging", "distributed tracing", "Grafana", "Datadog", "Sentry",
        "web performance", "core web vitals", "page speed", "Lighthouse", "Web Vitals",
        "WebAssembly", "WASM", "Rust", "WebGPU", "WebGL", "WebRTC", "WebSockets",
        "SEO", "content marketing", "growth hacking", "product-led growth", "PLG", "customer success",

        // EU & National Programs
        "Horizon Europe", "EU funding", "European Research Council", "ERC", "Frontier Research",
        "Marie Skłodowska-Curie", "MSCA", "Postdoctoral", "Doctoral Network", "Research Fellow",
        "Digital Europe", "DigEU", "European Innovation Council", "EIC", "EIC Accelerator", "SME Instrument",
        "Creative Europe", "Creative Europe MEDIA", "Crea", "Video games and immersive content",
        "Nordic Innovation", "NordForsk", "Nordic Council of Ministers", "Baltic Sea Region",
        "Eurostars", "Eureka", "EUREKA", "International R&D", "Cross-border innovation",
        "InvestEU", "loan guarantee", "venture debt", "growth capital", "scaling",
        "Swedish Research Council", "VR", "European Social Fund", "ESF+", "ERDF",
        "Tillväxtverket", "Export", "Internationalization", "Global growth",
        "Region Stockholm", "Business Region Göteborg", "Region Skåne", "Regional innovation",
        "Almi", "Almi Innovationslån", "venture debt", "loan guarantee",

        // Strategic & Private Sources
        "Knut och Alice Wallenbergs stiftelse", "Wallenberg Foundation", "Wallenberg Scholars", "KAW",
        "Stiftelsen för strategisk forskning", "SSF", "Strategic Research Foundation",
        "AI Sweden", "AI sweden", "Swedish AI", "AI ecosystem", "AI research network",
        "NVIDIA Inception", "NVIDIA", "GeForce RTX", "Tensor Core", "RTX DIY", "GTC",
        "Epic MegaGrants", "Unreal Engine", "Epic Games", "Unreal",
        "Unity Grants", "Unity Foundation", "Unity Developer Support", "Unity",
        "Microsoft for Startups", "Azure", "Microsoft", "Azure AI", "Cognitive Services",
        "AWS Activate", "Amazon Web Services", "AWS", "Cloud", "Enterprise software",
        "Google for Startups", "Google Cloud", "Vertex AI", "Google",
        "Swedish Media Fund", "SMF", "Swedish Arts Council", "Konstnärsnämnden",
        "Swedish Game Institute", "STING", "Creative Business Hub", "Tech Incubator",
        "Innovation voucher", "R&D partnership", "Industry-Academia",
        "Open source", "FOSS", "Linux Foundation", "Eclipse", "Apache", "GitHub Sponsors",
        "Cybersecurity", "Cyber security", "Resilience", "Network security", "Endpoint protection",
        "Data privacy", "GDPR", "Compliance", "Regulatory", "Ethics", "Responsible AI",
        "Sustainability", "Climate tech", "ESG", "Green tech", "Circular economy", "Energy efficiency",
        "Healthcare", "MedTech", "HealthTech", "EdTech", "Cloud computing", "Edge computing",
        "Serverless", "Microservices", "API",
        "Robotics", "Autonomous", "UAV", "Drone", "Automation", "Motion control", "SLAM", "Computer vision",
        "LLM", "Large Language Model", "Transformer", "RAG", "Vector database", "Embedding", "Prompt engineering",
        "Three.js", "Babylon.js", "React Three Fiber", "A-Frame", "Svelte", "PyTorch", "TensorFlow",
        "JAX", "Hugging Face", "LangChain", "Stable Diffusion", "ControlNet", "LoRA",
        "NeRF", "Gaussian Splatting", "Neural Rendering", "Scene Reconstruction", "3D scanning", "LiDAR",
        "Haptic", "BIM", "Construction tech", "PropTech", "Geospatial", "GIS", "Mapping", "Urban planning", "Smart city",
        "Maritime", "Offshore", "Shipbuilding", "Marine tech", "Ocean tech", "Aquaculture", "Fisheries"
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
