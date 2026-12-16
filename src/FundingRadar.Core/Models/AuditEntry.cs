#nullable enable

using System;

namespace FundingRadar.Core.Models;

/// <summary>
/// One row in the append-only log of destructive actions taken in FundingRadar
/// (deleted proposals, removed keywords, removed company material). Written by
/// the API, never updated or deleted by it.
/// </summary>
public class AuditEntry
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string Email { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}