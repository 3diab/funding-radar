using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace FundingRadar.Api.Authentication;

internal static class GuestPilot
{
    internal const string HeaderName = "X-FundingRadar-Guests";

    internal static bool Enabled(IConfiguration configuration) =>
        bool.TryParse(configuration["Guests:Enabled"], out var enabled) && enabled;

    internal static void UseGuestPilot(this WebApplication app) => app.Use((context, next) =>
    {
        var path = context.Request.Path;
        if (!Enabled(app.Configuration) &&
            (path.StartsWithSegments("/api/guest") || path.StartsWithSegments("/api/guest-invitations")))
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
        return next(context);
    });
}
