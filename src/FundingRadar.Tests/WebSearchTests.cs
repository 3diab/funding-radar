using System.Net;
using System.Net.Http.Json;
using System.Text;
using FundingRadar.Api.Controllers;
using FundingRadar.Api.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FundingRadar.Tests;

public class WebSearchTests
{
    [Theory]
    [InlineData(8L, true)]
    [InlineData(null, false)]
    public async Task GuestOrOptedOutRequestDoesNotCreateWebMaterial(long? guestId, bool optIn)
    {
        using var fixture = new Fixture();
        var (material, note) = await fixture.Controller.GetWebMaterialAsync(
            new("Vinnova", null, null, WebSearch: optIn), guestId, "Utlysning", default);
        Assert.Null(material);
        Assert.Null(note);
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task OptedInRequestUsesPrivateInputBoundaryAndCachesItsWebMaterial()
    {
        using var fixture = new Fixture((name, _) => name == "WebSearch"
            ? Json(Enumerable.Range(1, 6).Select(i => new {
                title = $"Källa {i}", url = $"https://public.example.org/{i}", content = $"Utdrag {i}"
            }))
            : new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("<main><p>Offentlig sidtext</p></main>", Encoding.UTF8, "text/html")
            });
        var request = new ProposalAssistantController.AssistantRequest(
            "Nya utlysningar? Kontakta me@example.org. token=private-value",
            "privat-utkast", "internt-underlag",
            [new("tidigare-fråga", "tidigare-svar")],
            Attachments: [new("bilaga.docx", "privat-bilaga", false)], WebSearch: true);
        var (material, note) = await fixture.Controller.GetWebMaterialAsync(request, null, "FoU i Sverige", default);

        Assert.Null(note);
        Assert.NotNull(material);
        Assert.Equal(5, material.Count);
        Assert.All(material.Take(2), hit => Assert.Equal("Offentlig sidtext", hit.Text));
        Assert.All(material.Skip(2), hit => Assert.Null(hit.Text));
        Assert.Equal("Utdrag 1", material[0].Snippet);
        var search = Assert.Single(fixture.Requests.Where(item => item.Name == "WebSearch"));
        Assert.Equal("/search", search.Url.AbsolutePath);
        var query = QueryHelpers.ParseQuery(search.Url.Query);
        Assert.Equal("Nya utlysningar? Kontakta FoU i Sverige", query["q"].ToString());
        Assert.Equal("sv-SE", query["language"].ToString());
        Assert.Equal("1", query["safesearch"].ToString());
        Assert.Equal("json", query["format"].ToString());
        var longQuery = WebSearch.Query(new string('x', 300), "FoU");
        Assert.Equal(200, longQuery.Length);
        Assert.EndsWith(" FoU", longQuery);

        var (cached, cachedNote) = await fixture.Controller.GetWebMaterialAsync(request, null, "FoU i Sverige", default);
        Assert.Same(material, cached);
        Assert.Null(cachedNote);
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData("error")]
    [InlineData("timeout")]
    [InlineData("json")]
    [InlineData("empty")]
    public async Task SearchProblemsLeaveOnlyAFallbackNote(string problem)
    {
        using var fixture = new Fixture((_, _) => problem switch
        {
            "error" => new HttpResponseMessage(HttpStatusCode.BadGateway),
            "timeout" => throw new TaskCanceledException(),
            "json" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") },
            _ => Json(Array.Empty<object>()),
        });
        var (material, note) = await fixture.Controller.GetWebMaterialAsync(
            new("Vinnova", null, null, WebSearch: true), null, "Utlysning", default);
        Assert.Null(material);
        Assert.Equal(WebSearch.FailureNote, note);
        Assert.Equal("WebSearch", Assert.Single(fixture.Requests).Name);
    }

    [Fact]
    public async Task UnsafeResultsAndRedirectTargetsAreNotRead()
    {
        using var fixture = new Fixture((name, _) => name == "WebSearch"
            ? Json(new[] { "ftp://public.example.org", "https://visitor@public.example.org",
                "http://127.0.0.1/", "http://10.1.2.3/", "https://public.example.org/redirect",
                "https://public.example.org/sixth" }.Select(url => new { title = "Källa", url, content = "Sökutdrag" }))
            : new HttpResponseMessage(HttpStatusCode.Found) {
                Headers = { Location = new Uri("https://public.example.org/destination") }
            });
        var (material, note) = await fixture.Controller.GetWebMaterialAsync(
            new("Vinnova", null, null, WebSearch: true), null, "Utlysning", default);
        Assert.Null(note);
        var hit = Assert.Single(material!);
        Assert.Equal("Sökutdrag", hit.Snippet);
        Assert.Null(hit.Text);
        var page = Assert.Single(fixture.Requests.Where(item => item.Name == "ProposalCallDocuments"));
        Assert.Equal("/redirect", page.Url.AbsolutePath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("file:///search")]
    [InlineData("https://visitor@search.example.org")]
    public async Task UnconfiguredOrInvalidBaseAddressLeavesWebSearchOff(string address)
    {
        using var fixture = new Fixture(address: address);
        var (material, note) = await fixture.Controller.GetWebMaterialAsync(
            new("Vinnova", null, null, WebSearch: true), null, "Utlysning", default);
        Assert.Null(material);
        Assert.Null(note);
        Assert.Empty(fixture.Requests);
    }

    private static HttpResponseMessage Json<T>(T results) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new { results }) };

    private sealed class Fixture : IHttpClientFactory, IDisposable
    {
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly Func<string, Uri, HttpResponseMessage>? _respond;
        internal List<(string Name, Uri Url)> Requests { get; } = [];
        internal ProposalAssistantController Controller { get; }

        internal Fixture(Func<string, Uri, HttpResponseMessage>? respond = null, string address = "http://search.example.org")
        {
            _respond = respond;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["WebSearch:BaseUrl"] = address }).Build();
            var documents = new ProposalCallDocuments(this, _cache);
            var search = new WebSearch(configuration, this, documents, _cache, NullLogger<WebSearch>.Instance);
            Controller = new ProposalAssistantController(null!, configuration, this, null!, documents, search,
                NullLogger<ProposalAssistantController>.Instance);
        }

        public HttpClient CreateClient(string name) => new(new Handler(uri =>
        {
            Requests.Add((name, uri));
            return _respond?.Invoke(name, uri) ?? new HttpResponseMessage(HttpStatusCode.BadGateway);
        }));

        public void Dispose() => _cache.Dispose();
    }

    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request.RequestUri!));
    }
}
