#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Core.Models;
using FundingRadar.Api.HostedServices;
using FundingRadar.Api.Services;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/opportunities")]
public class OpportunitiesController : ControllerBase
{
    private static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
    private readonly AppDbContext _db;

    public OpportunitiesController(AppDbContext db) => _db = db;

    private IQueryable<Opportunity> PublishedOpportunities => Published(_db);

    internal static IQueryable<Opportunity> Published(AppDbContext db) => db.Opportunities.AsNoTracking()
        .Where(o => o.SourceName != "STIM (mock)" &&
            !(o.SourceName == "STIM" && o.Title == "Teknikprojekt inom spelutveckling" &&
              o.SourceUrl == "" && o.Description.Contains("Partner: Nackademin.")));

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var opportunities = await WithOpenDeadline(PublishedOpportunities, DateTime.UtcNow)
            .OrderByDescending(o => o.MatchScore ?? 0)
            .ToListAsync();
        return Ok(opportunities);
    }

    internal static IQueryable<Opportunity> WithOpenDeadline(IQueryable<Opportunity> opportunities, DateTime utcNow)
    {
        // Date-only deadlines are stored as UTC midnight for their calendar date.
        var today = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(utcNow, Stockholm).Date, DateTimeKind.Utc);
        return opportunities.Where(o => o.Deadline == null ||
            (o.DeadlineDateOnly ? o.Deadline >= today : o.Deadline > utcNow));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(long id)
    {
        var op = await PublishedOpportunities.SingleOrDefaultAsync(o => o.Id == id);
        if (op == null) return NotFound();
        return Ok(op);
    }

    [HttpPatch("{id:long}/status")]
    [Consumes("application/json")]
    public async Task<IActionResult> SetStatus(long id, StatusUpdate request, CancellationToken cancellationToken)
    {
        var status = request.Status;
        if (status is not ("New" or "Pursue" or "SeekingPartner" or "Applying" or "Skip"))
            return BadRequest(new { message = "Välj en giltig status." });

        var updated = await PublishedOpportunities.Where(opportunity => opportunity.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(opportunity => opportunity.Status, status),
                cancellationToken);
        return updated == 0 ? NotFound() : NoContent();
    }

    public sealed record StatusUpdate(string Status);

    internal static bool TryManualUrl(string? raw, out Uri url)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2_000) return false;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(parsed.UserInfo)) return false;
        url = parsed;
        return true;
    }

    /// <summary>Reads the text behind a pasted link so the form can prefill.</summary>
    [HttpPost("prefill")]
    [Consumes("application/json")]
    [RequestSizeLimit(4_000)]
    public async Task<IActionResult> Prefill(ManualUrl request, [FromServices] ProposalCallDocuments documents,
        CancellationToken cancellationToken)
    {
        if (!TryManualUrl(request.Url, out var url))
            return BadRequest(new { message = "Ange en giltig URL (http eller https)." });
        var document = (await documents.ReadAsync([url], cancellationToken)).FirstOrDefault();
        return Ok(new
        {
            text = document?.Text is { } text ? text.Length > 4_000 ? text[..4_000] : text : null,
            error = document?.Error,
        });
    }

    /// <summary>Creates a call the discovery sources missed, so the studio can work on it.</summary>
    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Create(ManualCall request, [FromServices] MatchingService matching,
        CancellationToken cancellationToken)
    {
        var title = request.Title?.Trim();
        if (string.IsNullOrWhiteSpace(title) || title.Length > 500 || title.Any(char.IsControl))
            return BadRequest(new { message = "Ange en titel på högst 500 tecken." });
        var hasUrl = !string.IsNullOrWhiteSpace(request.Url);
        Uri? url = null;
        if (hasUrl)
        {
            if (!TryManualUrl(request.Url, out var parsed))
                return BadRequest(new { message = "Ange en giltig URL (http eller https)." });
            url = parsed;
        }
        if (TooLong(request.Description, 20_000) || TooLong(request.Eligibility, 4_000) ||
            TooLong(request.Scope, 4_000) || TooLong(request.FundingNote, 4_000))
            return BadRequest(new { message = "Ett av fälten är för långt. Korta ner beskrivningen." });
        DateTime? deadline = null;
        var dateOnly = false;
        if (!string.IsNullOrWhiteSpace(request.Deadline))
        {
            if (DateTime.TryParseExact(request.Deadline.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day))
                deadline = day;
            else if (DateTime.TryParse(request.Deadline.Trim(), CultureInfo.InvariantCulture,
                     DateTimeStyles.AssumeUniversal, out var full))
                deadline = full;
            else return BadRequest(new { message = "Sista ansökningsdag har ett okänt format." });
        }
        var absolute = url?.AbsoluteUri;
        if (absolute is not null && await _db.Opportunities.AnyAsync(opportunity =>
                opportunity.SourceUrl == absolute || opportunity.SourceUrl == request.Url!.Trim(),
                cancellationToken))
            return Conflict(new { message = "Utlysningen med den länken finns redan i inkorgen." });
        var opportunity = new Opportunity
        {
            Title = title,
            Description = request.Description?.Trim() ?? "",
            SourceUrl = absolute ?? "",
            SourceName = "Manuellt",
            Deadline = deadline,
            DeadlineDateOnly = dateOnly,
            Eligibility = request.Eligibility?.Trim(),
            GrantScope = request.Scope?.Trim(),
            FundingNote = request.FundingNote?.Trim(),
            CollaborationFacts = BuildCollaboration(request.CollaborationFormat, request.CollaborationDetail),
        };
        _db.Opportunities.Add(opportunity);
        await _db.SaveChangesAsync(cancellationToken);
        await matching.UpdateMatchesAsync(cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = opportunity.Id }, new { id = opportunity.Id });
    }

    [HttpGet("{id:long}/supplements")]
    public async Task<IActionResult> GetSupplements(long id, CancellationToken cancellationToken)
    {
        if (!await _db.Opportunities.AnyAsync(o => o.Id == id, cancellationToken)) return NotFound();
        var items = await _db.OpportunitySupplements.AsNoTracking().Where(s => s.OpportunityId == id)
            .OrderBy(s => s.AddedAt)
            .Select(s => new { s.Id, s.Text, s.FileName, s.Facts, s.SourceUrl, s.AddedBy, s.AddedAt })
            .ToListAsync(cancellationToken);
        return Ok(items.Select(s => new { s.Id, s.Text, s.FileName, s.SourceUrl, s.AddedBy, s.AddedAt,
            Facts = SupplementFacts.Read(s.Facts, s.Text) }));
    }

    public sealed record SupplementUpdate(string? Text, string? SourceUrl);

    [HttpPost("{id:long}/supplements")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(50L * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 50L * 1024 * 1024)]
    public async Task<IActionResult> AddSupplement(long id, [FromForm] SupplementUpdate request,
        IFormFile? file, CancellationToken cancellationToken)
    {
        if (!await _db.Opportunities.AnyAsync(o => o.Id == id, cancellationToken))
            return NotFound(new { message = "Utlysningen finns inte längre." });
        var (supplement, error) = await ReadSupplementAsync(request, file, cancellationToken);
        if (error is not null) return error;
        supplement!.OpportunityId = id;
        supplement.AddedBy = User.FindFirst(ClaimTypes.Email)?.Value ?? "okänd";
        _db.OpportunitySupplements.Add(supplement);
        _db.AuditLogs.Add(new AuditEntry
        {
            At = DateTime.UtcNow, Email = supplement.AddedBy, Action = "Lägg till underlag",
            Detail = $"Utlysning {id}, {supplement.Text.Length} tecken",
        });
        await _db.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(GetSupplements), new { id }, new { supplement.Id });
    }

    internal static async Task<(OpportunitySupplement? Item, ObjectResult? Error)> ReadSupplementAsync(
        SupplementUpdate request, IFormFile? file, CancellationToken cancellationToken)
    {
        Uri? source = null;
        if (!string.IsNullOrWhiteSpace(request.SourceUrl) && !TryManualUrl(request.SourceUrl, out source))
            return (null, new BadRequestObjectResult(new { message = "Ange en giltig källadress (http eller https)." }));
        var text = request.Text?.Trim() ?? "";
        string? fileName = null;
        if (file is not null)
        {
            var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (file.Length == 0 || name.Length is 0 or > 255 || name.Any(char.IsControl) ||
                extension is not (".pdf" or ".docx" or ".txt"))
                return (null, new BadRequestObjectResult(new { message = "Välj en PDF-, Word- eller textfil." }));
            await using var stream = file.OpenReadStream();
            var data = new byte[(int)file.Length];
            await stream.ReadExactlyAsync(data.AsMemory(), cancellationToken);
            if (extension != ".txt" && !CompanyLibraryFilesController.MatchesFormat(name, data))
                return (null, new BadRequestObjectResult(new { message = $"”{name}” har ett ogiltigt filformat." }));
            try
            {
                text = extension == ".txt"
                    ? new UTF8Encoding(false, true).GetString(data).Trim()
                    : (await LibraryAttachmentText.ReadAsync(name, data, cancellationToken)).Trim();
                fileName = name;
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
            {
                return (null, new UnprocessableEntityObjectResult(new { message = $"Texten i ”{name}” kunde inte läsas." }));
            }
        }
        if (text.Length is 0 or > 200_000 || text.Contains('\0'))
            return (null, new BadRequestObjectResult(new { message = "Klistra in text eller välj en fil. Högst 200 000 tecken." }));
        return (new OpportunitySupplement
        {
            Text = text,
            FileName = fileName,
            Facts = JsonSerializer.Serialize(SupplementFacts.Extract(text), SupplementFacts.Json),
            SourceUrl = source?.AbsoluteUri,
        }, null);
    }

    [HttpDelete("{id:long}/supplements/{supplementId:long}")]
    public async Task<IActionResult> RemoveSupplement(long id, long supplementId, CancellationToken cancellationToken)
    {
        var removed = await _db.OpportunitySupplements
            .Where(s => s.Id == supplementId && s.OpportunityId == id).ExecuteDeleteAsync(cancellationToken);
        if (removed == 0) return NotFound();
        _db.AuditLogs.Add(new AuditEntry
        {
            At = DateTime.UtcNow, Email = User.FindFirst(ClaimTypes.Email)?.Value ?? "okänd",
            Action = "Ta bort underlag", Detail = $"Utlysning {id}, underlag {supplementId}",
        });
        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static bool TooLong(string? value, int limit) => value is { } text && text.Length > limit;

    private static string? BuildCollaboration(string? format, string? detail)
    {
        if (format is not ("solo" or "partner")) return null;
        return JsonSerializer.Serialize(new
        {
            format,
            detail = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim(),
        });
    }

    // Badge label for the inbox: the stored format, or an honest unknown.
    internal static string CollaborationLabel(string? facts)
    {
        if (string.IsNullOrWhiteSpace(facts)) return "Samverkanskrav oklara";
        try
        {
            using var json = JsonDocument.Parse(facts);
            if (!json.RootElement.TryGetProperty("format", out var format)) return "Samverkanskrav oklara";
            return format.GetString() switch
            {
                "solo" => "Kan sökas ensam",
                "partner" => "Partner krävs",
                _ => "Samverkanskrav oklara",
            };
        }
        catch (JsonException)
        {
            return "Samverkanskrav oklara";
        }
    }

    public sealed record ManualCall(string? Url, string? Title, string? Description, string? Deadline,
        string? Eligibility, string? Scope, string? FundingNote, string? CollaborationFormat,
        string? CollaborationDetail);
    public sealed record ManualUrl(string? Url);

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromServices] DiscoveryWorker worker, CancellationToken cancellationToken)
    {
        var run = worker.RequestRefresh();
        if (run == null)
            return StatusCode(429);

        return Ok(await run.WaitAsync(cancellationToken));
    }

    [HttpGet("{id:long}/requirements")]
    public async Task<IActionResult> Requirements(long id, [FromServices] VinnovaRequirements requirements,
        CancellationToken cancellationToken)
    {
        var op = await PublishedOpportunities.SingleOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (op == null) return NotFound();
        return Ok(await requirements.LoadAsync(op.SourceUrl, cancellationToken));
    }
}
