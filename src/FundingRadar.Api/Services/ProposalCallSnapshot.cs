#nullable enable

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FundingRadar.Api.Services;

internal sealed record ProposalCallSnapshot(string Title, string SourceName, string Description, string Details)
{
    private const string Fields = """
        jsonb_strip_nulls(jsonb_build_object(
            'SourceUrl', NULLIF(o."SourceUrl", ''), 'Reference', NULLIF(o."SourceReference", ''),
            'Deadline', CASE WHEN o."DeadlineDateOnly" THEN to_char(o."Deadline" AT TIME ZONE 'UTC', 'YYYY-MM-DD')
                ELSE to_char(o."Deadline" AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"') END,
            'OpensAt', o."OpensAt", 'RequiresSignIn', o."RequiresSignIn",
            'Eligibility', NULLIF(o."Eligibility", ''), 'Scope', NULLIF(o."GrantScope", ''),
            'FundingNote', NULLIF(o."FundingNote", ''), 'TotalBudget', o."TotalBudget",
            'GrantMaximum', o."GrantAmount", 'GrantMinimum', o."GrantMinimum",
            'Currency', o."GrantCurrency", 'GrantIsEstimate', o."GrantIsEstimate",
            'FundingRatePercent', o."FundingRate", 'CoFundingRatePercent', o."CoFundingRate",
            'Supplements', (SELECT jsonb_agg(jsonb_build_object('AddedBy', s."AddedBy", 'AddedAt', s."AddedAt", 'Text', left(s."Text", 2000)) ORDER BY s."AddedAt") FROM "OpportunitySupplements" s WHERE s."OpportunityId" = o."Id")))
        """;

    internal static async Task<ProposalCallSnapshot?> ReadAsync(AppDbContext db, long id, CancellationToken token) =>
        await db.Database.SqlQueryRaw<ProposalCallSnapshot>(
            """SELECT o."Title", o."SourceName", o."Description", (""" + Fields +
            """)::text AS "Details" FROM "Opportunities" o WHERE o."Id" = {0}""", id).SingleOrDefaultAsync(token)
        ?? await db.ProposalDrafts.AsNoTracking().Where(draft => draft.OpportunityId == id)
            .Select(draft => new ProposalCallSnapshot(draft.Title, draft.SourceName, draft.Description, draft.CallDetails))
            .SingleOrDefaultAsync(token);

    internal static Task BackfillAsync(AppDbContext db, CancellationToken token = default) =>
        db.Database.ExecuteSqlRawAsync("""UPDATE "ProposalDrafts" d SET "CallDetails" = """ + Fields +
            """ FROM "Opportunities" o WHERE d."OpportunityId" = o."Id" AND d."CallDetails" = '{{}}'::jsonb""", token);

    internal static Task<int> CreateDraftAsync(AppDbContext db, long id, string content, DateTime now, string notes,
        string chat, CancellationToken token) => db.Database.ExecuteSqlRawAsync(
        """
        INSERT INTO "ProposalDrafts" ("OpportunityId", "Title", "SourceName", "Description", "Content", "Version",
            "UpdatedAt", "WorkingNotes", "NotesVersion", "ChatLog", "CallDetails")
        SELECT o."Id", o."Title", o."SourceName", o."Description", @content, 1, @now, @notes, gen_random_uuid(), @chat::jsonb,
        """ + " " + Fields + """
         FROM "Opportunities" o WHERE o."Id" = @id ON CONFLICT ("OpportunityId") DO NOTHING
        """,
        new[] { new NpgsqlParameter("id", id), new NpgsqlParameter("content", content), new NpgsqlParameter("now", now),
            new NpgsqlParameter("notes", notes), new NpgsqlParameter("chat", chat) }, token);
}
