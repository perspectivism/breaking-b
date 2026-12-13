using System.Security.Cryptography;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace BreakingB.Ingestion.Download;

/// <summary>The words of a page that states terms (ING-20, ING-21).</summary>
public static class PageText
{
    /// <summary>The page's main text with single spaces, without its forms; null when it has no main part.</summary>
    /// <param name="part">A CSS selector for the main part, where the page marks it otherwise than with <c>main</c>.</param>
    public static string? Main(string html, string part = "main")
    {
        var main = new HtmlParser().ParseDocument(html).QuerySelector(part);
        if (main is null)
        {
            return null;
        }

        // The buttons name the file, which changes while the terms do not.
        foreach (var element in main.QuerySelectorAll("form, noscript, script, style").ToList())
        {
            element.Remove();
        }

        return Clean(main.TextContent);
    }

    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static string Clean(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
