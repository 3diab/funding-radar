#nullable enable

using System;

namespace FundingRadar.Core.Models;

public sealed class GuestAccount
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public long InvitedBy { get; set; }
    public string PasswordHash { get; set; } = "";
    public string ProtectedTotp { get; set; } = "";
    public long LastTotpStep { get; set; }
    public int SessionVersion { get; set; } = 1;
    public DateTime CreatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public enum GuestChallengeKind { Invitation, Enrollment, SignIn, Recovery }

public sealed class GuestChallenge
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public long InvitedBy { get; set; }
    public long? GuestId { get; set; }
    public int? SessionVersion { get; set; }
    public GuestChallengeKind Kind { get; set; }
    public string TokenHash { get; set; } = "";
    public string? ProtectedTotp { get; set; }
    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}
