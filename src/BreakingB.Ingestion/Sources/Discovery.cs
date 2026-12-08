using System.Globalization;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using BreakingB.Ingestion.Download;

namespace BreakingB.Ingestion.Sources;

/// <summary>A release as its page lists it.</summary>
/// <param name="Link">The address on the page: the file, its license page, or a page for the release.</param>
/// <param name="File">The file, or null when the link is to a page or is not a form Breaking B knows.</param>
/// <param name="Month">The month in the link, when it names one.</param>
/// <param name="StatedYear">The year the link says the data is for, when it says so.</param>
/// <param name="NeedsLicense">Whether the link goes through a license page.</param>
public sealed record ListedRelease(
    string Name, int Year, int? Month, int? StatedYear, DateOnly? Published, Uri LandingPage, Uri Link, Uri? File, bool NeedsLicense);

/// <summary>Finds releases on landing pages, so moved and renamed files are still found (ING-11).</summary>
public static class Discovery
{
    /// <summary>The releases a page lists, in page order. Empty means the page is not as expected.</summary>
    public static IReadOnlyList<ListedRelease> Read(SourceDefinition definition, Uri page, string html)
    {
        var text = SourceDefinition.Pattern(definition.Links.Text);
        var exclude = definition.Links.Exclude is { } e ? SourceDefinition.Pattern(e) : null;
        var published = definition.Links.Published is { } p ? SourceDefinition.Pattern(p) : null;
        var releasePage = definition.ReleasePage is { } r ? SourceDefinition.Pattern(r) : null;

        var releases = new List<ListedRelease>();
        foreach (var anchor in new HtmlParser().ParseDocument(html).QuerySelectorAll("a[href]"))
        {
            var name = PageText.Clean(anchor.TextContent);
            var match = text.Match(name);
            if (!match.Success || match.Length != name.Length
                || !Uri.TryCreate(page, anchor.GetAttribute("href"), out var link))
            {
                continue;
            }

            var around = PageText.Clean((anchor.Closest("li, td, p") ?? anchor).TextContent);
            if (exclude is not null && (exclude.IsMatch(link.AbsoluteUri) || exclude.IsMatch(around)))
            {
                continue;
            }

            var isReleasePage = releasePage?.IsMatch(link.AbsolutePath) == true;
            var licensed = LooksLikeLicensePage(link);
            var file = isReleasePage ? null
                : licensed ? definition.LicensePages.Select(l => LicensePageLink.Resolve(l, link)).FirstOrDefault(u => u is not null)
                : link;
            releases.Add(new ListedRelease(
                name,
                Year(match.Groups["year"].Value),
                Month(match.Groups["month"].Value),
                match.Groups["stated"] is { Success: true } stated ? Year(stated.Value) : null,
                Date(published?.Match(around).Groups["date"].Value),
                page,
                link,
                file,
                licensed));
        }

        // Two files under one name are told apart by their addresses.
        return [.. releases.DistinctBy(x => x.Link).GroupBy(x => x.Name)
            .SelectMany(g => g.Count() == 1 ? g.AsEnumerable() : g.Select(x => x with { Name = $"{x.Name} [{x.Link.PathAndQuery}]" }))];
    }

    // Anything that looks like a license page but has no known form is never taken for the file itself.
    private static bool LooksLikeLicensePage(Uri link) =>
        link.PathAndQuery.Contains("license", StringComparison.OrdinalIgnoreCase)
        || link.Query.Contains("file=", StringComparison.OrdinalIgnoreCase);

    private static int Year(string value)
    {
        var year = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return year < 100 ? 2000 + year : year;
    }

    private static int? Month(string value) =>
        DateOnly.TryParseExact(value, ["MMMM", "MMM"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.Month : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, ["M/d/yyyy", "M/d/yy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
}
