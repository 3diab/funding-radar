using System;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Api.HostedServices;
using FundingRadar.Api.Services;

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
builder.Services.AddHttpClient<VinnovaRequirements>(client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient<EuropeanFundingImporter>(client => client.Timeout = TimeSpan.FromSeconds(25));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "__Secure-FundingRadar";
    options.Cookie.Path = "/api";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromHours(12);
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("unlock", limiter =>
    {
        limiter.PermitLimit = 12;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
});

// Bakgrundstjänst för att hitta utlysningar
builder.Services.AddSingleton<DiscoveryWorker>();
builder.Services.AddHostedService(services => services.GetRequiredService<DiscoveryWorker>());
builder.Services.AddHttpClient<VinnovaImporter>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromMinutes(3);
});

// Matchningstjänst
builder.Services.AddScoped<MatchingService>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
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
          ADD COLUMN IF NOT EXISTS "DeadlineDateOnly" boolean NOT NULL DEFAULT FALSE;
        """);
    await scope.ServiceProvider.GetRequiredService<SourceCatalog>().EnsureAsync(default);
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
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers().RequireAuthorization();

app.Run();
