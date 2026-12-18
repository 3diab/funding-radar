#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FundingRadar.Api.Services;

public sealed class CompanyLibraryRetrieval(AppDbContext db, ProposalEmbeddings embeddings,
    IConfiguration configuration, ILogger<CompanyLibraryRetrieval> logger)
{
    private const int ChunkLength = 2_000;
    private const int ChunkOverlap = 200;
    private const int BatchSize = 12;

    internal async Task<(List<Evidence> Evidence, bool IndexReady)> FindAsync(string query, CancellationToken token)
    {
        var settings = embeddings.GetSettings();
        if (settings is null) return (await WithTitleMatchesAsync(query, await RecentAsync(token), token), false);
        var queryVectors = await embeddings.EmbedAsync(settings, [query], token);
        if (queryVectors is not null)
        {
            var vector = queryVectors[0];
            var indexKey = settings.IndexKey(vector.Length);
            try
            {
                // Indexing is kept off this request path: embedding whole library files can take
                // minutes through a slow endpoint and would push the reply past the proxy timeout.
                // A background worker fills the index; until then the recent-entry fallback is used.
                if (await IndexReadyAsync(indexKey, token))
                    return (await WithTitleMatchesAsync(query,
                        Rerank(query, await RankAsync(indexKey, JsonSerializer.Serialize(vector), token)), token), true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A missing chunks table or vector column must not break the assistant.
                logger.LogError(ex, "Vector retrieval failed. Falling back to recent approved company library entries.");
            }
        }

        logger.LogWarning("Proposal embeddings unavailable. Using recent approved company library entries.");
        return (await WithTitleMatchesAsync(query, await RecentAsync(token), token), false);
    }

    /// <summary>
    /// Similarity ranking is driven by the call description, so an entry the user
    /// explicitly asks about can fall outside the top-K or below the threshold and
    /// the assistant then claims it does not exist. Any approved entry whose title
    /// or attachment name is mentioned in the query is therefore always included
    /// first, with its stored text as fallback when the vector index is empty.
    /// </summary>
    private async Task<List<Evidence>> WithTitleMatchesAsync(string query, List<Evidence> evidence, CancellationToken token)
    {
        var entries = await db.CompanyLibraryEntries.AsNoTracking().Where(item => item.Approved)
            .Select(item => new { item.Id, item.Kind, item.Title, item.SourceUrl, item.Content }).ToListAsync(token);
        var fileNames = await db.CompanyLibraryFiles.AsNoTracking()
            .Select(item => new { item.EntryId, item.Name }).ToListAsync(token);

        var matches = new List<Evidence>();
        foreach (var entry in entries)
        {
            if (matches.Count >= 4) break;
            var mentioned = (entry.Title.Length > 2 && query.Contains(entry.Title, StringComparison.OrdinalIgnoreCase)) ||
                fileNames.Any(file => file.EntryId == entry.Id &&
                    query.Contains(file.Name, StringComparison.OrdinalIgnoreCase));
            if (!mentioned) continue;

            var content = string.IsNullOrWhiteSpace(entry.Content)
                ? await AttachmentTextAsync(entry.Id, token)
                : entry.Content;
            if (string.IsNullOrWhiteSpace(content)) continue;
            matches.Add(new Evidence(entry.Kind, entry.Title, entry.SourceUrl,
                content.Length > ChunkLength ? content[..ChunkLength] + " [utdrag]" : content,
                "/api/company-library/" + entry.Id.ToString(CultureInfo.InvariantCulture)));
        }
        if (matches.Count == 0) return evidence;

        return matches.Concat(evidence.Where(item => !matches.Any(match => match.Source == item.Source)))
            .Take(12).ToList();
    }

    /// <summary>
    /// Indexes every approved library source that is missing from the vector index.
    /// Runs from a background worker, never inside an assistant request.
    /// </summary>
    internal async Task IndexMissingAsync(CancellationToken token)
    {
        var settings = embeddings.GetSettings();
        if (settings is null) return;

        // The index key depends on the vector size, so probe the endpoint once per run.
        var probe = await embeddings.EmbedAsync(settings, ["3DI indexprov"], token);
        if (probe is null)
        {
            logger.LogWarning("Embeddings endpoint unreachable. Company library index was not updated.");
            return;
        }

        try
        {
            await IndexAsync(settings, settings.IndexKey(probe[0].Length), probe[0].Length, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Company library indexing failed. Will retry.");
        }
    }

    private async Task<bool> IndexReadyAsync(string indexKey, CancellationToken token) =>
        (await MissingSourcesAsync(indexKey, token)).Count == 0;

    private async Task<List<LibrarySource>> MissingSourcesAsync(string indexKey, CancellationToken token) =>
        await db.Database.SqlQuery<LibrarySource>($"""
            SELECT e."Id" AS "EntryId", NULL::bigint AS "FileId", e."Version", e."Title" AS "Label"
            FROM "CompanyLibraryEntries" e
            WHERE e."Approved" AND NOT EXISTS (
                SELECT 1 FROM "CompanyLibraryChunks" c
                WHERE c."EntryId" = e."Id" AND c."FileId" IS NULL AND c."Position" = 0
                    AND c."Version" = e."Version" AND c."IndexKey" = {indexKey})
            UNION ALL
            SELECT f."EntryId", f."Id", 0, f."Name"
            FROM "CompanyLibraryFiles" f JOIN "CompanyLibraryEntries" e ON e."Id" = f."EntryId"
            WHERE e."Approved" AND NOT EXISTS (
                SELECT 1 FROM "CompanyLibraryChunks" c
                WHERE c."EntryId" = f."EntryId" AND c."FileId" = f."Id" AND c."Position" = 0
                    AND c."IndexKey" = {indexKey})
            """).ToListAsync(token);

    private async Task<bool> IndexAsync(ProposalEmbeddings.Settings settings, string indexKey, int dimensions, CancellationToken token)
    {
        var missing = await MissingSourcesAsync(indexKey, token);
        foreach (var source in missing)
        {
            var content = await ReadAsync(source, token);
            if (content is null) continue;

            var chunks = Split(content).ToArray();
            if (chunks.Length == 0 && source.FileId is null) chunks = [source.Label];
            var vectors = new List<string>(chunks.Length);
            foreach (var batch in chunks.Chunk(BatchSize))
            {
                var result = await embeddings.EmbedAsync(settings,
                    batch.Select(chunk => $"{source.Label}\n{chunk}").ToArray(), token);
                if (result is null || result.Any(vector => vector.Length != dimensions)) return false;
                vectors.AddRange(result.Select(vector => JsonSerializer.Serialize(vector)));
            }

            await StoreAsync(source, indexKey, chunks, vectors.ToArray(), token);
        }

        return true;
    }

    private async Task<string?> ReadAsync(LibrarySource source, CancellationToken token)
    {
        var approved = db.CompanyLibraryEntries.AsNoTracking().Where(e => e.Id == source.EntryId && e.Approved);
        if (source.FileId is not long fileId)
            return await approved.Where(e => e.Version == source.Version).Select(e => e.Content).SingleOrDefaultAsync(token);

        var bytes = await db.CompanyLibraryFiles.AsNoTracking()
            .Where(f => f.Id == fileId && f.EntryId == source.EntryId && approved.Any())
            .Select(f => f.Data).SingleOrDefaultAsync(token);
        if (bytes is null) return null;

        try
        {
            return await LibraryAttachmentText.ReadAsync(source.Label, bytes, token);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            logger.LogWarning("Could not extract text from company library attachment {FileId}.", fileId);
            return "";
        }
    }

    private async Task StoreAsync(LibrarySource source, string indexKey, string[] chunks, string[] vectors, CancellationToken token)
    {
        // Library mutations also lock the parent entry. Recheck approval and the source after embedding.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var current = await db.Database.SqlQuery<long>($"""
            SELECT e."Id" AS "Value" FROM "CompanyLibraryEntries" e
            WHERE e."Id" = {source.EntryId} AND e."Approved"
                AND ({source.FileId}::bigint IS NOT NULL OR e."Version" = {source.Version})
            FOR UPDATE
            """).ToListAsync(token);
        if (current.Count == 0) return;
        if (source.FileId is long fileId && !await db.CompanyLibraryFiles
            .AnyAsync(file => file.Id == fileId && file.EntryId == source.EntryId, token)) return;

        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM "CompanyLibraryChunks"
            WHERE "EntryId" = {source.EntryId} AND "FileId" IS NOT DISTINCT FROM {source.FileId}::bigint
            """, token);
        // Keep a marker for files without extractable text so they are not reopened on each request.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "CompanyLibraryChunks" ("EntryId", "FileId", "Version", "IndexKey", "Position", "Content", "Embedding")
            SELECT {source.EntryId}, {source.FileId}::bigint, {source.Version}, {indexKey},
                (chunk.ordinality - 1)::integer, chunk.content, chunk.embedding::vector
            FROM unnest({(chunks.Length == 0 ? new string?[] { null } : chunks)}::text[],
                        {(vectors.Length == 0 ? new string?[] { null } : vectors)}::text[])
                WITH ORDINALITY AS chunk(content, embedding, ordinality)
            """, token);
        await transaction.CommitAsync(token);
    }

    /// <summary>
    /// Vector similarity alone drops chunks that paraphrase the query in different
    /// words; a lexical overlap bonus rescues them inside the already threshold-filtered
    /// candidate set, so nothing outside the similarity floor can enter.
    /// </summary>
    internal static List<Evidence> Rerank(string query, List<Evidence> candidates) =>
        [.. candidates.OrderByDescending(e => e.Similarity + 0.35 * LexicalRatio(query, e.Content + " " + e.Title))];

    internal static double LexicalRatio(string query, string evidence)
    {
        var terms = QueryTerms(query);
        return terms.Length == 0 ? 0 :
            (double)terms.Count(term => evidence.Contains(term, StringComparison.OrdinalIgnoreCase)) / terms.Length;
    }

    private static string[] QueryTerms(string query) =>
        System.Text.RegularExpressions.Regex.Split(query.ToLowerInvariant(), @"[^\p{L}\p{N}]+")
            .Where(term => term.Length >= 4).Distinct().ToArray();

    internal Task<List<Evidence>> RankAsync(string indexKey, string queryVector, CancellationToken token)
    {
        var topK = Math.Clamp(configuration.GetValue("ProposalEmbeddings:TopK", 12), 1, 12);
        var threshold = configuration.GetValue("ProposalEmbeddings:SimilarityThreshold", 0.50);
        if (!double.IsFinite(threshold) || threshold is < 0 or > 1) threshold = 0.50;

        return db.Database.SqlQuery<Evidence>($"""
            WITH candidates AS MATERIALIZED (
                SELECT e."Id" AS "EntryId", c."FileId", e."Kind", e."Title", f."Name" AS "FileName",
                    e."SourceUrl", c."Position", c."Content", c."Embedding"
                FROM "CompanyLibraryChunks" c
                JOIN "CompanyLibraryEntries" e ON e."Id" = c."EntryId"
                LEFT JOIN "CompanyLibraryFiles" f ON f."Id" = c."FileId" AND f."EntryId" = e."Id"
                WHERE e."Approved" AND c."IndexKey" = {indexKey} AND c."Embedding" IS NOT NULL
                    AND ((c."FileId" IS NULL AND c."Version" = e."Version") OR f."Id" IS NOT NULL)
            ),
            ranked AS (
                SELECT *, "Embedding" <=> {queryVector}::vector AS distance FROM candidates
            )
            SELECT "Kind", "Title", "SourceUrl", "Content",
                '/api/company-library/' || "EntryId" ||
                    COALESCE('/files/' || "FileId" || ' (' || "FileName" || ')', '') AS "Source",
                (1.0 - "distance") AS "Similarity"
            FROM ranked WHERE distance < 1.0 - {threshold}
            ORDER BY distance, "EntryId", "FileId" NULLS FIRST, "Position"
            LIMIT {topK}
            """).ToListAsync(token);
    }

    private async Task<List<Evidence>> RecentAsync(CancellationToken token)
    {
        var entries = await db.CompanyLibraryEntries.AsNoTracking().Where(item => item.Approved)
            .OrderByDescending(item => item.UpdatedAt).ThenBy(item => item.Id).Take(12)
            .Select(item => new { item.Id, item.Kind, item.Title, item.SourceUrl, item.Content }).ToListAsync(token);
        var evidence = new List<Evidence>(entries.Count);
        foreach (var item in entries)
        {
            // The vector index is unavailable in this fallback, so read attachment text directly
            // instead of passing entries whose material only exists in files as empty.
            var content = string.IsNullOrWhiteSpace(item.Content)
                ? await AttachmentTextAsync(item.Id, token)
                : item.Content;
            evidence.Add(new Evidence(item.Kind, item.Title, item.SourceUrl,
                content.Length > ChunkLength ? content[..ChunkLength] + " [utdrag]" : content,
                "/api/company-library/" + item.Id.ToString(CultureInfo.InvariantCulture)));
        }
        return evidence;
    }

    private async Task<string> AttachmentTextAsync(long entryId, CancellationToken token)
    {
        var file = await db.CompanyLibraryFiles.AsNoTracking().Where(item => item.EntryId == entryId)
            .OrderBy(item => item.Id).Select(item => new { item.Name, item.Data }).FirstOrDefaultAsync(token);
        if (file is null) return "";
        try
        {
            return (await LibraryAttachmentText.ReadAsync(file.Name, file.Data, token)).Trim();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            logger.LogWarning("Could not extract text from company library attachment for entry {EntryId}.", entryId);
            return "";
        }
    }

    private static IEnumerable<string> Split(string content)
    {
        content = content.Replace("\0", "").Trim();
        for (var start = 0; start < content.Length;)
        {
            var end = Math.Min(start + ChunkLength, content.Length);
            if (end < content.Length)
            {
                var boundary = content.LastIndexOfAny(['\n', ' ', '\t'], end - 1, ChunkLength / 4);
                if (boundary >= 0) end = boundary + 1;
                if (char.IsLowSurrogate(content[end])) end--;
            }
            var chunk = content[start..end].Trim();
            if (chunk.Length > 0) yield return chunk;
            if (end == content.Length) yield break;
            start = end - ChunkOverlap;
            if (char.IsLowSurrogate(content[start])) start--;
        }
    }

    internal sealed record Evidence(string Kind, string Title, string? SourceUrl, string Content, string Source,
        double Similarity = 0);
    private sealed record LibrarySource(long EntryId, long? FileId, int Version, string Label);
}
