#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Services;

public class EurostarsImporter(HttpClient client, AppDbContext db)
{
    internal const string SourceName = "Eureka · Eurostars";
    internal const string SwedishProgramme = "https://www.vinnova.se/eurostars/";
    internal const string Eligibility = "Konsortiet ska ledas av ett innovativt litet eller medelstort företag och " +
        "omfatta deltagare från minst två Eurostarsländer. Ett svenskt företag behöver bland annat vara registrerat " +
        "som aktiebolag och arbetsgivare samt ha minst två registrerade årsredovisningar.";

    private static readonly Regex RoundPattern = new(@"\bEurostars\b[^\r\n]{0,80}?\bcall\s+(?<number>\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CalendarItem = new(
        """aria-label="Viktigt datum, Eurostars call (?<number>\d+) (?<event>öppnar|stänger),[^"]*"(?<content>.*?)<!-- /item -->""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex DateAttribute = new("<time\\b[^>]*\\bdatetime=\"(?<date>[^\"]+)\"",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex EurekaLink = new(
        "href=\"(?<url>https://www\\.eurekanetwork\\.org/programmes-and-calls/eurostars/[a-z0-9-]+/?)\"",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task<bool> ImportAsync(CancellationToken cancellationToken)
    {
        var html = await client.GetStringAsync(SwedishProgramme, cancellationToken);
        var rounds = Parse(html, DateTime.UtcNow);
        if (rounds == null) return false;
        if (rounds.Count == 0) return true;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(823157450)", cancellationToken);
        var existing = await db.Opportunities.Where(item => item.SourceName == SourceName ||
            (item.SourceName == "Vinnova" && EF.Functions.ILike(item.Title, "%eurostars%")))
            .OrderBy(item => item.Id).ToListAsync(cancellationToken);
        foreach (var round in rounds)
        {
            var item = existing.FirstOrDefault(item => item.SourceName == SourceName && GetRound(item.Title) == round.Number)
                ?? existing.FirstOrDefault(item => GetRound(item.Title) == round.Number);
            if (item == null)
            {
                item = new Opportunity();
                db.Opportunities.Add(item);
            }

            item.SourceName = SourceName;
            item.SourceUrl = round.Url;
            item.Title = $"Eurostars Call {round.Number} – internationell FoU för innovativa små och medelstora företag";
            item.Description = "Eurostars finansierar internationella utvecklingsprojekt för nya produkter, processer och tjänster.";
            item.Eligibility = Eligibility;
            item.OpensAt = round.OpensAt;
            item.Deadline = round.Deadline;
            item.DeadlineDateOnly = false;
            item.FundingNote = "För svenska parter är taket tillsammans 5 mn SEK med ett svenskt SMF, annars 2 mn SEK. " +
                "Svenska SMF kan få upp till 50 % av sina stödberättigande kostnader och behöver täcka minst 50 % själva. " +
                "Andra aktörstyper har egna stödnivåer.";
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    internal static string? GetRound(string title)
    {
        var match = RoundPattern.Match(title);
        return match.Success ? match.Groups["number"].Value : null;
    }

    internal static IReadOnlyList<Round>? Parse(string html, DateTime utcNow)
    {
        var dates = new List<(string Number, bool Closes, DateTime Date, string Url)>();
        foreach (Match item in CalendarItem.Matches(WebUtility.HtmlDecode(html)))
        {
            var content = item.Groups["content"].Value;
            var date = DateAttribute.Match(content).Groups["date"].Value;
            var url = EurekaLink.Match(content).Groups["url"].Value;
            if (url.Length == 0 || !DateTime.TryParseExact(date, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local) || DigestMail.Stockholm.IsInvalidTime(local))
                continue;

            dates.Add((item.Groups["number"].Value,
                item.Groups["event"].Value.Equals("stänger", StringComparison.OrdinalIgnoreCase),
                TimeZoneInfo.ConvertTimeToUtc(local, DigestMail.Stockholm), url.TrimEnd('/') + "/"));
        }

        if (!dates.Any(date => date.Closes)) return null;
        return dates.GroupBy(date => date.Number).SelectMany(group =>
            group.Where(date => date.Closes && date.Date > utcNow).OrderBy(date => date.Date).Take(1)
                .Select(close => new Round(close.Number, close.Url,
                    group.Where(date => !date.Closes && date.Date < close.Date).Select(date => (DateTime?)date.Date).Min(),
                    close.Date))).ToArray();
    }

    internal sealed record Round(string Number, string Url, DateTime? OpensAt, DateTime Deadline);
}
