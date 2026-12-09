#nullable enable

using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace FundingRadar.Api.Services;

public sealed class ProposalEmbeddings(IConfiguration configuration, IHttpClientFactory clients)
{
    internal Settings? GetSettings()
    {
        var baseUrl = configuration["ProposalEmbeddings:BaseUrl"];
        var key = configuration["ProposalEmbeddings:ApiKey"];
        var model = configuration["ProposalEmbeddings:Model"] ?? "bge-m3";
        if (string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate(baseUrl.TrimEnd('/') + "/embeddings", UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(endpoint.UserInfo))
            return null;

        return new Settings(endpoint, key, model);
    }

    internal async Task<float[][]?> EmbedAsync(Settings settings, string[] input, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint);
        if (!string.IsNullOrWhiteSpace(settings.Key))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Key);
        request.Content = JsonContent.Create(new { model = settings.Model, input });

        try
        {
            using var client = clients.CreateClient("ProposalEmbeddings");
            using var response = await client.SendAsync(request, token);
            if (!response.IsSuccessStatusCode) return null;
            var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(cancellationToken: token);
            if (result?.Data?.Length != input.Length) return null;

            var vectors = new float[input.Length][];
            foreach (var item in result.Data)
            {
                if (item?.Index is not int index || index < 0 || index >= input.Length ||
                    vectors[index] is not null || item.Embedding is not { Length: > 0 and <= 16_000 } vector ||
                    !vector.All(float.IsFinite) || !vector.Any(value => value != 0))
                    return null;
                vectors[index] = vector;
            }
            return vectors;
        }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
        catch (System.IO.IOException) { return null; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    internal sealed record Settings(Uri Endpoint, string? Key, string Model)
    {
        public string IndexKey(int dimensions) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"1\n{Endpoint}\n{Model}\n{dimensions}")));
    }

    private sealed record EmbeddingResponse(EmbeddingItem?[]? Data);
    private sealed record EmbeddingItem(int? Index, float[]? Embedding);
}
