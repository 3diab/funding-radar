#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Services;

public sealed class WebSearch(IConfiguration configuration, IHttpClientFactory clients,
    ProposalCallDocuments documents, IMemoryCache cache, ILogger<WebSearch> logger)
{
    internal sealed record Hit(string Title, string Url, string? Snippet, string? Text = null);
    private sealed record SearchResponse(SearchResult?[]? Results);
    private sealed record SearchResult(string? Title, string? Url, string? Content);

    internal const string FailureNote = "Webbsökningen svarade inte, svaret bygger bara på det övriga underlaget.";

    private static readonly Regex Sensitive = new(
        @"(?:https?://|www\.)\S+|\b[^\s@]+@[^\s@]+\.[^\s@]+|\b(?:\d{2})?\d{6}[-+]\d{4}\b|\b(?:api[-_ ]?key|token|password|lösenord|nyckel)\s*[:=]\s*(?:""[^""]*""|'[^']*'|\S+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string Query(string question, string title)
    {
        static string Clean(string value) => Regex.Replace(Sensitive.Replace(value, " "), @"\s+", " ").Trim();
        var call = ProposalCallDocuments.Cut(Clean(title), 80);
        var limit = call.Length == 0 ? 200 : 199 - call.Length;
        return (ProposalCallDocuments.Cut(Clean(question), limit) + " " + call).Trim();
    }

    internal async Task<(List<Hit> Hits, string? Note)> SearchAsync(string query, string question, CancellationToken token)
    {
        if (!Uri.TryCreate(configuration["WebSearch:BaseUrl"]?.Trim().TrimEnd('/'), UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0 ||
            address.Query.Length != 0 || address.Fragment.Length != 0) return ([], null);
        if (string.IsNullOrWhiteSpace(query)) return ([], FailureNote);

        var key = ("web-search", address.AbsoluteUri, query);
        if (cache.TryGetValue(key, out List<Hit>? cached) && cached is not null) return (cached, null);
        var watch = Stopwatch.StartNew();
        var hits = new List<Hit>();
        try
        {
            var seconds = int.TryParse(configuration["WebSearch:TimeoutSeconds"], out var configured)
                ? Math.Clamp(configured, 1, 30) : 8;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            using var client = clients.CreateClient("WebSearch");
            var endpoint = $"{address.AbsoluteUri.TrimEnd('/')}/search?q={Uri.EscapeDataString(query)}&format=json&language=sv-SE&safesearch=1";
            using var response = await client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) return ([], FailureNote);
            var result = await response.Content.ReadFromJsonAsync<SearchResponse>(cancellationToken: timeout.Token);
            foreach (var item in result?.Results?.Take(5) ?? [])
            {
                if (!Uri.TryCreate(item?.Url, UriKind.Absolute, out var url) || !ProposalCallDocuments.IsPublicSource(url))
                    continue;
                hits.Add(new(ProposalCallDocuments.Cut(item?.Title ?? url.Host, 300),
                    url.AbsoluteUri, item?.Content is { } snippet ? ProposalCallDocuments.Cut(snippet, 1_000) : null));
            }
            if (hits.Count == 0) return ([], FailureNote);

            var pages = await documents.ReadAsync(hits.Take(2).Select(hit => new Uri(hit.Url)).ToArray(),
                token, followRedirects: false);
            for (var index = 0; index < Math.Min(2, hits.Count); index++)
            {
                var hit = hits[index];
                var text = pages.FirstOrDefault(page => page.Url == hit.Url)?.Text;
                if (text is not null) hits[index] = hit with { Text = ProposalCallDocuments.Excerpt(text, question, 2_500) };
            }
        }
        catch (Exception problem) when (problem is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            // A page timeout after the search still leaves the search engine's snippets.
            if (hits.Count == 0) return ([], FailureNote);
        }
        finally
        {
            logger.LogInformation("Webbsökning gav {Count} träffar på {ElapsedMs} ms.", hits.Count, watch.ElapsedMilliseconds);
        }

        cache.Set(key, hits, TimeSpan.FromMinutes(10));
        return (hits, null);
    }
}
