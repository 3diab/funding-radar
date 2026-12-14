namespace FundingRadar.Core.Models;

public class CompanyProfile
{
    public int Id { get; set; }
    public string CompanyName { get; set; } = "3D Interactive Stockholm AB";
    
    // Komma ihåg att dela upp med semikolon: "AI; Robotik; Energi"
    public string Keywords { get; set; } = "Gaussian Splatting; Gaming; Spelutveckling; 3D; Immersive; Unity; Unreal Engine; AR; VR; MR; Digital Twin; Photogrammetry; Point Cloud; Real-time rendering; Spatial computing; Nackademin; Tecosa; Global Game Jam; Industrial Simulation; Training Simulation; Geospatial 3D; BIM";

    public string RemovedKeywords { get; set; } = "";
    public string KeywordCategories { get; set; } = "{}";
    
    public string Description { get; set; } = "Vi utvecklar 3D-lösningar, spel och immersive tech för industri och utbildning.";
}
