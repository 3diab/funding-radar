#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using FundingRadar.Core.Models;

namespace FundingRadar.Api.Services;

internal sealed partial class WebsiteSourceImporter : IDisposable
{
    private const int MaxBytes = 2_000_000;
    private static readonly Regex JsonScripts = new(
        """<script\b[^>]*\btype\s*=\s*["']application/ld\+json["'][^>]*>(?<data>.*?)</script\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    private static readonly Regex FeedLinks = new(
        """<link\b(?=[^>]*type\s*=\s*["']application/(?:rss|atom)\+xml["'])[^>]*href\s*=\s*["'](?<url>[^"']+)["'][^>]*>""",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Uri EsfListing = new("https://www.esf.se/utlysningar/");
    private const string EsfEndpoint = "https://www.esf.se/wp-json/esf/v1/load-announcements";
    private readonly HttpClient _client = new(CreatePublicHandler());

    internal static SocketsHttpHandler CreatePublicHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = ConnectPublicAsync
    };

    public async Task<Scan> ScanAsync(FundingSource source, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        try
        {
            if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var address)) return new("unavailable", []);
            if (IsFundingPortal(address))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(35));
                return await ScanFundingPortalAsync(address, token);
            }
            if (address.Host is "www.esf.se" or "esf.se" && address.AbsolutePath.TrimEnd('/') == "/utlysningar")
                return await ScanEsfAsync(token);
            var (page, body) = await GetAsync(address, token);
            var scan = Parse(page, body, DateTime.UtcNow);
            if (scan.Status != "needs-link") return scan;

            var feed = FeedLinks.Match(body);
            if (feed.Success && TryLink(page, WebUtility.HtmlDecode(feed.Groups["url"].Value), out var feedUrl) &&
                feedUrl.Host == page.Host)
            {
                using var feedTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                feedTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var (feedPage, feedBody) = await GetAsync(feedUrl, feedTimeout.Token);
                    var feedScan = Parse(feedPage, feedBody, DateTime.UtcNow);
                    if (feedScan.Status == "checked") return feedScan;
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is HttpRequestException or SocketException or System.IO.IOException or OperationCanceledException)
                {
                    // A broken feed must not prevent checking the public page.
                }
            }
            return await ScanPublicListingsAsync(page, body, token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is HttpRequestException or SocketException or System.IO.IOException or OperationCanceledException or
                RegexMatchTimeoutException or JsonException)
        {
            return new("unavailable", []);
        }
    }

    private async Task<Scan> ScanEsfAsync(CancellationToken token)
    {
        var items = new List<Item>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, DigestMail.Stockholm));
        int pages;
        var page = 1;
        do
        {
            var url = new Uri($"{EsfEndpoint}?post_type=announcement&fund=ESF%2B&statuses=%C3%96ppen&per_page=30&page={page++}");
            var (_, body) = await GetAsync(url, token);
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (!root.TryGetProperty("max_num_pages", out var pageCount) || !pageCount.TryGetInt32(out pages) ||
                pages is < 0 or > 20 || !root.TryGetProperty("html", out var markup) ||
                markup.ValueKind != JsonValueKind.String)
                throw new JsonException("ESF-rådet returnerade en ogiltig lista.");

            var html = markup.GetString()!;
            var parsed = ParseEsf(html, today);
            if (pages > 0 && !html.Contains("tag-ongoing", StringComparison.Ordinal))
                throw new JsonException("ESF-rådets öppna utlysningar saknade förväntad märkning.");
            items.AddRange(parsed);
        } while (page <= pages);
        return new("checked", items.DistinctBy(item => item.Url).ToArray());
    }

    internal static IReadOnlyList<Item> ParseEsf(string html, DateOnly today)
    {
        var items = new List<Item>();
        foreach (Match article in Regex.Matches(html, @"<article\b[^>]*>(?<card>.*?)</article\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1)))
        {
            var card = article.Groups["card"].Value;
            if (!card.Contains("tag-ongoing", StringComparison.Ordinal)) continue;
            var title = Regex.Match(card, """<h3\b[^>]*>\s*<a\b[^>]*href="(?<url>[^"]+)"[^>]*>(?<title>.*?)</a>""",
                RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            var deadline = Regex.Match(card, """<strong>\s*Stänger:\s*</strong>\s*<span>\s*<time\b[^>]*datetime="(?<date>\d{4}-\d{2}-\d{2})" """.TrimEnd(),
                RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            if (!title.Success || !TryLink(EsfListing, WebUtility.HtmlDecode(title.Groups["url"].Value), out var link) ||
                link.Host != EsfListing.Host || link.AbsolutePath != "/utlysningar/utlysning/" ||
                !DateOnly.TryParseExact(deadline.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) || date < today)
                continue;

            var summary = Regex.Match(card, """<div class="summary">(?<text>.*?)</div>""", RegexOptions.Singleline,
                TimeSpan.FromSeconds(1));
            static string Clean(string value) => WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]*>", "")).Trim();
            items.Add(new(Clean(title.Groups["title"].Value), link.AbsoluteUri,
                Clean(summary.Groups["text"].Value), date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), true));
        }
        return items;
    }

    private async Task<(Uri Address, string Body)> GetAsync(Uri address, CancellationToken token)
    {
        for (var hop = 0; hop <= 3; hop++)
        {
            if (!AllowedUrl(address)) throw new HttpRequestException("Unsupported source address.");
            using var response = await _client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                address = new Uri(address, location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var buffer = new System.IO.MemoryStream();
            var bytes = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(bytes.AsMemory(), token)) > 0)
            {
                if (buffer.Length + read > MaxBytes) throw new HttpRequestException("Source response exceeds the size limit.");
                buffer.Write(bytes, 0, read);
            }
            return (address, Encoding.UTF8.GetString(buffer.ToArray()).TrimStart('\uFEFF'));
        }
        throw new HttpRequestException("Too many redirects.");
    }

    internal static bool AllowedUrl(Uri url) => url.IsAbsoluteUri && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.Host.Contains('.') && (url.Scheme is "http" or "https");

    private static bool TryLink(Uri page, string? value, out Uri link)
    {
        if (!string.IsNullOrWhiteSpace(value) && Uri.TryCreate(page, value, out var parsed) && AllowedUrl(parsed))
        {
            link = new UriBuilder(parsed) { Fragment = "" }.Uri;
            return true;
        }
        link = page;
        return false;
    }

    private static async ValueTask<System.IO.Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
        // Connect to the checked address, so DNS changes cannot redirect the connection to a private network.
        foreach (var address in addresses.Where(IsPublic))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("Source has no reachable public address.");
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 16)
            return (bytes[0] & 0xE0) == 0x20 && !(bytes[0] == 0x20 && bytes[1] == 0x02) &&
                !(bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] < 2 || (bytes[2] == 0x0d && bytes[3] == 0xb8)));

        return bytes[0] is > 0 and < 224 and not (10 or 127) &&
            !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) &&
            !(bytes[0] == 169 && bytes[1] == 254) &&
            !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
            !(bytes[0] == 192 && bytes[1] is 0 or 168) &&
            !(bytes[0] == 198 && bytes[1] is 18 or 19) &&
            !(bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) &&
            !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
    }

    internal static Scan Parse(Uri page, string body, DateTime now)
    {
        var items = new List<Item>();
        var structured = false;
        void Add(string? title, string? url, string? description, string? cutoff)
        {
            if (string.IsNullOrWhiteSpace(title) || !TryLink(page, url, out var link)) return;
            var dateOnly = DateOnly.TryParseExact(cutoff, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            DateTime deadline;
            if (dateOnly)
            {
                if (date < DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, DigestMail.Stockholm))) return;
                deadline = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            }
            else
            {
                if (!DateTimeOffset.TryParse(cutoff, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ||
                    time.UtcDateTime <= now) return;
                deadline = time.UtcDateTime;
            }
            items.Add(new(title.Trim(), link.AbsoluteUri, description ?? "", deadline, dateOnly));
        }

        void ReadJson(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Array)
                foreach (var child in value.EnumerateArray()) ReadJson(child);
            if (value.ValueKind != JsonValueKind.Object) return;
            string? Field(string key) => value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
                ? field.GetString() : null;
            var cutoff = Field("applicationDeadline") ?? Field("deadline") ?? Field("closingDate");
            if (cutoff != null)
            {
                structured = true;
                Add(Field("name") ?? Field("headline") ?? Field("title"), Field("url"), Field("description"), cutoff);
            }
            foreach (var key in new[] { "@graph", "itemListElement", "item", "mainEntity", "items", "opportunities" })
                if (value.TryGetProperty(key, out var child)) ReadJson(child);
        }

        void ReadJsonText(string text)
        {
            try { using var json = JsonDocument.Parse(text); ReadJson(json.RootElement); }
            catch (JsonException) { }
        }

        if (body.TrimStart().StartsWith('{') || body.TrimStart().StartsWith('['))
            ReadJsonText(body);
        foreach (Match script in JsonScripts.Matches(body))
            ReadJsonText(script.Groups["data"].Value);
        if (body.TrimStart().StartsWith("<?xml", StringComparison.Ordinal) ||
            Regex.IsMatch(body, @"^\s*<(rss|feed|rdf:RDF)\b", RegexOptions.IgnoreCase))
        {
            try
            {
                using var input = new System.IO.StringReader(body);
                using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var xml = XDocument.Load(reader);
                foreach (var entry in xml.Descendants().Where(node => node.Name.LocalName is "item" or "entry"))
                {
                    XElement? Field(params string[] names) => entry.Elements().FirstOrDefault(node =>
                        names.Contains(node.Name.LocalName, StringComparer.OrdinalIgnoreCase));
                    var cutoff = Field("deadline", "applicationDeadline", "closingDate", "validThrough")?.Value;
                    if (cutoff == null) continue;
                    structured = true;
                    var link = entry.Elements().FirstOrDefault(node => node.Name.LocalName == "link" &&
                        ((string?)node.Attribute("rel") is null or "alternate"));
                    Add(Field("title")?.Value, (string?)link?.Attribute("href") ?? link?.Value,
                        Field("description", "summary")?.Value, cutoff);
                }
            }
            catch (XmlException) { }
        }
        return new(structured ? "checked" : "needs-link", items.DistinctBy(item => item.Url).ToArray());
    }

    public void Dispose() => _client.Dispose();

    internal sealed record Scan(string Status, IReadOnlyList<Item> Items);
    internal sealed record Item(string Title, string Url, string Description, DateTime? Deadline, bool DateOnly,
        bool? RequiresSignIn = null);
}
