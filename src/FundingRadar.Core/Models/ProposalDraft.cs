using System;

namespace FundingRadar.Core.Models;

public class ProposalDraft
{
    public const string InitialNotes = "# Arbetsanteckningar\n\n## Att göra\n–\n\n## Nästa steg\n–\n\n## Historik\n";

    public long OpportunityId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string CallDetails { get; set; } = "{}";
    public string Content { get; set; } = string.Empty;
    public int Version { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string WorkingNotes { get; set; } = InitialNotes;
    public Guid NotesVersion { get; set; }
    public string ChatLog { get; set; } = "[]";
    /// <summary>Bounded undo history of earlier saved versions, oldest first (max 8).</summary>
    public string History { get; set; } = "[]";
}
