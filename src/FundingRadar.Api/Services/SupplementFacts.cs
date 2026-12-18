#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FundingRadar.Api.Services;

internal static class SupplementFacts
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly (string Category, Regex Heading, Regex Cue)[] Rules =
    [
        Rule("deadline", @"sista ansökningsdag(?:en)?|stängningsdatum|sista datum|deadline(?: for (?:submission|applications))?|closing date",
            @"sista (?:ansökningsdag(?:en)?|datum (?:för ansökan|att ansöka))|ansökan ska vara inne|utlysningen stänger|stängningsdatum|stänger(?=\s*:)|deadline|closing date"),
        Rule("opening", @"öppningsdatum|ansökan öppnar|öppnar|(?:call )?opening(?: date)?",
            @"öppningsdatum|(?:utlysningen|ansökan|ansökningsperioden) öppnar|öppnar(?: för ansökan|(?=\s*:))|(?:call )?opening(?: date|(?=\s*:))|(?:call|applications?) opens?"),
        Rule("funding", @"finansiering|medfinansiering|stödnivå|budget och stödnivå|(?:grant )?funding|(?:co[- ]?funding|co[- ]?financing)|budget and funding rate",
            @"medfinansier\w*|stödnivå\w*|bidragstak|(?:högst|maximalt) [\d ]+\s*(?:kr|SEK|EUR)|(?:finansierar|täcker) (?:upp till )?\d|(?:total|indikativ) budget|funding rate|(?:maximum|max\.?) (?:grant|contribution)|(?:grant|funding) (?:amount|up to)|eligible costs|co[- ]?funding|co[- ]?financing"),
        Rule("eligibility", @"behörighet(?:skrav)?|vem kan söka|vilka kan söka|sökande|eligibility(?: criteria| conditions)?|eligible applicants",
            @"behörig\w*|stödberättigade sökande|kan (?:ansöka|söka)|(?:sökande|huvudsökande|koordinator) (?:måste|ska)|eligible applicants?|(?:applicants?|coordinators?) must|eligibility criteria"),
        Rule("partners", @"samverkanskrav|partnerkrav|konsortiekrav|konsortiets sammansättning|consortium composition|partner requirements",
            @"samverkanskrav|partnerkrav|projektparter|konsorti\w*|consorti\w*|(?:minst|krävs?) [\w ]{0,30}partn\w*|partners? (?:requirements|are required|is required)|independent (?:entities|organisations)|(?:single|sole) applicants?|sökas ensam|enskild sökande"),
        Rule("application", @"så (?:här )?ansöker du|hur ansöker man|ansökningsprocess(?:en)?|hur man ansöker|formella krav|how to apply|application procedure|submission procedure|admissibility and documents",
            @"ansökningsprocess\w*|ansök via|skicka in|lämna in|ansökningsportal\w*|obligatorisk\w* bilag\w*|(?:bifoga|ansökan ska innehålla)|sidgräns|teckengräns|how to apply|application procedure|submit(?:ted)? (?:via|through|using|online)|submission (?:system|portal)|mandatory (?:attachments|annexes)|page limit|character limit|part [abc]\b"),
    ];

    internal sealed record Fact(string Category, string Text);

    internal static Fact[] Read(string? stored, string text) => stored is null
        ? Extract(text)
        : JsonSerializer.Deserialize<Fact[]>(stored, Json) ?? [];

    internal static Fact[] Extract(string text)
    {
        var candidates = Rules.Select(_ => new List<(string Text, bool Explicit)>()).ToArray();
        int section = -1, sectionLines = 0;
        // Include inline rules and nearby text under recognisable headings without inferring numeric values or roles.
        foreach (var part in Regex.Split(text, @"[\r\n\f]+|(?<=[.!?])[ \t]+(?=[\p{Lu}])"))
        {
            var line = Regex.Replace(part.Trim(), @"\s+", " ");
            if (line.Length == 0) continue;
            var heading = Array.FindIndex(Rules, rule => rule.Heading.IsMatch(line));
            if (heading >= 0)
            {
                section = heading;
                sectionLines = 4;
                continue;
            }

            var matches = Rules.Select(rule => rule.Cue.Match(line)).ToArray();
            var useSection = sectionLines > 0 && line.Length > 10 && !matches.Any(match => match.Success);
            for (int i = 0; i < Rules.Length; i++)
            {
                var match = matches[i];
                if (!match.Success && !(i == section && useSection)) continue;
                var start = match.Success && line.Length > 500 ? Math.Max(0, match.Index - 140) : 0;
                if (start > 0 && char.IsLowSurrogate(line[start])) start--;
                var excerpt = string.Concat(start > 0 ? "[…] " : "",
                    ProposalCallDocuments.Cut(line[start..], 500), line.Length - start > 500 ? " […]" : "");
                candidates[i].Add((excerpt, match.Success));
            }
            if (sectionLines > 0) sectionLines--;
        }

        return candidates.SelectMany((group, index) => group.OrderByDescending(item => item.Explicit)
            .DistinctBy(item => item.Text, StringComparer.OrdinalIgnoreCase).Take(4)
            .Select(item => new Fact(Rules[index].Category, item.Text))).ToArray();
    }

    private static (string, Regex, Regex) Rule(string category, string heading, string cue) =>
        (category, new Regex($@"^(?:\d+(?:\.\d+)*[.)]?\s+)?(?:{heading})\s*[:.]?$", Options | RegexOptions.Compiled),
            new Regex($@"\b(?:{cue})\b", Options | RegexOptions.Compiled));
}
