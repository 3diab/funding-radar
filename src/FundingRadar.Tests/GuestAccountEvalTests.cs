using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.Controllers;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FundingRadar.Tests;

public class GuestAccountEvalTests
{
    [Theory]
    [InlineData("  Guest@EXAMPLE.ORG ", "guest@example.org")]
    [InlineData("Guest <guest@example.org>", null)]
    [InlineData("guest@example.org\r\nnext@example.org", null)]
    public void NormalizesOnlyMailboxAddresses(string input, string? expected) =>
        Assert.Equal(expected, GuestAccounts.NormalizeEmail(input));

    [Theory]
    [InlineData("https://funding.example.org")]
    [InlineData("https://funding.example.org/")]
    public void InviteOriginAcceptsCanonicalHttps(string input) =>
        Assert.NotNull(GuestInvitationsController.PublicOrigin(input));

    [Theory]
    [InlineData("http://funding.example.org")]
    [InlineData("https://someone@funding.example.org/")]
    [InlineData("https://funding.example.org/path?query#fragment")]
    public void InviteOriginRejectsOtherUrls(string input) =>
        Assert.Null(GuestInvitationsController.PublicOrigin(input));

    [Fact]
    public void ChallengeExpiryAndAttemptLimitAreExclusive()
    {
        var now = DateTime.UtcNow;
        var entry = new GuestChallenge { ExpiresAt = now.AddSeconds(1) };
        Assert.True(GuestAccounts.IsLive(entry, now));
        Assert.False(GuestAccounts.IsLive(entry, entry.ExpiresAt));
        entry.Attempts = GuestAccounts.MaxCodeAttempts;
        Assert.False(GuestAccounts.IsLive(entry, now));
        entry.Attempts = 0;
        entry.UsedAt = now;
        Assert.False(GuestAccounts.IsLive(entry, now));
        var first = GuestAccounts.NewToken();
        Assert.Equal(43, first.Length);
        Assert.NotEqual(GuestAccounts.Hash(first), GuestAccounts.Hash(GuestAccounts.NewToken()));
    }

    [GuestPostgresFact]
    public async Task InviteEnrollSignInRevokeAndRecoverThroughPostgres()
    {
        var connection = Environment.GetEnvironmentVariable("FUNDINGRADAR_EVAL_DB")!;
        var tag = Guid.NewGuid().ToString("N");
        var email = tag + "@example.org";
        var inviter = "inviter-" + tag + "@example.org";
        var admin = "admin-" + tag + "@example.org";
        var other = "other-" + tag + "@example.org";
        var now = new TestClock(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Guests:PublicOrigin"] = "https://funding.example.org",
            ["Smtp:Host"] = "mail.example.org",
            ["Smtp:From"] = "funding@example.org",
            ["Smtp:Port"] = "587",
        });
        var mail = new CapturedMail(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(GuestAccessController).Assembly);
        builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connection));
        builder.Services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
        builder.Services.AddSingleton(services => new GuestSecrets(services.GetRequiredService<IDataProtectionProvider>()));
        builder.Services.AddSingleton<TimeProvider>(now);
        builder.Services.AddSingleton<DigestMail>(mail);
        builder.Services.AddScoped<GuestAccounts>();
        builder.Services.AddScoped<IPasswordHasher<GuestAccount>, PasswordHasher<GuestAccount>>();
        builder.Services.AddFundingRadarAuthentication();
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("guest-auth", limiter =>
        {
            limiter.PermitLimit = 100;
            limiter.Window = TimeSpan.FromMinutes(1);
        }));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapControllers().RequireAuthorization();
        await using var fixture = app.Services.CreateAsyncScope();
        var db = fixture.ServiceProvider.GetRequiredService<AppDbContext>();
        await GuestAccounts.EnsureAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "AppUsers" (
                "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Email" text NOT NULL UNIQUE, "Name" text NOT NULL, "TotpSecret" text, "TotpEnabled" boolean NOT NULL,
                "CreatedAt" timestamptz NOT NULL, "LastLoginAt" timestamptz NOT NULL
            );
            CREATE TABLE IF NOT EXISTS "AuditLogs" (
                "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "At" timestamptz NOT NULL, "Email" text NOT NULL, "Action" text NOT NULL, "Detail" text NOT NULL
            );
            """);
        foreach (var address in new[] { inviter, admin, other, email })
            db.AppUsers.Add(new AppUser { Email = address, CreatedAt = now.GetUtcNow().UtcDateTime,
                LastLoginAt = now.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync();
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        { BaseAddress = new Uri(app.Urls.Single()) };
        var company = CompanyCookie(inviter);
        var adminCookie = CompanyCookie(admin, true);
        var otherCookie = CompanyCookie(other);
        const string password = "test guest passphrase 43";
        const string newPassword = "recovered guest passphrase 52";

        try
        {
            using (await Send(HttpMethod.Post, "/api/guest/auth/login", HttpStatusCode.Unauthorized, new { email, password })) { }
            await Invite();
            var staleLink = NextToken();
            now.Advance(TimeSpan.FromHours(49));
            using (await Send(HttpMethod.Post, "/api/guest/auth/accept", HttpStatusCode.BadRequest, new { token = staleLink })) { }

            await Invite();
            var cancelledLink = NextToken();
            var cancelledId = await db.GuestChallenges.Where(item => item.TokenHash == GuestAccounts.Hash(cancelledLink))
                .Select(item => item.Id).SingleAsync();
            using (await Send(HttpMethod.Delete, $"/api/guest-invitations/{cancelledId}", HttpStatusCode.NotFound, cookie: otherCookie)) { }
            using (await Send(HttpMethod.Delete, $"/api/guest-invitations/{cancelledId}", HttpStatusCode.NoContent, cookie: company)) { }
            using (await Send(HttpMethod.Post, "/api/guest/auth/accept", HttpStatusCode.BadRequest, new { token = cancelledLink })) { }

            await Invite();
            await Invite();
            var firstLink = NextToken();
            var secondLink = NextToken();
            var first = await Accept(firstLink);
            var second = await Accept(secondLink);
            using (await Send(HttpMethod.Get, "/api/guest/auth/accept", HttpStatusCode.MethodNotAllowed)) { }
            using (await Send(HttpMethod.Post, "/api/guest/auth/accept", HttpStatusCode.BadRequest, new { token = firstLink })) { }
            using (var wrong = await Send(HttpMethod.Post, "/api/guest/auth/enroll", HttpStatusCode.Unauthorized,
                new { token = first.Token, password, code = "bad" }))
                Assert.False(wrong.Headers.Contains("Set-Cookie"));

            var replies = await Task.WhenAll(Enroll(first, password), Enroll(second, password));
            Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.BadRequest }, replies.Select(item => item.StatusCode).OrderBy(status => status));
            var enrolled = replies.Single(item => item.StatusCode == HttpStatusCode.NoContent);
            var initialCookie = GuestCookie(enrolled);
            var secret = ReferenceEquals(enrolled, replies[0]) ? first.Secret : second.Secret;
            foreach (var reply in replies) reply.Dispose();
            var registered = await db.GuestAccounts.AsNoTracking().SingleAsync(item => item.Email == email);
            Assert.NotEqual(password, registered.PasswordHash);
            Assert.NotEqual(secret, registered.ProtectedTotp);
            Assert.True(await db.AppUsers.AnyAsync(user => user.Email == email));
            using (await Send(HttpMethod.Get, "/api/guest", HttpStatusCode.NoContent, cookie: initialCookie)) { }
            using (await Send(HttpMethod.Post, "/api/guest-invitations", HttpStatusCode.Unauthorized,
                new { email }, initialCookie)) { }

            var loginOne = await Login(password);
            var loginTwo = await Login(password);
            using (var noCode = await Send(HttpMethod.Post, "/api/guest/auth/totp", HttpStatusCode.Unauthorized,
                new { token = loginOne }))
                Assert.False(noCode.Headers.Contains("Set-Cookie"));
            using (await Send(HttpMethod.Post, "/api/guest/auth/totp", HttpStatusCode.Unauthorized,
                new { token = loginOne, code = Code(secret, now.GetUtcNow()) })) { }
            now.Advance(TimeSpan.FromSeconds(60));
            var code = Code(secret, now.GetUtcNow());
            using var signedIn = await Send(HttpMethod.Post, "/api/guest/auth/totp", HttpStatusCode.NoContent,
                new { token = loginOne, code });
            var loginCookie = GuestCookie(signedIn);
            using (await Send(HttpMethod.Post, "/api/guest/auth/totp", HttpStatusCode.Unauthorized,
                new { token = loginTwo, code })) { }
            using (await Send(HttpMethod.Delete, $"/api/guest-invitations/accounts/{registered.Id}",
                HttpStatusCode.NoContent, cookie: company)) { }
            using (await Send(HttpMethod.Get, "/api/guest", HttpStatusCode.Unauthorized, cookie: loginCookie)) { }
            using (await Send(HttpMethod.Post, $"/api/guest-invitations/accounts/{registered.Id}/recover",
                HttpStatusCode.BadRequest, new { identityVerified = false }, adminCookie)) { }
            using (await Send(HttpMethod.Post, $"/api/guest-invitations/accounts/{registered.Id}/recover",
                HttpStatusCode.NoContent, new { identityVerified = true }, adminCookie)) { }
            var recovery = await Accept(NextToken());
            using var recovered = await Enroll(recovery, newPassword);
            Assert.Equal(HttpStatusCode.NoContent, recovered.StatusCode);
            using (await Send(HttpMethod.Get, "/api/guest", HttpStatusCode.NoContent, cookie: GuestCookie(recovered))) { }
            using (await Send(HttpMethod.Get, "/api/guest", HttpStatusCode.Unauthorized, cookie: initialCookie)) { }
            using (await Send(HttpMethod.Post, "/api/guest/auth/login", HttpStatusCode.Unauthorized, new { email, password })) { }
            Assert.Equal(registered.Id, await db.GuestAccounts.Where(item => item.Email == email).Select(item => item.Id).SingleAsync());
            var audit = await db.AuditLogs.Where(item => item.Email == email || item.Email == inviter || item.Email == admin)
                .Select(item => item.Action).ToListAsync();
            Assert.Contains("GuestInvitationCancelled", audit);
            Assert.Contains("GuestRevoked", audit);
            Assert.Contains("GuestRecoveryStarted", audit);
            Assert.Contains("GuestRecoveryCompleted", audit);
        }
        finally
        {
            await db.GuestChallenges.Where(item => item.Email == email).ExecuteDeleteAsync();
            await db.GuestAccounts.Where(item => item.Email == email).ExecuteDeleteAsync();
            await db.AuditLogs.Where(item => item.Email == email || item.Email == inviter || item.Email == admin).ExecuteDeleteAsync();
            await db.AppUsers.Where(item => item.Email == email || item.Email == inviter || item.Email == admin || item.Email == other).ExecuteDeleteAsync();
        }

        async Task Invite()
        {
            using var response = await Send(HttpMethod.Post, "/api/guest-invitations", HttpStatusCode.NoContent,
                new { email = " " + email.ToUpperInvariant() + " " }, company);
        }

        string NextToken()
        {
            Assert.True(mail.Links.TryDequeue(out var link));
            return link!.Fragment[1..];
        }

        async Task<Enrollment> Accept(string token)
        {
            using var response = await Send(HttpMethod.Post, "/api/guest/auth/accept", HttpStatusCode.OK, new { token });
            Assert.False(response.Headers.Contains("Set-Cookie"));
            return (await response.Content.ReadFromJsonAsync<Enrollment>())!;
        }

        Task<HttpResponseMessage> Enroll(Enrollment item, string value) =>
            Send(HttpMethod.Post, "/api/guest/auth/enroll", null,
                new { token = item.Token, password = value, code = Code(item.Secret, now.GetUtcNow()) });

        async Task<string> Login(string value)
        {
            using var response = await Send(HttpMethod.Post, "/api/guest/auth/login", HttpStatusCode.OK, new { email, password = value });
            Assert.False(response.Headers.Contains("Set-Cookie"));
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        }

        async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpStatusCode? expected,
            object? body = null, string? cookie = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body != null) request.Content = JsonContent.Create(body);
            if (cookie != null) request.Headers.Add("Cookie", cookie);
            var response = await client.SendAsync(request);
            if (expected != null) Assert.Equal(expected, response.StatusCode);
            return response;
        }

        string CompanyCookie(string address, bool isAdmin = false)
        {
            var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
            var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Email, address)], scheme);
            if (isAdmin) identity.AddClaim(new Claim(ClaimTypes.Role, "admin"));
            var properties = new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(10) };
            return options.Cookie.Name + "=" + options.TicketDataFormat.Protect(
                new AuthenticationTicket(new ClaimsPrincipal(identity), properties, scheme));
        }
    }

    private static string GuestCookie(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0];

    private static string Code(string secret, DateTimeOffset now)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var key = new List<byte>();
        var bits = 0;
        var buffer = 0;
        foreach (var ch in secret)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(ch);
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            key.Add((byte)(buffer >> bits));
        }
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, now.ToUnixTimeSeconds() / 30);
        var hash = HMACSHA1.HashData(key.ToArray(), counter);
        var value = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15, 4)) & int.MaxValue;
        return (value % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private sealed record Enrollment(string Token, string Secret);

    private sealed class CapturedMail(IConfiguration configuration) : DigestMail(configuration)
    {
        internal ConcurrentQueue<Uri> Links { get; } = new();
        internal override Task SendGuestInvitationAsync(string recipient, Uri link, bool recovery, CancellationToken token)
        {
            Links.Enqueue(link);
            return Task.CompletedTask;
        }
    }

    private sealed class TestClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        internal void Advance(TimeSpan amount) => utcNow += amount;
    }
}

public sealed class GuestPostgresFactAttribute : FactAttribute
{
    public GuestPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FUNDINGRADAR_EVAL_DB")))
            Skip = "PostgreSQL integration database is unavailable.";
    }
}
