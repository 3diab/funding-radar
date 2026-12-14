#nullable enable

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Services;

/// <summary>
/// Logs people in against the same Supabase Auth project as Projektplanering (PVT),
/// so both sites share one list of users and one password hash. FundingRadar never
/// stores or sees the password: the browser-less login happens here, and the access
/// token Supabase returns is verified against the project's public JWKS keys.
/// </summary>
public sealed class SupabaseIdentity(IConfiguration configuration, ILogger<SupabaseIdentity> logger)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    internal sealed record Identity(string Email, string Name);
    internal sealed record Login(string? AccessToken, string? Email, string? Name, string? Error);

    internal (string? Url, string? Key) Settings()
    {
        var url = configuration["PVT_SUPABASE_URL"]?.Trim().TrimEnd('/');
        var key = configuration["PVT_SUPABASE_ANON_KEY"]?.Trim();
        return (string.IsNullOrEmpty(url) ? null : url, string.IsNullOrEmpty(key) ? null : key);
    }

    internal async Task<Login> LoginAsync(string email, string password, CancellationToken token)
    {
        var (url, key) = Settings();
        if (url is null || key is null) return new Login(null, null, null, "not-configured");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{url}/auth/v1/token?grant_type=password")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { email, password }), Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("apikey", key);
            using var response = await Http.SendAsync(request, token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode) return new Login(null, null, null, "credentials");
            using var json = JsonDocument.Parse(body);
            var accessToken = json.RootElement.TryGetProperty("access_token", out var value) ? value.GetString() : null;
            if (string.IsNullOrWhiteSpace(accessToken)) return new Login(null, null, null, "credentials");
            var profile = json.RootElement.TryGetProperty("user", out var user) ? user : default;
            var metadata = profile.ValueKind == JsonValueKind.Object &&
                profile.TryGetProperty("user_metadata", out var meta) ? meta : profile;
            var mail = profile.ValueKind == JsonValueKind.Object &&
                profile.TryGetProperty("email", out var value2) ? value2.GetString() : null;
            string? name = null;
            if (metadata.ValueKind == JsonValueKind.Object)
                foreach (var field in new[] { "full_name", "name", "display_name" })
                    if (metadata.TryGetProperty(field, out var value3) && value3.GetString() is { Length: > 0 } text)
                    {
                        name = text;
                        break;
                    }
            return new Login(accessToken, string.IsNullOrWhiteSpace(mail) ? email : mail, name, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Supabase login could not reach the identity provider.");
            return new Login(null, null, null, "unreachable");
        }
    }

    /// <summary>
    /// Verifies a Supabase access token by asking the identity provider itself (the same call
    /// supabase-js makes), which also returns the person's email and display name. Self-hosted
    /// GoTrue signs with a shared secret, so there are no public keys to check against locally.
    /// </summary>
    internal async Task<Identity?> VerifyAsync(string accessToken, CancellationToken token)
    {
        var (url, key) = Settings();
        if (url is null || key is null || string.IsNullOrWhiteSpace(accessToken)) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{url}/auth/v1/user");
            request.Headers.Add("apikey", key);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var email = json.RootElement.TryGetProperty("email", out var value) ? value.GetString() : null;
            if (string.IsNullOrWhiteSpace(email)) return null;
            string? name = null;
            var metadata = json.RootElement.TryGetProperty("user_metadata", out var meta) ? meta : json.RootElement;
            if (metadata.ValueKind == JsonValueKind.Object)
                foreach (var field in new[] { "full_name", "name", "display_name" })
                    if (metadata.TryGetProperty(field, out var field2) && field2.GetString() is { Length: > 0 } text)
                    {
                        name = text;
                        break;
                    }
            return new Identity(email, name ?? email.Split('@')[0]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Supabase token verification failed.");
            return null;
        }
    }
}