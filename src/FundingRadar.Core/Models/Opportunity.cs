using System;

namespace FundingRadar.Core.Models;

public class Opportunity
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty; // t.ex. "EU Portal", "Vinnova"
    public DateTime? Deadline { get; set; }
    public decimal? TotalBudget { get; set; }
    
    // AI & Matchning
    public double? MatchScore { get; set; }
    public string? ReasonForMatch { get; set; }
    public string Status { get; set; } = "New"; // New, Pursue, Skip
    
    // Metadata
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public byte[]? VectorEmbedding { get; set; } // För pgvector
}
