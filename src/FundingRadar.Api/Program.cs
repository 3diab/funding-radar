using System;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Api.Authentication;
using FundingRadar.Api.HostedServices;
using FundingRadar.Api.Services;
using FundingRadar.Core.Models;

var builder = WebApplication.CreateBuilder(args);

// 1. Databas (Postgres)
var conn = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<AppDbContext>(options => 
    options.UseNpgsql(conn));

// 2. Backend Services
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<SourceCatalog>();
builder.Services.AddSingleton<WebsiteSourceImporter>();
builder.Services.AddHttpClient<VinnovaRequirements>(client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient("ProposalAi", client => client.Timeout = TimeSpan.FromMinutes(8))
    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("ProposalEmbeddings", client => client.Timeout = TimeSpan.FromSeconds(90))
    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<ProposalEmbeddings>();
builder.Services.AddScoped<CompanyLibraryRetrieval>();
builder.Services.AddScoped<ProposalCallDocuments>();
builder.Services.AddHttpClient("ProposalCallDocuments")
    .ConfigurePrimaryHttpMessageHandler(WebsiteSourceImporter.CreatePublicHandler)
    .RemoveAllLoggers();
builder.Services.AddScoped<WebSearch>();
builder.Services.AddHttpClient("WebSearch", client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    .RemoveAllLoggers();
builder.Services.AddHttpClient<EuropeanFundingImporter>(client => client.Timeout = TimeSpan.FromSeconds(25));
builder.Services.AddHttpClient<EurostarsImporter>(client => client.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<FormasImporter>(client => client.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddFundingRadarAuthentication();
builder.Services.AddScoped<GuestAccounts>();
builder.Services.AddSingleton<GuestSecrets>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IPasswordHasher<GuestAccount>, PasswordHasher<GuestAccount>>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("unlock", limiter =>
    {
        limiter.PermitLimit = 12;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
    options.AddFixedWindowLimiter("guest-auth", limiter =>
    {
        limiter.PermitLimit = 30;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
    options.AddFixedWindowLimiter(JohnBotAuthenticationHandler.SchemeName, limiter =>
    {
        limiter.PermitLimit = 60;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
});

// Bakgrundstjänst för att hitta utlysningar
builder.Services.AddSingleton<DiscoveryWorker>();
builder.Services.AddHostedService(services => services.GetRequiredService<DiscoveryWorker>());
builder.Services.AddHostedService<CompanyLibraryIndexWorker>();
builder.Services.AddHttpClient<VinnovaImporter>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromMinutes(3);
});

// Matchningstjänst
builder.Services.AddScoped<MatchingService>();
builder.Services.AddSingleton<DigestMail>();
builder.Services.AddSingleton<SupabaseIdentity>();
builder.Services.AddHostedService<WeeklyDigest>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "ProposalDrafts" (
            "OpportunityId" bigint PRIMARY KEY,
            "Title" text NOT NULL,
            "SourceName" text NOT NULL,
            "Description" text NOT NULL,
            "Content" text NOT NULL,
            "Version" integer NOT NULL,
            "UpdatedAt" timestamptz NOT NULL
        );
        ALTER TABLE "ProposalDrafts" ADD COLUMN IF NOT EXISTS "WorkingNotes" text NOT NULL DEFAULT '';
        ALTER TABLE "ProposalDrafts" ADD COLUMN IF NOT EXISTS "NotesVersion" uuid NOT NULL DEFAULT gen_random_uuid();
        ALTER TABLE "ProposalDrafts" ADD COLUMN IF NOT EXISTS "ChatLog" jsonb NOT NULL DEFAULT '[]';
        ALTER TABLE "ProposalDrafts" ADD COLUMN IF NOT EXISTS "History" jsonb NOT NULL DEFAULT '[]';
        ALTER TABLE "ProposalDrafts" ADD COLUMN IF NOT EXISTS "CallDetails" jsonb NOT NULL DEFAULT '{{}}';
        CREATE TABLE IF NOT EXISTS "CompanyLibraryEntries" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Kind" text NOT NULL,
            "Title" text NOT NULL,
            "Content" text NOT NULL,
            "SourceUrl" text,
            "Approved" boolean NOT NULL,
            "Version" integer NOT NULL,
            "UpdatedAt" timestamptz NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "CompanyLibraryFiles" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "EntryId" bigint NOT NULL REFERENCES "CompanyLibraryEntries" ("Id") ON DELETE CASCADE,
            "Name" text NOT NULL,
            "Size" integer NOT NULL,
            "Data" bytea NOT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_CompanyLibraryFiles_EntryId" ON "CompanyLibraryFiles" ("EntryId");
        """);
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE "ProposalDrafts" SET "WorkingNotes" = {FundingRadar.Core.Models.ProposalDraft.InitialNotes}
        WHERE "WorkingNotes" = '';
        """);
    try
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE EXTENSION IF NOT EXISTS vector;
            CREATE TABLE IF NOT EXISTS "CompanyLibraryChunks" (
                "EntryId" bigint NOT NULL REFERENCES "CompanyLibraryEntries" ("Id") ON DELETE CASCADE,
                "FileId" bigint REFERENCES "CompanyLibraryFiles" ("Id") ON DELETE CASCADE,
                "Version" integer NOT NULL,
                "IndexKey" text NOT NULL,
                "Position" integer NOT NULL,
                "Content" text,
                "Embedding" vector
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_CompanyLibraryChunks_Source_Position"
                ON "CompanyLibraryChunks" ("EntryId", COALESCE("FileId", 0), "Position");
            CREATE INDEX IF NOT EXISTS "IX_CompanyLibraryChunks_FileId" ON "CompanyLibraryChunks" ("FileId");
            """);
    }
    catch (Exception ex)
    {
        // pgvector is optional: without it the assistant falls back to recent library entries.
        // A database quirk here must not take down the whole application.
        app.Logger.LogError(ex, "pgvector setup failed. Vector retrieval will be unavailable until the database supports it.");
    }
    await db.Database.ExecuteSqlRawAsync("""
        ALTER TABLE "CompanyProfiles"
          ADD COLUMN IF NOT EXISTS "RemovedKeywords" text NOT NULL DEFAULT '',
          ADD COLUMN IF NOT EXISTS "KeywordCategories" text NOT NULL DEFAULT '{{}}';
        """);
    await db.Database.ExecuteSqlRawAsync("""
        ALTER TABLE "Opportunities"
          ADD COLUMN IF NOT EXISTS "GrantAmount" numeric,
          ADD COLUMN IF NOT EXISTS "OpensAt" timestamptz,
          ADD COLUMN IF NOT EXISTS "GrantMinimum" numeric,
          ADD COLUMN IF NOT EXISTS "GrantCurrency" text,
          ADD COLUMN IF NOT EXISTS "GrantScope" text,
          ADD COLUMN IF NOT EXISTS "GrantIsEstimate" boolean NOT NULL DEFAULT FALSE,
          ADD COLUMN IF NOT EXISTS "FundingRate" numeric,
          ADD COLUMN IF NOT EXISTS "CoFundingRate" numeric,
          ADD COLUMN IF NOT EXISTS "FundingNote" text,
          ADD COLUMN IF NOT EXISTS "Eligibility" text,
          ADD COLUMN IF NOT EXISTS "SourceReference" text,
          ADD COLUMN IF NOT EXISTS "RequiresSignIn" boolean,
          ADD COLUMN IF NOT EXISTS "DeadlineDateOnly" boolean NOT NULL DEFAULT FALSE,
          ADD COLUMN IF NOT EXISTS "CollaborationFacts" text;

        CREATE TABLE IF NOT EXISTS "OpportunitySupplements" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "OpportunityId" bigint NOT NULL,
            "Text" text NOT NULL,
            "SourceUrl" text,
            "AddedBy" text NOT NULL,
            "AddedAt" timestamptz NOT NULL,
            CONSTRAINT "FK_OpportunitySupplements_Opportunities_OpportunityId"
                FOREIGN KEY ("OpportunityId") REFERENCES "Opportunities" ("Id") ON DELETE RESTRICT
        );
        CREATE INDEX IF NOT EXISTS "IX_OpportunitySupplements_OpportunityId"
            ON "OpportunitySupplements" ("OpportunityId");
        ALTER TABLE "OpportunitySupplements"
            ADD COLUMN IF NOT EXISTS "FileName" text,
            ADD COLUMN IF NOT EXISTS "Facts" jsonb;
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conrelid = '"OpportunitySupplements"'::regclass
                  AND conname = 'FK_OpportunitySupplements_Opportunities_OpportunityId'
            ) THEN
                -- Older installs may contain supplements for calls already removed by discovery.
                ALTER TABLE "OpportunitySupplements"
                    ADD CONSTRAINT "FK_OpportunitySupplements_Opportunities_OpportunityId"
                    FOREIGN KEY ("OpportunityId") REFERENCES "Opportunities" ("Id") ON DELETE RESTRICT NOT VALID;
            END IF;
        END $$;
        """);
    await ProposalCallSnapshot.BackfillAsync(db);
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "AppUsers" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Email" text NOT NULL UNIQUE,
            "Name" text NOT NULL,
            "TotpSecret" text NULL,
            "TotpEnabled" boolean NOT NULL DEFAULT false,
            "CreatedAt" timestamptz NOT NULL,
            "LastLoginAt" timestamptz NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "DigestRecipients" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Email" text NOT NULL UNIQUE,
            "AddedAt" timestamptz NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "DigestDeliveries" (
            "RecipientId" bigint NOT NULL REFERENCES "DigestRecipients" ("Id") ON DELETE CASCADE,
            "WeekEnd" timestamptz NOT NULL,
            PRIMARY KEY ("RecipientId", "WeekEnd")
        );
        CREATE TABLE IF NOT EXISTS "AuditLogs" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "At" timestamptz NOT NULL,
            "Email" text NOT NULL,
            "Action" text NOT NULL,
            "Detail" text NOT NULL
        );
        """);
    await scope.ServiceProvider.GetRequiredService<SourceCatalog>().EnsureAsync(default);
    await GuestAccounts.EnsureAsync(db);
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
        context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseGuestPilot();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
// Liveness probe for the Docker/Coolify health check. Registered before the
// controller authorization lock so it stays reachable without a session.
app.MapGet("/healthz", () => Results.Json(new { status = "ok", utcNow = DateTime.UtcNow }));
app.MapControllers().RequireAuthorization();

app.Run();
