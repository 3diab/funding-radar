#nullable enable

using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace FundingRadar.Api.Services;

internal static class ProposalReplyPolicy
{
    private static readonly Regex Han = new(@"[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff]+", RegexOptions.CultureInvariant);
    private static readonly Regex EastAsianLanguage = new(
        @"\b(?:på|in|to|till)\s+(?:kinesiska|japanska|mandarin|chinese|japanese|cantonese|kantonesiska)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SourceRequest = new(
        @"\b(?:kan du|skulle du kunna|vill du|vänligen|can you|could you|please)\b[^.?!\r\n]{0,100}" +
        @"\b(?:skicka|dela|bifoga|länka|klistra in|ange|supply|provide|share|send|upload|paste)\b[^.?!\r\n]{0,100}" +
        @"\b(?:länk\w*|url\w*|utlysningsdokument\w*|utlysningsunderlag\w*|deadline\w*|sista ansökningsdag\w*|call documents?|call link|link to the call)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string? Check(string answer, string question, string sources)
    {
        if (SourceRequest.IsMatch(answer)) return "request-for-call-data";
        if (EastAsianLanguage.IsMatch(question) || Han.Matches(question).Any(match => match.Length >= 4))
            return null;
        return Han.Matches(answer).Any(match =>
            !question.Contains(match.Value, StringComparison.Ordinal) && !sources.Contains(match.Value, StringComparison.Ordinal))
            ? "unexpected-script" : null;
    }

    /// <summary>
    /// Removes stray East Asian character runs that the model leaks into Swedish
    /// text during long generations (a known Qwen token-leak). Leaked runs are
    /// often short (1-3 characters), so every run is removed unless it appears
    /// in the question or sources, in which case it is a legitimate quotation
    /// and kept. Returns the cleaned text plus how much was removed.
    /// </summary>
    internal static (string Answer, int Runs, int Chars) Repair(string answer, string question, string sources)
    {
        var runs = 0;
        var chars = 0;
        var cleaned = Han.Replace(answer, match =>
        {
            var value = match.Value;
            if (question.Contains(value, StringComparison.Ordinal) ||
                sources.Contains(value, StringComparison.Ordinal)) return value;
            runs++;
            chars += value.Length;
            return "";
        });
        return (cleaned, runs, chars);
    }
}
