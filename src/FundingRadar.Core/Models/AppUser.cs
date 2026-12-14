#nullable enable

using System;

namespace FundingRadar.Core.Models;

/// <summary>
/// A person logged in through the shared PVT/Supabase account system. FundingRadar
/// keeps no password: credentials live in the PVT Supabase Auth project only.
/// </summary>
public class AppUser
{
    public long Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? TotpSecret { get; set; }
    public bool TotpEnabled { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastLoginAt { get; set; }
}