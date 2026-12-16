using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace BreakingB.Mcp;

/// <summary>
/// This deployment's public address, for links it gives out: <c>Mcp:Resource</c>, an https address a deployment sets and
/// Production requires. Only outside Production, where it may be unset, does a link take this request's address; a
/// request's Host header could otherwise point a sign-in challenge or an approval link at another site.
/// </summary>
public static class PublicAddress
{
    /// <summary>The configured https origin, without a path, or null when none is set.</summary>
    public static string? Configured(IConfiguration configuration) =>
        configuration["Mcp:Resource"] is { } configured && Uri.TryCreate(configured, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;

    /// <summary>The configured origin, or else this request's.</summary>
    public static string Origin(HttpContext context, IConfiguration configuration) =>
        Configured(configuration) ?? $"{context.Request.Scheme}://{context.Request.Host}";
}
