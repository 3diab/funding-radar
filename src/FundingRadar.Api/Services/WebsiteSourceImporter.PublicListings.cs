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
    private static readonly Regex PublicHeading = new(
        """<h[2-5]\b[^>]*>\s*<a\b[^>]*\bhref\s*=\s*["'](?<url>[^"']+)["'][^>]*>(?<title>.*?)</a>\s*</h[2-5]>|<a\b[^>]*\bhref\s*=\s*["'](?<url>[^"']+)["'][^>]*>\s*<h[2-5]\b[^>]*>(?<title>.*?)</h[2-5]>\s*</a>""",
        HtmlOptions, RegexTimeout);
    private static readonly Regex PublicAnchor = new("""<a\b[^>]*\bhref\s*=\s*["'](?<url>[^"']+)["'][^>]*>(?<title>.*?)</a>""",
        HtmlOptions, RegexTimeout);
    private static readonly Regex CallTitle = new(
        @"^(?:call for (?:proposals|applications|projects)|(?:open|funding|grant) call\b|(?:öppen |kommande )?utlysning\s*[:–-])",
        HtmlOptions, RegexTimeout);
    private static readonly Regex CallPath = new(
        @"(?:/(?:utlysningar?/utlysningar?|calls(?:-for-proposals)?|open-calls|funding-opportunities|utlysningar|utlysning)/[^/]+|/(?:open-call|call-for-proposals|call-for-applications)[-/][^/]+|/utlysningar/utlysning/\?dnr=)",
        HtmlOptions, RegexTimeout);
    private static readonly Regex ListingTitle = new(
        @"^(?:(?:se |visa |view |see )?(?:alla |all )?(?:aktuella |öppna |open |current )?(?:utlysningar|calls(?: for proposals)?|funding opportunities|open calls)|sök finansiering|sök stöd)$",
        HtmlOptions, RegexTimeout);
    private static readonly Regex AccessNotice = new(
        """mepr-unauthorized-message|(?:log[ -]?in|sign[ -]?in|logga in)\s+(?:to|för att)\s+(?:view|read|see|läsa|visa|se)\s+(?:the\s+|de\s+|alla\s+)?(?:full|details|this call|fullständiga|detaljer|utlysningen)|(?:members only|membership required|subscription required)\s+(?:to read|to view|for full)""",
        HtmlOptions, RegexTimeout);
    private static readonly Regex PublicDeadline = new(
        @"\b(?:deadline|closing date|application deadline|sista ansökningsdag|stänger)\s*:?\s*(?<date>\d{4}-\d{2}-\d{2}|\d{1,2}\.\d{1,2}\.\d{4}|\d{1,2}\s+[\p{L}]+\s+\d{4})\b",
        HtmlOptions, RegexTimeout);
    private static readonly Regex ListingParagraph = new(@"<p\b[^>]*>(?<text>.*?)</p>", HtmlOptions, RegexTimeout);

    private async Task<Scan> ScanPublicListingsAsync(Uri page, string html, CancellationToken token)
    {
        var previews = ParsePublicListings(page, html);
        if (previews.Count == 0)
        {
            var links = PublicAnchor.Matches(html).Select(match => ListingTitle.IsMatch(CleanPortalText(match.Groups["title"].Value)) &&
                TryLink(page, WebUtility.HtmlDecode(match.Groups["url"].Value), out var url) && url.Host == page.Host && url != page
                ? url : null).OfType<Uri>().Distinct().Take(2).ToArray();
            var linked = await Task.WhenAll(links.Select(async link =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var (address, body) = await GetAsync(link, timeout.Token);
                    return ParsePublicListings(address, body);
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is HttpRequestException or SocketException or System.IO.IOException or OperationCanceledException)
                {
                    return Array.Empty<Item>();
                }
            }));
            previews = linked.SelectMany(items => items).DistinctBy(item => item.Url).Take(20).ToArray();
        }
        if (previews.Count == 0) return new("needs-link", []);

        var now = DateTime.UtcNow;
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, DigestMail.Stockholm).Date;
        var items = previews.ToArray();
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Length),
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 8 }, async (index, cancellation) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var (address, body) = await GetAsync(new Uri(items[index].Url), timeout.Token);
                items[index] = ReadPublicListingDetails(items[index], address, body);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                items[index] = items[index] with { RequiresSignIn = true };
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested &&
                ex is HttpRequestException or SocketException or System.IO.IOException or OperationCanceledException or RegexMatchTimeoutException)
            {
                // The public preview is still useful if the detail page cannot be read.
            }
        });
        return new("checked", items.Where(item => item.Deadline == null ||
            (item.DateOnly ? item.Deadline >= today : item.Deadline > now)).ToArray());
    }

    internal static IReadOnlyList<Item> ParsePublicListings(Uri page, string html)
    {
        var headings = PublicHeading.Matches(html);
        var found = new Dictionary<string, Item>(StringComparer.Ordinal);
        for (var index = 0; index < headings.Count && found.Count < 20; index++)
        {
            var heading = headings[index];
            var title = CleanPortalText(heading.Groups["title"].Value);
            if (title.Length < 12 || ListingTitle.IsMatch(title) ||
                !TryLink(page, WebUtility.HtmlDecode(heading.Groups["url"].Value), out var url) ||
                url.Host != page.Host || url == page ||
                (!CallTitle.IsMatch(title) && !CallPath.IsMatch(url.PathAndQuery)))
                continue;

            var start = heading.Index + heading.Length;
            var end = Math.Min(start + 1800, index + 1 < headings.Count ? headings[index + 1].Index : html.Length);
            var card = html[start..end];
            var paragraph = ListingParagraph.Match(card);
            var item = new Item(title, url.AbsoluteUri, CleanPortalText(paragraph.Groups["text"].Value), null, false);
            found.TryAdd(item.Url, ReadPublicListingDetails(item, url, card));
        }
        return found.Values.ToArray();
    }

    internal static Item ReadPublicListingDetails(Item item, Uri page, string body)
    {
        if (Regex.IsMatch(page.AbsolutePath, @"/(?:login|logga-in|sign-in|signin)(?:/|$)", HtmlOptions, RegexTimeout) ||
            AccessNotice.IsMatch(CleanPortalText(body)) || body.Contains("mepr-unauthorized-message", StringComparison.OrdinalIgnoreCase))
            item = item with { RequiresSignIn = true };

        foreach (Match deadline in PublicDeadline.Matches(CleanPortalText(body)))
        {
            var value = deadline.Groups["date"].Value;
            if (DateOnly.TryParseExact(value, new[] { "yyyy-MM-dd", "d.M.yyyy", "d MMMM yyyy", "d MMM yyyy" },
                    CultureInfo.GetCultureInfo("en-GB"), DateTimeStyles.None, out var date) ||
                DateOnly.TryParseExact(value, "d MMMM yyyy", CultureInfo.GetCultureInfo("sv-SE"), DateTimeStyles.None, out date))
                return item with { Deadline = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), DateOnly = true };
        }
        return item;
    }
}
