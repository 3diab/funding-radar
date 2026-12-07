#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FundingRadar.Api.Services;

internal sealed partial class WebsiteSourceImporter
{
    private const RegexOptions HtmlOptions = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");
    private static readonly Regex PortalArticle = new("""<article\b[^>]*\bclass="[^"]*\btype-post\b[^"]*"[^>]*>(?<body>.*?)</article\s*>""",
        HtmlOptions, RegexTimeout);
    private static readonly Regex PortalTitle = new("""<h[23]\b[^>]*\bclass="[^"]*\bentry-title\b[^"]*"[^>]*>\s*<a\b[^>]*\bhref="(?<url>[^"]+)"[^>]*>(?<text>.*?)</a>""",
        HtmlOptions, RegexTimeout);
    private static readonly Regex PortalSummary = new("""<div\b[^>]*\bclass="[^"]*\bentry-summary\b[^"]*"[^>]*>(?<text>.*?)</div>""",
        HtmlOptions, RegexTimeout);
    private static readonly Regex PortalNext = new("""<link\b[^>]*\brel="next"[^>]*\bhref="(?<url>[^"]+)"[^>]*>""",
        HtmlOptions, RegexTimeout);
    private static readonly Regex PortalDeadline = new(
        """\bDeadline\s*:\s*(?<date>\d{1,2}\s+[A-Za-z]+\s+\d{4})(?:\s+at\s+(?<time>\d{1,2}:\d{2})\s+(?<zone>Brussels(?: time)?|CET|CEST))?""",
        HtmlOptions, RegexTimeout);

    private static bool IsFundingPortal(Uri link) => link.Host is "eufundingportal.eu" or "www.eufundingportal.eu";

    private async Task<Scan> ScanFundingPortalAsync(Uri address, CancellationToken token)
    {
        var previews = new Dictionary<string, Item>(StringComparer.Ordinal);
        var visited = new HashSet<Uri>();
        // Bound each scan to the newest three pages of the configured listing.
        for (var index = 0; index < 3 && visited.Add(address); index++)
        {
            var (page, html) = await GetAsync(address, token);
            if (!IsFundingPortal(page)) break;
            foreach (var item in ParseFundingPortalList(page, html))
                previews.TryAdd(item.Url, item);
            if (!TryLink(page, PortalNext.Match(html).Groups["url"].Value, out var next) || !IsFundingPortal(next)) break;
            address = next;
        }
        if (previews.Count == 0) return new("needs-link", []);

        var now = DateTime.UtcNow;
        var items = previews.Values.ToArray();
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Length),
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 8 }, async (index, cancellation) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                var (page, detail) = await GetAsync(new Uri(items[index].Url), timeout.Token);
                if (IsFundingPortal(page)) items[index] = ReadFundingPortalDetails(items[index], detail);
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested &&
                ex is HttpRequestException or SocketException or System.IO.IOException or OperationCanceledException or RegexMatchTimeoutException)
            {
                // Keep the public listing even if its detail page was temporarily unavailable.
            }
        });
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, DigestMail.Stockholm).Date;
        return new("checked", items.Where(item => item.Deadline == null ||
            (item.DateOnly ? item.Deadline >= today : item.Deadline > now)).ToArray());
    }

    internal static IReadOnlyList<Item> ParseFundingPortalList(Uri page, string html)
    {
        var items = new List<Item>();
        foreach (Match article in PortalArticle.Matches(html))
        {
            var markup = article.Groups["body"].Value;
            var title = PortalTitle.Match(markup);
            if (!title.Success || !TryLink(page, WebUtility.HtmlDecode(title.Groups["url"].Value), out var link) ||
                !IsFundingPortal(link)) continue;
            var heading = CleanPortalText(title.Groups["text"].Value);
            if (!heading.StartsWith("Call for ", StringComparison.OrdinalIgnoreCase)) continue;
            items.Add(new(heading, link.AbsoluteUri, CleanPortalText(PortalSummary.Match(markup).Groups["text"].Value),
                null, false));
        }
        return items;
    }

    internal static Item ReadFundingPortalDetails(Item item, string html)
    {
        var restricted = html.Contains("mepr-unauthorized-message", StringComparison.OrdinalIgnoreCase);
        var deadline = PortalDeadline.Match(CleanPortalText(html));
        if (!DateOnly.TryParseExact(deadline.Groups["date"].Value, new[] { "d MMMM yyyy", "d MMM yyyy" },
            CultureInfo.GetCultureInfo("en-GB"), DateTimeStyles.None, out var date))
            return item with { RequiresSignIn = restricted };

        if (TimeOnly.TryParseExact(deadline.Groups["time"].Value, "H:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var clock) && !Brussels.IsInvalidTime(date.ToDateTime(clock)))
            return item with { RequiresSignIn = restricted, Deadline = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(clock), Brussels) };

        return item with { RequiresSignIn = restricted, Deadline = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), DateOnly = true };
    }

    private static string CleanPortalText(string html) => Regex.Replace(
        WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " ", HtmlOptions, RegexTimeout)),
        @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim();
}
