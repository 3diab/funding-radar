#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Core.Models;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Controllers;

[ApiController]
[Route("api/company-library/{entryId:long}/files")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class CompanyLibraryFilesController(AppDbContext db) : ControllerBase
{
    private const int MaxFileSize = 50 * 1024 * 1024;
    private const int RequestLimit = MaxFileSize + 64 * 1024;

    [HttpGet]
    public async Task<IActionResult> List(long entryId, CancellationToken token) => Ok(await db.CompanyLibraryFiles
        .AsNoTracking().Where(file => file.EntryId == entryId).OrderBy(file => file.Id)
        .Select(file => new { file.Id, file.Name, file.Size }).ToListAsync(token));

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestLimit)]
    public async Task<IActionResult> Upload(long entryId, [FromQuery] int version, IFormFile file, CancellationToken token)
    {
        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (name.Length is 0 or > 255 || name.Any(char.IsControl) || file.Length is <= 0 or > MaxFileSize)
            return BadRequest(new { message = "Välj en fil på högst 50 MB med ett giltigt filnamn." });

        await using var stream = file.OpenReadStream();
        var data = new byte[(int)file.Length];
        await stream.ReadExactlyAsync(data.AsMemory(), token);
        if (!MatchesFormat(name, data))
            return BadRequest(new { message = "Ladda upp en giltig PDF-, Word-, Excel- eller PowerPoint-fil." });

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await TouchEntryAsync(entryId, version, token)) return VersionConflict();
        var attachment = new CompanyLibraryFile { EntryId = entryId, Name = name, Size = data.Length, Data = data };
        db.CompanyLibraryFiles.Add(attachment);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return CreatedAtAction(nameof(Download), new { entryId, fileId = attachment.Id },
            new { attachment.Id, attachment.Name, attachment.Size, version = version + 1 });
    }

    [HttpGet("{fileId:long}")]
    public async Task<IActionResult> Download(long entryId, long fileId, CancellationToken token)
    {
        var attachment = await db.CompanyLibraryFiles.AsNoTracking().Where(file => file.EntryId == entryId && file.Id == fileId)
            .Select(file => new { file.Name, file.Data }).SingleOrDefaultAsync(token);
        if (attachment is null) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(attachment.Data, "application/octet-stream", attachment.Name);
    }

    [HttpDelete("{fileId:long}")]
    public async Task<IActionResult> Remove(long entryId, long fileId, [FromQuery] int version, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await TouchEntryAsync(entryId, version, token)) return VersionConflict();
        var removed = await db.CompanyLibraryFiles.Where(file => file.EntryId == entryId && file.Id == fileId)
            .ExecuteDeleteAsync(token);
        if (removed == 0) return NotFound();
        await transaction.CommitAsync(token);
        return Ok(new { version = version + 1 });
    }

    private async Task<bool> TouchEntryAsync(long id, int version, CancellationToken token)
    {
        var now = DateTime.UtcNow;
        if (version is < 1 or int.MaxValue) return false;
        return await db.CompanyLibraryEntries.Where(item => item.Id == id && item.Version == version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, item => item.Version + 1)
                .SetProperty(item => item.UpdatedAt, now), token) > 0;
    }

    private ConflictObjectResult VersionConflict() =>
        Conflict(new { message = "Underlaget har ändrats eller tagits bort. Öppna den sparade versionen igen." });

    internal static bool MatchesFormat(string name, ReadOnlySpan<byte> data) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => data.StartsWith("%PDF-"u8),
            ".docx" or ".xlsx" or ".pptx" => data.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }),
            ".doc" or ".xls" or ".ppt" => data.StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }),
            _ => false
        };
}
