#nullable enable

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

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
    private static readonly JsonWebTokenHandler Tokens = new();
    private readonly SemaphoreSlim keyLock = new(1, 1);
    private (IReadOnlyList<SecurityKey> Keys, DateTimeOffset Cached)? keyCache;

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

    /// <summary>Verifies a Supabase access token by signature, issuer and audience. Returns null when invalid.</summary>
    internal async Task<Identity?> VerifyAsync(string accessToken, CancellationToken token)
    {
        var (url, _) = Settings();
        if (url is null) return null;
        try
        {
            var keys = await KeysAsync(url, token);
            var result = await Tokens.ValidateTokenAsync(accessToken, new TokenValidationParameters
            {
                IssuerSigningKeys = keys,
                ValidIssuer = $"{url}/auth/v1",
                ValidAudience = "authenticated",
                RequireSignedTokens = true,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ClockSkew = TimeSpan.FromMinutes(1),
            });
            if (!result.IsValid) return null;
            var jwt = result.SecurityToken as JsonWebToken;
            if (jwt is null) return null;
            string? email = null;
            string? name = null;
            foreach (var claim in jwt.Claims)
            {
                if (claim.Type == "email") email = claim.Value;
                else if (claim.Type is "full_name" or "name") name ??= claim.Value;
            }
            if (string.IsNullOrWhiteSpace(email)) return null;
            if (string.IsNullOrWhiteSpace(name)) name = email.Split('@')[0];
            return new Identity(email, name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Supabase token verification failed.");
            return null;
        }
    }

    private async Task<IReadOnlyList<SecurityKey>> KeysAsync(string url, CancellationToken token)
    {
        var cached = keyCache;
        if (cached is { } entry && entry.Cached > DateTimeOffset.UtcNow) return entry.Keys;
        await keyLock.WaitAsync(token);
        try
        {
            if (keyCache is { } fresh && fresh.Cached > DateTimeOffset.UtcNow) return fresh.Keys;
            using var response = await Http.GetAsync($"{url}/auth/v1/.well-known/jwks.json", token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var keys = new List<SecurityKey>();
            foreach (var jwk in json.RootElement.GetProperty("keys").EnumerateArray())
            {
                if (jwk.GetProperty("kty").GetString() != "RSA") continue;
                var modulus = FromBase64Url(jwk.GetProperty("n").GetString() ?? string.Empty);
                var exponent = FromBase64Url(jwk.GetProperty("e").GetString() ?? string.Empty);
                keys.Add(new RsaSecurityKey(new RSAParameters { Modulus = modulus, Exponent = exponent }));
            }
            if (keys.Count == 0) throw new InvalidOperationException("The identity provider exposed no signing keys.");
            keyCache = (keys, DateTimeOffset.UtcNow.AddHours(1));
            return keys;
        }
        finally
        {
            keyLock.Release();
        }
    }

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
            case 1: throw new FormatException("Invalid Base64Url length.");
        }
        return Convert.FromBase64String(padded);
    }
}