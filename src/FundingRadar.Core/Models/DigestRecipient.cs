using System;

namespace FundingRadar.Core.Models;

public class DigestRecipient
{
    public long Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
