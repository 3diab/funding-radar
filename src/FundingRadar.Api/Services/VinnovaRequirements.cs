#nullable enable

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Services;

public class VinnovaRequirements(HttpClient client, IMemoryCache cache, ILogger<VinnovaRequirements> logger)
{
    internal const string Search = SourceCatalog.VinnovaUrl + "Search/";
    private static readonly Uri Website = new("https://www.vinnova.se/");
    private static readonly Requirements Empty = new(null, null, null, Array.Empty<string>(), null);

    public async Task<Requirements> LoadAsync(string sourceUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var source) || source.Host != "data.vinnova.se")
            return Empty;

        var reference = Regex.Match(source.AbsolutePath, @"^/api/ansokningsomgangar/(\d{4}-\d{5})/?$").Groups[1].Value;
        if (reference.Length == 0) return Empty;

        try
        {
            var listing = await cache.GetOrCreateAsync("vinnova-requirements-list", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15);
                return await client.GetFromJsonAsync<Listing>(Search, cancellationToken)
                    ?? throw new JsonException("Tomt sökresultat från Vinnova.");
            });
            var hit = listing?.FindHitList?.FirstOrDefault(hit => hit.UtlysningSearchFindHit?.AoDiarienummer == reference);
            if (hit?.UtlysningSearchFindHit is not { } information ||
                !Uri.TryCreate(Website, hit.Url, out var page) || !Website.IsBaseOf(page) ||
                !page.AbsolutePath.StartsWith("/e/", StringComparison.Ordinal))
                return Empty;

            string[] formal;
            try
            {
                formal = await cache.GetOrCreateAsync("vinnova-formal-" + reference, async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(2);
                    var html = await client.GetStringAsync(page, cancellationToken);
                    var list = Regex.Match(html, @"formella krav[^<]*</p>\s*<ul\b[^>]*>(?<items>.*?)</ul>",
                        RegexOptions.IgnoreCase | RegexOptions.Singleline).Groups["items"].Value;
                    return Regex.Matches(list, @"<li\b[^>]*>(.*?)</li>", RegexOptions.Singleline)
                        .Select(item => WebUtility.HtmlDecode(Regex.Replace(item.Groups[1].Value, "<[^>]*>", " ")))
                        .Select(item => Regex.Replace(item, @"\s+", " ").Trim())
                        .Where(item => item.Length > 0).ToArray();
                }) ?? Array.Empty<string>();
            }
            catch (Exception ex) when (IsUpstreamError(ex, cancellationToken))
            {
                logger.LogWarning(ex, "Vinnovas formella krav för {Reference} kunde inte läsas.", reference);
                formal = Array.Empty<string>();
            }

            return new(information.Description2, information.Description1, information.Description3, formal, page.AbsoluteUri);
        }
        catch (Exception ex) when (IsUpstreamError(ex, cancellationToken))
        {
            logger.LogWarning(ex, "Vinnovas villkor för {Reference} kunde inte läsas.", reference);
            return Empty;
        }
    }

    private static bool IsUpstreamError(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or JsonException ||
        ex is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    public sealed record Requirements(string? Eligibility, string? Scope, string? Funding, string[] Formal, string? PublicUrl);
    private sealed record Listing(Hit[]? FindHitList);
    private sealed record Hit(string? Url, Call? UtlysningSearchFindHit);
    private sealed record Call(string? AoDiarienummer, string? Description1, string? Description2, string? Description3);
}
