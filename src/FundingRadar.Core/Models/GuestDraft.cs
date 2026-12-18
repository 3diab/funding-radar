#nullable enable

using System;

namespace FundingRadar.Core.Models;

public sealed class GuestDraft
{
    public long GuestId { get; set; }
    public long OpportunityId { get; set; }
    public string Title { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string Content { get; set; } = "";
    public int Version { get; set; }
    public DateTime UpdatedAt { get; set; }
}
