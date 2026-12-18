using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.Controllers;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace FundingRadar.Tests;

public class GuestAccessTests
{
    [Fact]
    public async Task GuestAndCompanyCookiesOpenOnlyTheirOwnRoutesAndSignOutIndependently()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Guests:Enabled"] = "true" });
        builder.Services.AddControllers().AddApplicationPart(typeof(GuestController).Assembly);
        builder.Services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
        builder.Services.AddSingleton<SupabaseIdentity>();
        builder.Services.AddDbContext<AppDbContext>();
        builder.Services.AddFundingRadarAuthentication();
        builder.Services.PostConfigure<CookieAuthenticationOptions>(FundingRadarAuthentication.GuestScheme,
            options => options.Events.OnValidatePrincipal = _ => Task.CompletedTask);
        await using var app = builder.Build();
        app.UseGuestPilot();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers().RequireAuthorization();
        app.MapGet("/admin-probe", () => Results.NoContent()).RequireAuthorization("Admin");
        await app.StartAsync();

        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(app.Urls.Single()),
        };
        var cookies = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        var company = Ticket(CookieAuthenticationDefaults.AuthenticationScheme, new Claim(ClaimTypes.Role, "admin"));
        var guest = Ticket(FundingRadarAuthentication.GuestScheme, new Claim(ClaimTypes.NameIdentifier, "17"));
        var both = company + "; " + guest;

        await Expect(HttpMethod.Get, "/api/guest", HttpStatusCode.Unauthorized);
        await Expect(HttpMethod.Get, "/api/guest", HttpStatusCode.Unauthorized, company);
        await Expect(HttpMethod.Get, "/api/guest", HttpStatusCode.NoContent, guest);
        await Expect(HttpMethod.Get, "/api/guest", HttpStatusCode.NoContent, both);
        await Expect(HttpMethod.Get, "/api/guest/opportunities", HttpStatusCode.Unauthorized, company);
        await Expect(HttpMethod.Get, "/api/guest/drafts", HttpStatusCode.Unauthorized, company);
        await Expect(HttpMethod.Put, "/api/guest/drafts/1", HttpStatusCode.Unauthorized, company);
        await Expect(HttpMethod.Post, "/api/guest/drafts/1/assistant", HttpStatusCode.Unauthorized, company);
        await Expect(HttpMethod.Get, "/api/guest/opportunities/1/supplements", HttpStatusCode.Unauthorized, company);
        using (var emptyDraft = await Send(HttpMethod.Put, "/api/guest/drafts/1", guest, """{"content":" ","version":0}"""))
            Assert.Equal(HttpStatusCode.BadRequest, emptyDraft.StatusCode);
        using (var invalidText = await Send(HttpMethod.Put, "/api/guest/drafts/1", guest, """{"content":"\u0000","version":1}"""))
            Assert.Equal(HttpStatusCode.BadRequest, invalidText.StatusCode);
        await Expect(HttpMethod.Get, "/api/access", HttpStatusCode.Unauthorized);
        await Expect(HttpMethod.Get, "/api/access", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Get, "/api/access", HttpStatusCode.NoContent, company);
        await Expect(HttpMethod.Get, "/api/access", HttpStatusCode.NoContent, both);
        await Expect(HttpMethod.Get, "/admin-probe", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Get, "/admin-probe", HttpStatusCode.NoContent, both);
        await Expect(HttpMethod.Get, "/api/johnbot/opportunities", HttpStatusCode.Unauthorized, both);

        await Expect(HttpMethod.Get, "/api/company-library/1/files/1", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Get, "/api/proposal-drafts/1", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Post, "/api/proposal-drafts/1/assistant", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Get, "/api/opportunities/1/supplements", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Post, "/api/sources", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Delete, "/api/sources/1", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Post, "/api/opportunities/refresh", HttpStatusCode.Unauthorized, guest);
        await Expect(HttpMethod.Post, "/api/guest-invitations", HttpStatusCode.Unauthorized, guest);

        using var guestLogout = await Send(HttpMethod.Delete, "/api/guest", both);
        Assert.Equal(HttpStatusCode.NoContent, guestLogout.StatusCode);
        Assert.StartsWith("__Secure-FundingRadarGuest=;", Assert.Single(guestLogout.Headers.GetValues("Set-Cookie")));
        using var companyLogout = await Send(HttpMethod.Delete, "/api/access", both);
        Assert.Equal(HttpStatusCode.NoContent, companyLogout.StatusCode);
        Assert.StartsWith("__Secure-FundingRadar=;", Assert.Single(companyLogout.Headers.GetValues("Set-Cookie")));
        var guestOptions = cookies.Get(FundingRadarAuthentication.GuestScheme);
        Assert.Equal("/api/guest", guestOptions.Cookie.Path);
        Assert.Equal(CookieSecurePolicy.Always, guestOptions.Cookie.SecurePolicy);
        Assert.Equal(SameSiteMode.Strict, guestOptions.Cookie.SameSite);
        Assert.True(guestOptions.Cookie.HttpOnly);
        Assert.False(guestOptions.SlidingExpiration);

        app.Configuration["Guests:Enabled"] = "false";
        await Expect(HttpMethod.Get, "/api/guest", HttpStatusCode.NotFound, both);
        await Expect(HttpMethod.Get, "/api/guest/drafts", HttpStatusCode.NotFound, guest);
        await Expect(HttpMethod.Post, "/api/guest/auth/accept", HttpStatusCode.NotFound);
        await Expect(HttpMethod.Post, "/api/guest-invitations", HttpStatusCode.NotFound, company);
        using var companyStatus = await Send(HttpMethod.Get, "/api/access", company);
        Assert.Equal(HttpStatusCode.NoContent, companyStatus.StatusCode);
        Assert.Equal("false", Assert.Single(companyStatus.Headers.GetValues(GuestPilot.HeaderName)));

        string Ticket(string scheme, Claim claim)
        {
            var options = cookies.Get(scheme);
            var identity = new ClaimsIdentity([claim], scheme);
            var properties = new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(10) };
            return options.Cookie.Name + "=" + options.TicketDataFormat.Protect(
                new AuthenticationTicket(new ClaimsPrincipal(identity), properties, scheme));
        }

        async Task Expect(HttpMethod method, string path, HttpStatusCode status, string? cookie = null)
        {
            using var response = await Send(method, path, cookie);
            Assert.Equal(status, response.StatusCode);
        }

        async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? cookie, string body = "{}")
        {
            using var request = new HttpRequestMessage(method, path);
            if (cookie != null) request.Headers.Add("Cookie", cookie);
            if (method == HttpMethod.Post || method == HttpMethod.Put)
                request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            return await client.SendAsync(request);
        }
    }

    [Fact]
    public void ListUsesOfficialImporterRowsAndReturnsOnlyPublicFields()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var eu = EuropeanFundingImporter.TopicPath + "HORIZON-EXAMPLE";
        var vinnova = VinnovaImporter.Feed + "2026-00123";
        var rows = new[]
        {
            Call(1, VinnovaImporter.SourceName, vinnova, now.Date, dateOnly: true),
            Call(2, EuropeanFundingImporter.SourceName, eu, now.AddHours(1)),
            Call(3, EuropeanFundingImporter.SourceName, eu, now),
            Call(4, "Manuellt", eu, now.AddHours(1)),
            Call(5, VinnovaImporter.SourceName, vinnova, now.AddHours(1), "website:12"),
            Call(6, EuropeanFundingImporter.SourceName, "https://ec.europa.eu.example.org/topic-details/1", now.AddHours(1)),
            Call(7, VinnovaImporter.SourceName, "https://www.vinnova.se/intern/", now.AddHours(1)),
            Call(8, EuropeanFundingImporter.SourceName, eu.Replace("https://", "http://"), now.AddHours(1)),
        };

        var calls = GuestController.PublicCalls(rows.AsQueryable(), now).ToArray();
        Assert.Equal(new long[] { 1, 2 }, calls.Select(call => call.Id));
        using var payload = JsonDocument.Parse(JsonSerializer.Serialize(calls[0], new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(new[] { "coFundingRate", "collaborationFacts", "deadline", "deadlineDateOnly", "description",
                "eligibility", "fundingNote", "fundingRate", "grantAmount", "grantCurrency", "grantIsEstimate",
                "grantMinimum", "grantScope", "id", "opensAt", "sourceName", "sourceUrl", "title" },
            payload.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql().Options);
        var sql = GuestController.PublicCalls(db.Opportunities, now).ToQueryString();
        Assert.Contains("\"Description\"", sql);
        Assert.Contains("\"Eligibility\"", sql);
        Assert.DoesNotContain("\"MatchScore\"", sql);
        Assert.DoesNotContain("\"ReasonForMatch\"", sql);
        Assert.DoesNotContain("\"Status\"", sql);
    }

    [Fact]
    public void GuestGroundingUsesPublicFactsAndOnlyTheOwnersMaterialForThatCall()
    {
        var call = Call(10, VinnovaImporter.SourceName, VinnovaImporter.Feed + "2025-04831", DateTime.UtcNow.AddDays(1));
        var publicCall = GuestController.PublicFacts(new[] { call }.AsQueryable()).Single();
        var drafts = new[] {
            new GuestDraft { GuestId = 1, OpportunityId = 10, Content = "Own draft" },
            new GuestDraft { GuestId = 2, OpportunityId = 10, Content = "Other guest draft" },
        }.AsQueryable();
        var uploads = new[] {
            new GuestSupplement { GuestId = 1, OpportunityId = 10, FileName = "villkor.docx",
                Text = "Medfinansiering: 40 procent." },
            new GuestSupplement { GuestId = 2, OpportunityId = 10, Text = "Other guest upload" },
            new GuestSupplement { GuestId = 1, OpportunityId = 11, Text = "Different call upload" },
        }.AsQueryable();
        var draft = GuestDraftsController.OwnedDrafts(drafts, 1).Single(item => item.OpportunityId == call.Id);
        var evidence = GuestDraftsController.OwnedSupplements(uploads, 1, call.Id);
        using var facts = JsonDocument.Parse(ProposalAssistantController.GuestSnapshot(publicCall, draft, evidence).Details);
        var item = Assert.Single(facts.RootElement.GetProperty("Supplements").EnumerateArray());
        Assert.Equal("Own draft", draft.Content);
        Assert.Equal("Officiella villkor", facts.RootElement.GetProperty("Eligibility").GetString());
        Assert.Equal("villkor.docx", item.GetProperty("FileName").GetString());
        Assert.Contains("40 procent", item.GetProperty("Facts").GetRawText());
    }

    private static Opportunity Call(long id, string source, string url, DateTime deadline,
        string? reference = null, bool dateOnly = false) => new()
    {
        Id = id, Title = "Offentlig utlysning", SourceName = source, SourceUrl = url,
        Deadline = deadline, DeadlineDateOnly = dateOnly, SourceReference = reference,
        Eligibility = "Officiella villkor", MatchScore = 90, Status = "Applying",
    };
}
