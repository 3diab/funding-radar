using System;
using System.Security.Claims;
using System.Threading.Tasks;
using FundingRadar.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FundingRadar.Api.Authentication;

internal static class FundingRadarAuthentication
{
    internal const string GuestScheme = "FundingRadarGuest";
    internal const string GuestVersionClaim = "guest_session_version";

    internal static void AddFundingRadarAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options => ConfigureCookie(options, "__Secure-FundingRadar", "/api"))
            .AddCookie(GuestScheme, options =>
            {
                ConfigureCookie(options, "__Secure-FundingRadarGuest", "/api/guest");
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = async context =>
                {
                    if (!long.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ||
                        !int.TryParse(context.Principal?.FindFirstValue(GuestVersionClaim), out var version) ||
                        !await context.HttpContext.RequestServices.GetRequiredService<AppDbContext>().GuestAccounts
                            .AnyAsync(guest => guest.Id == id && guest.SessionVersion == version && guest.RevokedAt == null,
                                context.HttpContext.RequestAborted))
                        context.RejectPrincipal();
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            })
            .AddScheme<AuthenticationSchemeOptions, JohnBotAuthenticationHandler>(
                JohnBotAuthenticationHandler.SchemeName, _ => { });
        services.AddAuthorization(options =>
            options.AddPolicy("Admin", policy => policy.RequireRole("admin")));
    }

    private static void ConfigureCookie(CookieAuthenticationOptions options, string name, string path)
    {
        options.Cookie.Name = name;
        options.Cookie.Path = path;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    }
}
