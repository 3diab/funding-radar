using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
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
using Npgsql;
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
        await using var testDatabase = await GuestTestDatabase.CreateAsync(
            Environment.GetEnvironmentVariable("FUNDINGRADAR_EVAL_DB")!);
        var connection = testDatabase.ConnectionString;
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
            ["Guests:Enabled"] = "true",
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
        app.UseGuestPilot();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapControllers().RequireAuthorization();
        await using var fixture = app.Services.CreateAsyncScope();
        var db = fixture.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
        await GuestAccounts.EnsureAsync(db);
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

        {
            using (await Send(HttpMethod.Post, "/api/guest/auth/login", HttpStatusCode.Unauthorized, new { email, password })) { }
            mail.Failure = new SmtpException(SmtpStatusCode.MailboxUnavailable);
            await Invite(HttpStatusCode.BadGateway);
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

            mail.Failure = new OperationCanceledException();
            await Invite(HttpStatusCode.BadGateway);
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
            await CheckDrafts(initialCookie);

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
            var recoveryPath = $"/api/guest-invitations/accounts/{registered.Id}/recover";
            using (await Send(HttpMethod.Post, recoveryPath,
                HttpStatusCode.BadRequest, new { identityVerified = false }, adminCookie)) { }
            using (await Send(HttpMethod.Post, recoveryPath,
                HttpStatusCode.TooManyRequests, new { identityVerified = true }, adminCookie)) { }
            now.Advance(TimeSpan.FromHours(1));
            using (await Send(HttpMethod.Post, recoveryPath,
                HttpStatusCode.NoContent, new { identityVerified = true }, adminCookie)) { }
            var recovery = await Accept(NextToken());
            using var recovered = await Enroll(recovery, newPassword);
            Assert.Equal(HttpStatusCode.NoContent, recovered.StatusCode);
            using (await Send(HttpMethod.Get, "/api/guest", HttpStatusCode.NoContent, cookie: GuestCookie(recovered))) { }
            builder.Configuration["Guests:Enabled"] = "false";
            using (await Send(HttpMethod.Get, "/api/guest", HttpStatusCode.NotFound, cookie: GuestCookie(recovered))) { }
            using (await Send(HttpMethod.Post, "/api/guest-invitations", HttpStatusCode.NotFound, new { email }, company)) { }
            builder.Configuration["Guests:Enabled"] = "true";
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

        async Task Invite(HttpStatusCode expected = HttpStatusCode.NoContent)
        {
            using var response = await Send(HttpMethod.Post, "/api/guest-invitations", expected,
                new { email = " " + email.ToUpperInvariant() + " " }, company);
        }

        async Task CheckDrafts(string firstGuest)
        {
            using (await Send(HttpMethod.Post, "/api/guest-invitations", HttpStatusCode.NoContent, new { email = other }, company)) { }
            using var enrolled = await Enroll(await Accept(NextToken()), password);
            Assert.Equal(HttpStatusCode.NoContent, enrolled.StatusCode);
            var otherGuest = GuestCookie(enrolled);
            var call = new Opportunity
            {
                SourceName = VinnovaImporter.SourceName, SourceUrl = VinnovaImporter.Feed + "2027-00123",
                Title = "Öppen utlysning", Deadline = now.GetUtcNow().UtcDateTime.AddDays(1),
                Description = "Fält utanför den publika projektionen",
            };
            var manual = new Opportunity { SourceName = "Manuellt", SourceUrl = call.SourceUrl, Title = "Intern utlysning" };
            var closing = new Opportunity { SourceName = call.SourceName, SourceUrl = VinnovaImporter.Feed + "2027-00124",
                Title = "Utlysning som stänger", Deadline = call.Deadline };
            db.Opportunities.AddRange(call, manual, closing);
            await db.SaveChangesAsync();
            db.ProposalDrafts.Add(new ProposalDraft
            {
                OpportunityId = call.Id, Title = call.Title, SourceName = call.SourceName,
                Content = "Gemensamt företagsutkast", Version = 1, NotesVersion = Guid.NewGuid(),
                UpdatedAt = now.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();

            var path = $"/api/guest/drafts/{call.Id}";
            var companyPath = $"/api/proposal-drafts/{call.Id}";
            var firstBody = new { content = "Första gästens förslag", version = 0 };
            using var firstSave = await Send(HttpMethod.Put, path, HttpStatusCode.OK, firstBody, firstGuest);
            Assert.Equal(1, (await firstSave.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32());
            using (await Send(HttpMethod.Get, path, HttpStatusCode.NotFound, cookie: otherGuest)) { }
            using (await Send(HttpMethod.Put, path, HttpStatusCode.NotFound, new { content = "Gissat id", version = 1 }, otherGuest)) { }
            using (await Send(HttpMethod.Put, path, HttpStatusCode.OK, new { content = "Andra gästens förslag", version = 0 }, otherGuest)) { }
            var guestId = await db.GuestAccounts.Where(item => item.Email == email).Select(item => item.Id).SingleAsync();
            var otherId = await db.GuestAccounts.Where(item => item.Email == other).Select(item => item.Id).SingleAsync();
            db.GuestSupplements.AddRange(
                new GuestSupplement { GuestId = guestId, OpportunityId = call.Id, Text = "Första gästens underlag" },
                new GuestSupplement { GuestId = otherId, OpportunityId = call.Id, Text = "Andra gästens underlag" });
            db.OpportunitySupplements.Add(new OpportunitySupplement { OpportunityId = call.Id, Text = "Företagets underlag" });
            await db.SaveChangesAsync();
            var supplementsPath = $"/api/guest/opportunities/{call.Id}/supplements";
            using (var evidence = await Send(HttpMethod.Get, supplementsPath, HttpStatusCode.OK, cookie: firstGuest))
            {
                var row = Assert.Single((await evidence.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
                Assert.Equal("Första gästens underlag", row.GetProperty("text").GetString());
            }
            await db.OpportunitySupplements.Where(item => item.OpportunityId == call.Id).ExecuteDeleteAsync();
            using (await Send(HttpMethod.Put, path, HttpStatusCode.Conflict, firstBody, firstGuest)) { }
            using (await Send(HttpMethod.Put, path, HttpStatusCode.OK, new { content = "Första gästens ändring", version = 1 }, firstGuest)) { }
            using (await Send(HttpMethod.Put, path, HttpStatusCode.Conflict, new { content = "Gammal flik", version = 1 }, firstGuest)) { }
            using (await Send(HttpMethod.Put, $"/api/guest/drafts/{manual.Id}", HttpStatusCode.NotFound, firstBody, firstGuest)) { }
            using (await Send(HttpMethod.Get, companyPath, HttpStatusCode.Unauthorized, cookie: firstGuest)) { }
            using (await Send(HttpMethod.Get, companyPath + "/notes", HttpStatusCode.Unauthorized, cookie: firstGuest)) { }
            using (await Send(HttpMethod.Post, companyPath + "/assistant", HttpStatusCode.Unauthorized, new { }, firstGuest)) { }
            using (await Send(HttpMethod.Post, "/api/sources", HttpStatusCode.Unauthorized,
                new { url = "https://example.org" }, firstGuest)) { }
            using (await Send(HttpMethod.Put, companyPath, HttpStatusCode.OK,
                new { content = "Uppdaterat företagsutkast", version = 1 }, company)) { }

            await db.Opportunities.Where(item => item.Id == closing.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Deadline, now.GetUtcNow().UtcDateTime.AddSeconds(-1)));
            using (await Send(HttpMethod.Put, $"/api/guest/drafts/{closing.Id}", HttpStatusCode.NotFound, firstBody, firstGuest)) { }
            await db.Opportunities.Where(item => item.Id == call.Id).ExecuteDeleteAsync();
            using var first = await Send(HttpMethod.Get, path, HttpStatusCode.OK, cookie: firstGuest);
            var draft = await first.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(call.Title, draft.GetProperty("title").GetString());
            Assert.Equal(call.SourceName, draft.GetProperty("sourceName").GetString());
            Assert.Equal(call.SourceUrl, draft.GetProperty("sourceUrl").GetString());
            Assert.Equal("Första gästens ändring", draft.GetProperty("content").GetString());
            using (await Send(HttpMethod.Put, path, HttpStatusCode.OK, new { content = "Ändrat efter stängning", version = 2 }, firstGuest)) { }
            using var second = await Send(HttpMethod.Get, path, HttpStatusCode.OK, cookie: otherGuest);
            Assert.Equal("Andra gästens förslag",
                (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("content").GetString());
            using var list = await Send(HttpMethod.Get, "/api/guest/drafts", HttpStatusCode.OK, cookie: firstGuest);
            var item = Assert.Single((await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
            Assert.Equal(call.Id, item.GetProperty("opportunityId").GetInt64());
            Assert.False(item.TryGetProperty("content", out _));
            using var shared = await Send(HttpMethod.Get, companyPath, HttpStatusCode.OK, cookie: company);
            Assert.Equal("Uppdaterat företagsutkast",
                (await shared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("content").GetString());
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
            // The test host uses this clock for cookies and advances it across invitation expiry.
            var properties = new AuthenticationProperties { ExpiresUtc = now.GetUtcNow().AddDays(7) };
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
        internal Exception? Failure { get; set; }
        internal override Task SendGuestInvitationAsync(string recipient, Uri link, bool recovery, CancellationToken token)
        {
            Links.Enqueue(link);
            if (Failure is { } failure)
            {
                Failure = null;
                return Task.FromException(failure);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class GuestTestDatabase(NpgsqlConnection admin, string name, string connectionString) : IAsyncDisposable
    {
        internal string ConnectionString { get; } = connectionString;

        internal static async Task<GuestTestDatabase> CreateAsync(string connectionString)
        {
            var name = "guest_eval_" + Guid.NewGuid().ToString("N");
            var admin = new NpgsqlConnection(connectionString);
            try
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
                await create.ExecuteNonQueryAsync();
                var test = new NpgsqlConnectionStringBuilder(connectionString) { Database = name, Pooling = false };
                return new GuestTestDatabase(admin, name, test.ConnectionString);
            }
            catch
            {
                await admin.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = admin;
            await using var drop = new NpgsqlCommand($"DROP DATABASE {name}", connection);
            await drop.ExecuteNonQueryAsync();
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
