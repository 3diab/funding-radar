#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using FundingRadar.Core.Models;

namespace FundingRadar.Api.Services;

internal static class FundingTerms
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static void ApplyVinnova(Opportunity opportunity, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        opportunity.FundingNote = text.Trim();
        opportunity.GrantAmount = null;
        opportunity.GrantCurrency = null;
        opportunity.GrantScope = null;
        opportunity.GrantIsEstimate = false;
        var amountPattern = @"(?<value>\d(?:[\d \u00a0]*\d)?(?:[,.]\d+)?)\s*(?<scale>miljoner|miljon|milj\.?|MSEK|MEUR)?\s*(?<currency>kronor|kr\b|SEK|EUR|euro|NOK|€)?";
        var terms = Regex.Split(text, @"(?<=[.!?])\s+|\r?\n")
            .Where(sentence => !Regex.IsMatch(sentence, @"utlysningens totala budget|total utlysningsbudget", Options))
            .ToArray();
        var smeTerms = terms.Where(sentence => sentence.Contains("små och medelstora företag", StringComparison.OrdinalIgnoreCase)).ToArray();
        var monetary = (smeTerms.Length == 1 ? smeTerms : terms)
            .SelectMany(sentence => Regex.Matches(sentence, amountPattern, Options))
            .Where(match => match.Groups["currency"].Success || match.Groups["scale"].Success).ToArray();
        if (monetary.Length == 1 && TryNumber(monetary[0].Groups["value"].Value, out var value))
        {
            var scale = monetary[0].Groups["scale"].Value;
            var currency = monetary[0].Groups["currency"].Value;
            opportunity.GrantAmount = scale.Length != 0 ? value * 1_000_000 : value;
            opportunity.GrantCurrency = currency.Equals("NOK", StringComparison.OrdinalIgnoreCase) ? "NOK" :
                currency.StartsWith("eu", StringComparison.OrdinalIgnoreCase) || currency == "€" ||
                scale.Equals("MEUR", StringComparison.OrdinalIgnoreCase) ? "EUR" : "SEK";
        }
        else if (opportunity.SourceUrl.EndsWith("/2026-01806", StringComparison.Ordinal))
        {
            var partnerCap = Regex.Match(text, @"Projektparter från SE/NO/FI[^.]*?max\s+(?<value>[\d \u00a0]+)\s*NOK", Options);
            if (partnerCap.Success && TryNumber(partnerCap.Groups["value"].Value, out var cap))
            {
                opportunity.GrantAmount = cap;
                opportunity.GrantCurrency = "NOK";
                opportunity.GrantScope = "per svensk projektpart";
            }
        }

        opportunity.FundingRate = ReadPercent(text,
            @"(?:finansierar|stödnivån är|bidrag(?:et)? (?:täcker|får motsvara|får maximalt vara))[^.;%]{0,80}?(?<rate>\d{1,3}(?:[,.]\d+)?)\s*(?:%|procent)\s+av\b");
        opportunity.CoFundingRate = ReadPercent(text,
            @"(?:medfinansier(?:as|ing|at))[^.;%]{0,55}?(?:minst\s+)(?<rate>\d{1,3}(?:[,.]\d+)?)\s*(?:%|procent)")
            ?? (opportunity.FundingRate is decimal fundingRate ? 100 - fundingRate : null);
    }

    private static decimal? ReadPercent(string text, string pattern)
    {
        var match = Regex.Match(text, pattern, Options);
        return match.Success && TryNumber(match.Groups["rate"].Value, out var number) && number <= 100
            ? number : null;
    }

    private static bool TryNumber(string input, out decimal amount) =>
        decimal.TryParse(input.Replace(" ", "").Replace("\u00a0", "").Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
}
