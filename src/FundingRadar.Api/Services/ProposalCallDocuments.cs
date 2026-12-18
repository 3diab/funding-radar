#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;

namespace FundingRadar.Api.Services;

public sealed class ProposalCallDocuments(IHttpClientFactory clients, IMemoryCache cache)
{
    private const int FileLimit = 10 * 1024 * 1024;
    private const int PageLimit = 1024 * 1024;
    private static readonly Regex Link = new("""https?://[^\s<>"'\])]+""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Main = new(@"<(main|article)\b[^>]*>(.*?)</\1\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    private static readonly Regex Hidden = new(@"<!--.*?-->|<(script|style|nav|header|footer|noscript)\b[^>]*>.*?</\1\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    private static readonly Regex Blocks = new(@"</(?:p|li|h[1-6]|tr|div|section)>|<br\s*/?>",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.None, TimeSpan.FromSeconds(1));

    internal static Uri[] Links(string? sourceUrl, string description) =>
        Link.Matches(WebUtility.HtmlDecode(description)).Select(match => match.Value)
            .Concat(sourceUrl is null ? [] : [sourceUrl])
            .Select(value => Uri.TryCreate(value.TrimEnd('.', ',', ';'), UriKind.Absolute, out var url) &&
                url.Scheme is ("http" or "https") && string.IsNullOrEmpty(url.UserInfo) ? url : null)
            .OfType<Uri>().Distinct().Take(8).ToArray();

    internal Task<Document[]> ReadAsync(Uri[] links, CancellationToken token, bool followRedirects = true) =>
        Task.WhenAll(links.OrderByDescending(url => IsDocument(url)).Take(3)
            .Select(url => ReadAsync(url, token, followRedirects)));

    internal static string Excerpt(string text, string question, int limit)
    {
        if (text.Length <= limit) return text;
        var terms = Regex.Matches(question.ToLowerInvariant(), @"[\p{L}\p{N}-]{4,}").Select(m => m.Value)
            .Distinct().Take(20).ToArray();
        var chunks = Enumerable.Range(0, (text.Length + 999) / 1000)
            .Select(index => (Index: index, Text: text.Substring(index * 1000, Math.Min(1000, text.Length - index * 1000)))).ToArray();
        // Retain the opening context and prefer sections matching the current question.
        var chosen = chunks.Skip(1).OrderByDescending(chunk =>
                terms.Count(term => chunk.Text.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Take(Math.Max(0, (limit - 1000) / 1000)).Prepend(chunks[0]).OrderBy(chunk => chunk.Index);
        return Cut(string.Join("\n[…]\n", chosen.Select(chunk => chunk.Text)), limit) + " [utdrag]";
    }

    internal static string Cut(string text, int length) => text.Length <= length ? text :
        text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    private async Task<Document> ReadAsync(Uri url, CancellationToken token, bool followRedirects)
    {
        if (!IsPublicSource(url)) return new(url.AbsoluteUri, null, "Automatisk läsning är inte tillgänglig för den här källan.");
        var key = ("proposal-call-document", url.AbsoluteUri, followRedirects);
        if (cache.TryGetValue(key, out string? cached) && cached is not null) return new(url.AbsoluteUri, cached, null);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var client = clients.CreateClient("ProposalCallDocuments");
            var address = url;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, budget.Token);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    if (!followRedirects || !Uri.TryCreate(address, location, out var next) || !IsPublicSource(next))
                        return new(url.AbsoluteUri, null, "Källan omdirigerar till en adress som inte kan läsas automatiskt.");
                    address = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    return new(url.AbsoluteUri, null, $"Källan kunde inte öppnas (HTTP {(int)response.StatusCode}).");

                var media = response.Content.Headers.ContentType?.MediaType;
                if (IsDocument(url) && media is ("text/html" or "application/xhtml+xml"))
                    return new(url.AbsoluteUri, null, "Dokumentlänken öppnade en webbsida i stället för filen.");
                var limit = media is "text/html" or "application/xhtml+xml" ? PageLimit : FileLimit;
                if (response.Content.Headers.ContentLength > limit)
                    return new(url.AbsoluteUri, null, "Källan är för stor för att läsas automatiskt.");
                await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
                using var buffer = new MemoryStream();
                var block = new byte[16 * 1024];
                int count;
                while ((count = await stream.ReadAsync(block, budget.Token)) > 0)
                {
                    if (buffer.Length + count > limit)
                        return new(url.AbsoluteUri, null, "Källan är för stor för att läsas automatiskt.");
                    buffer.Write(block, 0, count);
                }
                var data = buffer.ToArray();
                var extension = Extension(address, media);
                var text = extension switch
                {
                    ".html" => ReadHtml(Decode(data, response.Content.Headers.ContentType?.CharSet)),
                    ".txt" => Decode(data, response.Content.Headers.ContentType?.CharSet),
                    ".pdf" or ".docx" or ".xlsx" => await LibraryAttachmentText.ReadAsync("call" + extension, data, budget.Token),
                    ".dotx" => await LibraryAttachmentText.ReadAsync("call.docx", data, budget.Token),
                    _ => ""
                };
                if (string.IsNullOrWhiteSpace(text))
                    return new(url.AbsoluteUri, null, media is "text/html" or "application/xhtml+xml"
                        ? "Sidan kunde inte läsas automatiskt (webbsidor som renderas med JavaScript i webbläsaren ger ingen text att läsa)."
                        : "Källan innehåller ingen läsbar text. Skannade PDF-filer behöver ett textlager.");
                text = Cut(text.Trim(), 150_000);
                cache.Set(key, text, TimeSpan.FromMinutes(30));
                return new(url.AbsoluteUri, text, null);
            }
            return new(url.AbsoluteUri, null, "Källan kunde inte öppnas efter omdirigering.");
        }
        catch (Exception problem) when (problem is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            return new(url.AbsoluteUri, null, problem is OperationCanceledException
                ? "Källan hann inte svara." : "Dokumenttexten kunde inte läsas.");
        }
    }

    internal static bool IsPublicSource(Uri url) => WebsiteSourceImporter.AllowedUrl(url) && !url.IsLoopback &&
        (!IPAddress.TryParse(url.IdnHost, out var address) || WebsiteSourceImporter.IsPublic(address));

    private static bool IsDocument(Uri url) => Extension(url, null) is ".pdf" or ".docx" or ".dotx" or ".xlsx" or ".txt";

    private static string Extension(Uri url, string? media) => media switch
    {
        "application/pdf" => ".pdf",
        "text/html" or "application/xhtml+xml" => ".html",
        "text/plain" => ".txt",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
        _ when url.AbsolutePath.Split('/').Contains("PDF", StringComparer.OrdinalIgnoreCase) => ".pdf",
        _ => Path.GetExtension(url.AbsolutePath).ToLowerInvariant()
    };

    private static string Decode(byte[] data, string? charset) =>
        (string.IsNullOrWhiteSpace(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"')))
            .GetString(data).TrimStart('\uFEFF');

    private static string ReadHtml(string html)
    {
        var main = Main.Match(html);
        var body = main.Success ? main.Groups[2].Value : html;
        var text = string.Join('\n', WebUtility.HtmlDecode(Tags.Replace(Blocks.Replace(Hidden.Replace(body, ""), "\n"), " "))
            .Split('\n').Select(line => Regex.Replace(line, @"\s+", " ").Trim()).Where(line => line.Length > 0));
        return main.Success || text.Length >= 150 ? text : "";
    }

    internal sealed record Document(string Url, string? Text, string? Error);
}
