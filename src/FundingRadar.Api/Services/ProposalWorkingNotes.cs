#nullable enable

using System;
using System.Linq;
using FundingRadar.Core.Models;

namespace FundingRadar.Api.Services;

internal static class ProposalWorkingNotes
{
    private const string HistoryHeading = "\n\n## Historik\n";
    private const string ReplyMarker = "---SVAR---";
    private const string DraftMarker = "---UTKAST---";

    internal static string ReadContext(string notes)
    {
        var (plan, history) = Split(notes);
        if (history.Length > 1_200)
        {
            var lineEnd = history.IndexOf('\n', history.Length - 1_200);
            history = lineEnd >= 0 ? history[(lineEnd + 1)..] : "";
        }
        return plan + HistoryHeading + history;
    }

    internal static WorkResult Update(string? current, string question, string output, DateTime now)
    {
        var (oldPlan, history) = Split(current ?? ProposalDraft.InitialNotes);
        output = output.Replace("\r\n", "\n");
        var marker = FindMarker(output, ReplyMarker);
        var update = marker >= 0 ? output[..marker] : "";
        var answer = marker >= 0 ? output[(marker + ReplyMarker.Length)..].Trim() : output;
        var draftIndex = FindMarker(answer, DraftMarker);
        var draftText = draftIndex >= 0 ? answer[(draftIndex + DraftMarker.Length)..].Trim() : null;
        if (draftIndex >= 0) answer = answer[..draftIndex].Trim();
        if (answer.Length == 0 && !string.IsNullOrWhiteSpace(draftText)) answer = "Jag har tagit fram ett utkast.";

        var task = Field(update, "ATT GÖRA:", 450) ?? Line(question, 260);
        var next = Field(update, "NÄSTA STEG:", 450) ?? Section(oldPlan, "## Nästa steg") ?? "Granska svaret och välj nästa steg.";
        var change = Field(update, "HÄNDELSE:", 300) ?? Line(answer, 240);
        var notes = $"# Arbetsanteckningar\n\n## Att göra\n{task}\n\n## Nästa steg\n{next}" +
            HistoryHeading + history + $"- {now:yyyy-MM-dd HH:mm} UTC — {Line(question, 160)} → {change}\n";
        return new(answer, string.IsNullOrWhiteSpace(draftText) ? null : draftText, notes);
    }

    private static int FindMarker(string text, string marker)
    {
        if (text.StartsWith(marker + "\n", StringComparison.Ordinal)) return 0;
        var index = text.IndexOf("\n" + marker + "\n", StringComparison.Ordinal);
        return index >= 0 ? index + 1 : -1;
    }

    private static (string Plan, string History) Split(string notes)
    {
        var marker = notes.IndexOf(HistoryHeading, StringComparison.Ordinal);
        return marker < 0 ? (notes, "") : (notes[..marker], notes[(marker + HistoryHeading.Length)..]);
    }

    private static string? Field(string text, string label, int limit)
    {
        var line = text.Split('\n').Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith(label, StringComparison.OrdinalIgnoreCase));
        return line is not null && line.Length > label.Length ? Line(line[label.Length..], limit) : null;
    }

    private static string? Section(string text, string heading)
    {
        var lines = text.Split('\n');
        var index = Array.IndexOf(lines, heading);
        return index >= 0 && index + 1 < lines.Length && lines[index + 1] != "–" ? lines[index + 1] : null;
    }

    private static string Line(string text, int limit)
    {
        var line = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= limit) return line;
        return line[..(char.IsHighSurrogate(line[limit - 1]) ? limit - 1 : limit)] + "…";
    }

    internal sealed record WorkResult(string Answer, string? DraftText, string Notes);
}
