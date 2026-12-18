#nullable enable

using System;

namespace FundingRadar.Core.Models;

// User-supplied material for an existing call. Kept in its own row so discovery
// refreshes and source edits never overwrite it.
public class OpportunitySupplement
{
    public long Id { get; set; }
    public long OpportunityId { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public string? Facts { get; set; }
    public string? SourceUrl { get; set; }
    public string AddedBy { get; set; } = string.Empty;
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
