#nullable enable

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Services;

// Reads collaboration requirements only where the source states them explicitly.
// Anything ambiguous stays unknown on purpose: a wrong badge costs more than none.
internal static class CollaborationExtraction
{
    private static readonly Regex Solo = new(
        @"(?:kan|ska|får)\s+(?:göras\s+|söka\s+|ansöka\s+|göra\s+)?ensam|ensam\s+ansökan|single\s+appl(?:icant|ication)|solo\s+appl(?:icant|ication)|utan\s+(?:samarbets)?partner|no\s+partner\s+required|individuell\s+ansökan",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Partner = new(
        @"(?:krävs|krav\s+på|måste|must|require[sd]?)\s+(?:ett\s+|en\s+)?(?:konsortium|consortium|samarbete|partner)|" +
        @"(?:konsortium|consortium|partnerkrav|samverkanskrav)\s+(?:krävs|requir|måste|must)|" +
        @"(?:minst|at\s+least)\s+(?:\w+|\d+)\s+(?:oberoende\s+)?(?:organisationer|partner|sökande|parter|applicants|partners)|" +
        @"partner\s+(?:required|ansökan\s+krävs)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string? FromText(string? eligibility, string? description)
    {
        foreach (var text in new[] { eligibility, description })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            foreach (var (pattern, format) in new[] { (Solo, "solo"), (Partner, "partner") })
            {
                var match = pattern.Match(text);
                if (!match.Success) continue;
                var sentence = Sentence(text, match.Index);
                return System.Text.Json.JsonSerializer.Serialize(new { format, detail = sentence });
            }
        }
        return null;
    }

    // The matched sentence is the evidence the badge can point back to.
    private static string Sentence(string text, int index)
    {
        var start = text.LastIndexOfAny(new[] { '.', '!', '?', '\n' }, Math.Max(0, index - 1)) + 1;
        var end = text.IndexOfAny(new[] { '.', '!', '?', '\n' }, Math.Min(index + 40, text.Length));
        if (end < 0) end = text.Length;
        var sentence = text[start..Math.Min(end + 1, text.Length)].Trim();
        return sentence.Length > 240 ? sentence[..240] : sentence;
    }

    internal static async Task FillMissingAsync(AppDbContext db, CancellationToken token)
    {
        var rows = await db.Opportunities
            .Where(o => o.CollaborationFacts == null && o.SourceName != "Manuellt")
            .Select(o => new { o.Id, o.Eligibility, o.Description }).ToListAsync(token);
        foreach (var row in rows)
        {
            var facts = FromText(row.Eligibility, row.Description);
            if (facts != null)
                await db.Opportunities.Where(o => o.Id == row.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(o => o.CollaborationFacts, facts), token);
        }
    }
}