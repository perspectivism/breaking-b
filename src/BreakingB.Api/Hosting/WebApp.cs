using System.Security.Cryptography;
using Microsoft.Extensions.FileProviders;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Serves the web app's page under a Content Security Policy (SEC-07, ADR 0025): scripts and styles only from this
/// origin, plus the inline theme script and the styles Angular adds, which carry the nonce of this response; never
/// framed.
/// </summary>
public static class WebApp
{
    /// <summary>The placeholder in index.html, on app-root as ngCspNonce, that each response replaces with its nonce.</summary>
    public const string NoncePlaceholder = "CSP_NONCE";

    /// <summary>For every response that is not the page: nothing loads, nothing frames it.</summary>
    public const string LockedDown = "default-src 'none'; frame-ancestors 'none'";

    /// <summary>The page, read once; null when the web app is not built.</summary>
    public static string? Page(IFileProvider files)
    {
        var file = files.GetFileInfo("index.html");
        return file.Exists && file.PhysicalPath is not null ? File.ReadAllText(file.PhysicalPath) : null;
    }

    public static string Policy(string nonce) => string.Join("; ",
        "default-src 'self'",
        $"script-src 'self' 'nonce-{nonce}'",
        $"style-src 'self' 'nonce-{nonce}'",
        "img-src 'self' data:",
        "connect-src 'self'",
        "object-src 'none'",
        "base-uri 'self'",
        "form-action 'self'",
        "frame-ancestors 'none'");

    /// <summary>The page with a new nonce, revalidated on every load (no-cache), since the nonce must differ each time (ADR 0025).</summary>
    public static IResult Serve(HttpContext context, string? page)
    {
        if (page is null)
        {
            return Results.NotFound();
        }

        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Response.Headers.ContentSecurityPolicy = Policy(nonce);
        context.Response.Headers.CacheControl = "no-cache";
        return Results.Content(page.Replace(NoncePlaceholder, nonce, StringComparison.Ordinal), "text/html; charset=utf-8");
    }
}
