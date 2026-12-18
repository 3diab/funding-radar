using System;

namespace FundingRadar.Core.Models;

public class Opportunity
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public string? SourceReference { get; set; }
    public bool? RequiresSignIn { get; set; }
    public string SourceName { get; set; } = string.Empty; // t.ex. "EU Portal", "Vinnova"
    public DateTime? Deadline { get; set; }
    public DateTime? OpensAt { get; set; }
    public decimal? TotalBudget { get; set; }
    public decimal? GrantAmount { get; set; }
    public decimal? GrantMinimum { get; set; }
    public string? GrantCurrency { get; set; }
    public string? GrantScope { get; set; }
    public bool GrantIsEstimate { get; set; }
    public decimal? FundingRate { get; set; }
    public decimal? CoFundingRate { get; set; }
    public string? FundingNote { get; set; }
    public string? Eligibility { get; set; }
    public string? CollaborationFacts { get; set; }
    public bool DeadlineDateOnly { get; set; }
    
    // AI & Matchning
    public double? MatchScore { get; set; }
    public string? ReasonForMatch { get; set; }
    public string Status { get; set; } = "New"; // New, Pursue, SeekingPartner, Applying, Skip
    
    // Metadata
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public byte[]? VectorEmbedding { get; set; } // För pgvector
}
