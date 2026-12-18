#nullable enable

using FundingRadar.Api.Controllers;
using FundingRadar.Api.HostedServices;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;
using System.IO.Compression;
using Xunit;

namespace FundingRadar.Tests;

public class SupplementExtractionTests
{
    [Fact]
    public async Task ExtractsCallFactsFromDocumentBeyondTheFirstPageOfText()
    {
        using var buffer = new MemoryStream();
        using (var document = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(document.CreateEntry("word/document.xml").Open()))
        {
            writer.Write($"""
                <document>
                  <p><t>{new string('x', 2400)}</t></p>
                  <p><t>Opening: 12 February 2027</t></p>
                  <p><t>Deadline for submission: 9 April 2027 at 17:00 CET</t></p>
                  <p><t>Maximum grant: EUR 200 000 and co-funding of at least 40%.</t></p>
                  <p><t>Eligible applicants: Swedish SMEs.</t></p>
                  <p><t>Consortium composition: at least three organisations from two countries.</t></p>
                  <p><t>Submit via the portal and include mandatory annexes.</t></p>
                </document>
                """);
        }

        var text = await LibraryAttachmentText.ReadAsync("call.docx", buffer.ToArray(), default);
        var facts = SupplementFacts.Extract(text);
        var stored = System.Text.Json.JsonSerializer.Serialize(facts, SupplementFacts.Json);
        var saved = SupplementFacts.Read(stored, "");

        Assert.Contains(saved, item => item.Category == "opening" && item.Text.Contains("12 February"));
        Assert.Contains(saved, item => item.Category == "deadline" && item.Text.Contains("17:00 CET"));
        Assert.Contains(saved, item => item.Category == "funding" && item.Text.Contains("EUR 200 000") && item.Text.Contains("40%"));
        Assert.Contains(saved, item => item.Category == "eligibility" && item.Text.Contains("Swedish SMEs"));
        Assert.Contains(saved, item => item.Category == "partners" && item.Text.Contains("three organisations from two countries"));
        Assert.Contains(saved, item => item.Category == "application" && item.Text.Contains("mandatory annexes"));
    }
}

public class DiscoveryCleanupTests
{
    [Fact]
    public void RemovedSourcesKeepCallsWithSupplements()
    {
        var opportunities = new[] {
            new Opportunity { Id = 1, SourceReference = "website:7" },
            new Opportunity { Id = 2, SourceReference = "website:7" },
        }.AsQueryable();
        var sources = new[] { new FundingSource { Id = 7, Active = false } }.AsQueryable();
        var supplements = new[] { new OpportunitySupplement { OpportunityId = 1 } }.AsQueryable();

        Assert.Equal(2, Assert.Single(DiscoveryWorker.OpportunitiesFromRemovedSources(
            opportunities, sources, supplements)).Id);
    }
}

/// <summary>RFC 6238 behaviour: six digits, 30 second step, one step of drift.</summary>
public class TotpTests
{
    // The RFC 6238 SHA-1 test vector secret ("12345678901234567890" in Base32);
    // the eight digit code at T=59 s is 94287082, so the last six are 287082.
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Fact]
    public void VerifyAcceptsTheCurrentStepOfARfcVector()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(59);
        Assert.True(TotpService.Verify(RfcSecret, "287082", now));
    }

    [Fact]
    public void VerifyAllowsOneStepOfDriftButNotTwo()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(59);
        // T=89 s is step 2; the step-1 code is still accepted through drift.
        Assert.True(TotpService.Verify(RfcSecret, "287082", DateTimeOffset.FromUnixTimeSeconds(89)));
        // T=120 s is step 4, three steps away: the code must be rejected.
        Assert.False(TotpService.Verify(RfcSecret, "287082", DateTimeOffset.FromUnixTimeSeconds(120)));
    }

    [Theory]
    [InlineData(null, "287082")]
    [InlineData(RfcSecret, null)]
    [InlineData(RfcSecret, "12345")]
    [InlineData(RfcSecret, "28708a")]
    [InlineData("not base32!", "287082")]
    public void VerifyRejectsMalformedInput(string? secret, string? code)
    {
        Assert.False(TotpService.Verify(secret, code, DateTimeOffset.FromUnixTimeSeconds(59)));
    }

    [Fact]
    public void GeneratedSecretsAreBase32AndLandInTheAuthUri()
    {
        var secret = TotpService.GenerateSecret();
        Assert.All(secret, character =>
            Assert.Contains(character, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"));
        Assert.Contains(secret, TotpService.OtpauthUri(secret, "name@example.com"));
    }
}

/// <summary>The reply guard: leaked East Asian script is flagged and cleaned.</summary>
public class ReplyPolicyTests
{
    [Fact]
    public void RepairStripsStrayRunsAndCountsThem()
    {
        var (cleaned, runs, chars) = ProposalReplyPolicy.Repair("Svar 你好 på dig", "Fråga?", "");
        Assert.DoesNotContain("你好", cleaned, StringComparison.Ordinal);
        Assert.Equal(1, runs);
        Assert.Equal(2, chars);
    }

    [Fact]
    public void RepairKeepsRunsQuotedInTheQuestionOrSources()
    {
        var (cleaned, runs, _) = ProposalReplyPolicy.Repair("Svar 你好 på dig", "Vad menar 你好?", "");
        Assert.Contains("你好", cleaned, StringComparison.Ordinal);
        Assert.Equal(0, runs);
    }

    [Fact]
    public void CheckFlagsUnexpectedScriptButAllowsQuotedOrSourcedRuns()
    {
        Assert.Equal("unexpected-script", ProposalReplyPolicy.Check("Svar 你好", "Fråga?", ""));
        Assert.Null(ProposalReplyPolicy.Check("Svar 你好", "Vad menar 你好?", ""));
        Assert.Null(ProposalReplyPolicy.Check("Svar 你好", "Fråga?", " кälde 你好 "));
    }

    [Fact]
    public void CheckFlagsRequestsForCallDataAndAllowsForeignLanguageQuestions()
    {
        Assert.Equal("request-for-call-data",
            ProposalReplyPolicy.Check("Kan du skicka länken till utlysningen?", "Fråga?", ""));
        Assert.Null(ProposalReplyPolicy.Check("Svar 你好", "请填写项目背景说明", ""));
    }
}

/// <summary>Keyword scoring: title hits outweigh description hits, groups cap at 100.</summary>
public class MatchingTests
{
    [Fact]
    public void ScoreReportsMatchedKeywordsFromTheTitle()
    {
        var matcher = new OpportunityMatching(["dataspel"]);
        var (score, reason) = matcher.Score("Bidrag för dataspel", null);
        Assert.True(score > 0);
        Assert.Contains("dataspel", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ScoreStaysAtZeroWithoutKeywords()
    {
        var (score, reason) = new OpportunityMatching(["dataspel"]).Score("Bidrag för hälsa", null);
        Assert.Equal(0, score);
        Assert.Equal("Inga matchande nyckelord.", reason);
    }

    [Fact]
    public void TitleHitsWeightHeavierThanDescriptionHits()
    {
        var matcher = new OpportunityMatching(["AI"]);
        var (titleScore, _) = matcher.Score("AI-stöd", null);
        var (descriptionScore, _) = matcher.Score("Vanlig titel", "Medel om AI i vården");
        Assert.True(descriptionScore > 0);
        Assert.True(titleScore > descriptionScore);
    }
}

/// <summary>Tab grouping: known words keep their group, unknown words stay visible.</summary>
public class KeywordGroupTests
{
    [Theory]
    [InlineData("game jam", "Spel")]
    [InlineData("GAME JAM", "Spel")]
    [InlineData("  game jam  ", "Spel")]
    [InlineData("xyz-frás-okänd", "Övrigt")]
    public void ClassifyUsesTheMapThenFallsBackToTheLastGroup(string keyword, string expected)
    {
        Assert.Equal(expected, KeywordGroups.Classify(keyword));
    }

    [Fact]
    public void OrderEndsWithTheCatchAllGroup()
    {
        Assert.Equal("Övrigt", KeywordGroups.Order[^1]);
    }
}

/// <summary>Call document links: collected, deduped, http(s) only, capped.</summary>
public class CallDocumentLinkTests
{
    [Fact]
    public void LinksCollectsDescriptionAndSourceWithoutDuplicates()
    {
        var links = ProposalCallDocuments.Links("https://example.com/a",
            "Se https://example.com/a och https://gov.se/b. Mycket.");
        Assert.Equal(2, links.Length);
        Assert.Contains(links, link => link.Host == "example.com");
        Assert.Contains(links, link => link.Host == "gov.se" && link.AbsolutePath == "/b");
    }

    [Fact]
    public void LinksRejectsCredentialsAndNonHttpSchemes()
    {
        Assert.Empty(ProposalCallDocuments.Links("https://user:pass@example.com", ""));
        Assert.Empty(ProposalCallDocuments.Links(null, "Här finns inga länkar alls."));
    }

    [Fact]
    public void LinksCapsTheResultAtEight()
    {
        var description = string.Join(' ', Enumerable.Range(1, 12).Select(index => $"https://x.example.com/{index}"));
        Assert.Equal(8, ProposalCallDocuments.Links(null, description).Length);
    }
}

public class ManualCallTests
{
    [Theory]
    [InlineData("https://example.se/kall", true)]
    [InlineData("http://example.se", true)]
    [InlineData("ftp://example.se", false)]
    [InlineData("https://user:pass@example.se", false)]
    [InlineData("", false)]
    [InlineData("inte en url", false)]
    public void ManualUrlAcceptsOnlyPlainWebLinks(string raw, bool expected)
    {
        Assert.Equal(expected, OpportunitiesController.TryManualUrl(raw, out _));
    }
}

public class RetrievalTests
{
    private static CompanyLibraryRetrieval.Evidence Evidence(string title, string content, double similarity) =>
        new("profile", title, null, content, "source", similarity);

    [Fact]
    public void LexicalRatioScoresFullPartialAndNoOverlap()
    {
        Assert.Equal(1, CompanyLibraryRetrieval.LexicalRatio("Budget and impact", "budget and impact statements"));
        Assert.Equal(0.5, CompanyLibraryRetrieval.LexicalRatio("budget impact", "only budget here"));
        Assert.Equal(0, CompanyLibraryRetrieval.LexicalRatio("zzz qqq", "aaa bbb ccc"));
    }

    [Fact]
    public void RerankPrefersLexicalMatchOverSlightlyHigherVectorSimilarity()
    {
        var vectorHit = Evidence("A", "unrelated content about games", 0.60);
        var lexicalHit = Evidence("B", "budget impact statements", 0.50);
        var ordered = CompanyLibraryRetrieval.Rerank("budget impact", [vectorHit, lexicalHit]);
        Assert.Equal("B", ordered[0].Title);
        Assert.Equal(2, ordered.Count);
    }
}
public class ExactDeadlineTests
{
    [Theory]
    [InlineData("2027-02-02", false)]
    [InlineData("2027-02-02T00:00:00", false)]
    [InlineData("2027-02-02T17:00:00", true)]
    [InlineData("2027-02-02T17:00:00+01:00", true)]
    public void ExactDeadlineIsTrustedOnlyWithRealTime(string raw, bool trusted)
    {
        var result = EuropeanFundingImporter.TryExactDeadline(raw);
        Assert.Equal(trusted, result.HasValue);
    }
}

public class CollaborationLabelTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"format\":\"other\"}")]
    public void UnknownCollaborationFactsReadAsUnknown(string? facts)
        => Assert.Equal("Samverkanskrav oklara", OpportunitiesController.CollaborationLabel(facts));

    [Theory]
    [InlineData("{\"format\":\"solo\"}", "Kan sökas ensam")]
    [InlineData("{\"format\":\"partner\"}", "Partner krävs")]
    public void StoredFormatBecomesTheBadgeLabel(string facts, string label)
        => Assert.Equal(label, OpportunitiesController.CollaborationLabel(facts));
}

public class DigestUpcomingTests
{
    [Fact]
    public void UpcomingDeadlinesRenderEvenWithoutNewCalls()
    {
        var since = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        var cutoff = new DateTime(2026, 12, 13, 21, 0, 0, DateTimeKind.Utc);
        var upcoming = new[]
        {
            new DigestOpportunity("Gammal men aktuell utlysning", "Vinnova", null,
                new DateTime(2026, 12, 17, 16, 0, 0, DateTimeKind.Utc), false, 80),
        };
        var content = DigestContent.Create(since, cutoff, Array.Empty<DigestOpportunity>(), upcoming: upcoming);
        Assert.Contains("KOMMANDE DEADLINES", content.PlainText);
        Assert.Contains("17 dec. kl. 17:00", content.PlainText);
        Assert.Contains("Kommande deadlines", content.Html);
    }
}

public class CollaborationExtractionTests
{
    [Theory]
    [InlineData("Minst två oberoende organisationer från två länder ska delta.", null, "partner")]
    [InlineData(null, "Ansökan kräver ett konsortium med minst tre parter.", "partner")]
    [InlineData("Ansökan kan göras ensam av en aktör.", null, "solo")]
    [InlineData(null, "Sök gärna om ni har intresse av utlysningen.", null)]
    public void OnlyExplicitWordingsBecomeBadges(string? eligibility, string? description, string? format)
    {
        var facts = CollaborationExtraction.FromText(eligibility, description);
        if (format is null)
        {
            Assert.Null(facts);
            return;
        }
        Assert.Contains($"\"format\":\"{format}\"", facts);
    }
}
