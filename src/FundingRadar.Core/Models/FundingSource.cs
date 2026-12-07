#nullable enable

using System;

namespace FundingRadar.Core.Models;

public class FundingSource
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Kind { get; set; } = "reference";
    public bool Active { get; set; } = true;
    public DateTime? LastCheckedAt { get; set; }
    public string? ScanStatus { get; set; }
}
