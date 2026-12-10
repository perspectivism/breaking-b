using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BreakingB.Identity;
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

    /// <summary>The meta element that tells the web app how to sign in, before it can call the API.</summary>
    public const string SignInMeta = "breakingb-sign-in";

    /// <summary>
    /// The page, read once, with how to sign in (IAM-01): settings, not secrets, which a signed-out browser needs
    /// before it may call the API. Null when the web app is not built.
    /// </summary>
    public static string? Page(IFileProvider files, WebSignIn signIn)
    {
        var file = files.GetFileInfo("index.html");
        if (!file.Exists || file.PhysicalPath is null)
        {
            return null;
        }

        var json = JsonSerializer.Serialize(signIn, JsonSerializerOptions.Web);
        return File.ReadAllText(file.PhysicalPath)
            .Replace("</head>", $"  <meta name=\"{SignInMeta}\" content=\"{WebUtility.HtmlEncode(json)}\" />\n  </head>", StringComparison.Ordinal);
    }

    /// <summary>The policy for one load; with Entra, the page also talks to, and may frame, the sign-in authority.</summary>
    public static string Policy(string nonce, string? signInOrigin = null) => string.Join("; ",
        "default-src 'self'",
        $"script-src 'self' 'nonce-{nonce}'",
        $"style-src 'self' 'nonce-{nonce}'",
        "img-src 'self' data:",
        signInOrigin is null ? "connect-src 'self'" : $"connect-src 'self' {signInOrigin}",
        signInOrigin is null ? "frame-src 'none'" : $"frame-src {signInOrigin}",
        "object-src 'none'",
        "base-uri 'self'",
        "form-action 'self'",
        "frame-ancestors 'none'");

    /// <summary>The page with a new nonce, revalidated on every load (no-cache), since the nonce must differ each time (ADR 0025).</summary>
    public static IResult Serve(HttpContext context, string? page, WebSignIn signIn)
    {
        if (page is null)
        {
            return Results.NotFound();
        }

        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Response.Headers.ContentSecurityPolicy = Policy(nonce, signIn.Origin);
        context.Response.Headers.CacheControl = "no-cache";
        return Results.Content(page.Replace(NoncePlaceholder, nonce, StringComparison.Ordinal), "text/html; charset=utf-8");
    }
}

/// <summary>How the web app signs in (IAM-01): development sign-in, or Entra with the web app's client ID and scope.</summary>
public sealed record WebSignIn(string Mode, string? Authority, string? ClientId, string? Scope)
{
    public static readonly WebSignIn Development = new("development", null, null, null);

    public static WebSignIn Entra(EntraOptions entra) => new("entra", entra.Authority, entra.Web, entra.Scope);

    /// <summary>The sign-in authority's origin, which the page's policy allows; null without Entra.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Origin => Authority is null ? null : new Uri(Authority).GetLeftPart(UriPartial.Authority);
}
