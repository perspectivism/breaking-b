using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BreakingB.Identity;

/// <summary>
/// Keeps other web pages away from an instance that signs every request in (IAM-07). Any page open in the same browser
/// can send a request to a port on this computer, and can point its own name at it (DNS rebinding), so a request is
/// answered only when it is addressed to localhost, an IP address or a name the settings allow, and, when a browser
/// says which page sent it, only when that page is this application's own.
/// </summary>
public static class LocalRequests
{
    public static IApplicationBuilder UseLocalRequestsOnly(this IApplicationBuilder app)
    {
        var options = app.ApplicationServices.GetRequiredService<IOptionsMonitor<DevelopmentSignInOptions>>();
        return app.Use(async (context, next) =>
        {
            if (Refusal(context.Request, options.Get(DevelopmentSignIn.Name).Hosts) is { } why)
            {
                await TypedResults.Problem(why, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
                return;
            }

            await next();
        });
    }

    /// <summary>Why a request is not answered, or null.</summary>
    public static string? Refusal(HttpRequest request, IReadOnlyCollection<string> hosts)
    {
        // A page cannot rebind an address, only a name, so any IP address is safe.
        var host = request.Host.Host;
        if (!host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !IPAddress.TryParse(host, out _) &&
            !hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            return "This instance signs every request in, so it answers only at localhost, an IP address or a name in Authentication:Development:Hosts.";
        }

        // "null", which a sandboxed page sends, is not this application either.
        return request.Headers.Origin.All(origin => Uri.TryCreate(origin, UriKind.Absolute, out var page) &&
                page.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase))
            ? null
            : "This instance signs every request in, so it refuses requests another web page sends.";
    }
}
