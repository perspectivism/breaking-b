using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using BreakingB.Ingestion.Download;

namespace BreakingB.Ingestion.Sources;

/// <summary>A release as its page lists it.</summary>
/// <param name="Link">The address on the page: the file, its license page, or a page for the release.</param>
/// <param name="File">The file, or null when the link is to a page or is not a form Breaking B knows.</param>
/// <param name="Month">The month in the link, when it names one.</param>
/// <param name="StatedYear">The year the link says the data is for, when it says so.</param>
/// <param name="NeedsLicense">Whether the file needs an accepted license: its link goes through a license page, or its terms say so.</param>
public sealed record ListedRelease(
    string Name, int Year, int? Month, int? StatedYear, DateOnly? Published, Uri LandingPage, Uri Link, Uri? File, bool NeedsLicense)
{
    /// <summary>For one part of a release published as several files, the whole it is part of.</summary>
    public string? PartOf { get; init; }

    /// <summary>
    /// How it ranks among releases that replace the one for the same period, so the higher is listed later: 0 for none, 1
    /// for a <c>replaces</c> group without a number, and one more than its number otherwise (<see cref="LinkRule.Text"/>).
    /// </summary>
    public int Replaces { get; init; }

    /// <summary>For a replacing release, the day its page says it takes effect (<see cref="LinkRule.StartsOn"/>).</summary>
    public DateOnly? StartsOn { get; init; }
}

/// <summary>Finds releases on landing pages, so moved and renamed files are still found (ING-11).</summary>
public static class Discovery
{
    // A name reaches people and calling agents as a label, outside sourceText, so it keeps to a short, plain shape (MCP-02).
    private static readonly Regex Label = new(@"^[\p{L}\p{N} ().,/:'&–-]{1,80}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Path = new("^[A-Za-z0-9/._?=&-]{1,120}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The releases a page lists, in page order. Empty means the page is not as expected.</summary>
    public static IReadOnlyList<ListedRelease> Read(SourceDefinition definition, Uri page, string html)
    {
        var text = SourceDefinition.Pattern(definition.Links.Text);
        var exclude = definition.Links.Exclude is { } e ? SourceDefinition.Pattern(e) : null;
        var published = definition.Links.Published is { } p ? SourceDefinition.Pattern(p) : null;
        var effective = definition.Links.Effective is { } f ? SourceDefinition.Pattern(f) : null;
        var heading = definition.Links.Heading is { } h ? SourceDefinition.Pattern(h) : null;
        var address = definition.Links.Address is { } a ? SourceDefinition.Pattern(a) : null;
        var releasePage = definition.ReleasePage is { } r ? SourceDefinition.Pattern(r) : null;
        var row = definition.Links.Row is { } w ? SourceDefinition.Pattern(w) : null;

        // Each link's nearest heading above it, in document order: a heading, or bold words the heading pattern matches, as
        // a page labels its older periods.
        var document = new HtmlParser().ParseDocument(html);
        var headings = new Dictionary<IElement, string>();
        var above = "";
        foreach (var element in document.All)
        {
            if (element.LocalName is "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
                || (element.LocalName is "strong" or "b" && heading?.IsMatch(PageText.Clean(element.TextContent)) == true))
            {
                above = PageText.Clean(element.TextContent);
            }
            else if (element.LocalName == "a")
            {
                headings[element] = above;
            }
        }

        var releases = new List<ListedRelease>();
        foreach (var anchor in document.QuerySelectorAll("a[href]"))
        {
            var linkText = PageText.Clean(anchor.TextContent);
            var match = text.Match(linkText);
            if (!match.Success || match.Length != linkText.Length || (definition.Links.Name is null && !Label.IsMatch(linkText))
                || !Uri.TryCreate(page, anchor.GetAttribute("href"), out var found))
            {
                continue;
            }

            var link = Secure(page, found);

            var around = PageText.Clean((anchor.Closest(row is null ? "li, td, p" : "tr") ?? anchor).TextContent);
            if (row?.IsMatch(around) == false)
            {
                continue;
            }

            if (exclude is not null && (exclude.IsMatch(link.AbsoluteUri) || exclude.IsMatch(around)))
            {
                continue;
            }

            // The year and month from the link text, or else from the date it takes effect, or else from the heading above
            // it, or else from the address.
            var inAddress = address?.Match(link.PathAndQuery);
            var dated = match.Groups["year"].Success ? match
                : effective?.Match(around) is { Success: true } takesEffect ? takesEffect
                : heading?.Match(headings.GetValueOrDefault(anchor, "")) is { Success: true } underHeading && underHeading.Groups["year"].Success ? underHeading
                : inAddress is { Success: true } && inAddress.Groups["year"].Success ? inAddress
                : null;
            if (dated is not { Success: true } || (address is not null && inAddress is not { Success: true }))
            {
                continue;
            }

            var (year, month) = (Year(dated.Groups["year"].Value), Month(dated.Groups["month"].Value) ?? FirstMonth(dated.Groups["quarter"].Value));
            string? Fill(string? template) => template is null ? null : PageText.Clean(LinkRule.Placeholder.Replace(template, m => m.Groups["group"].Value switch
            {
                "quarter" when month is { } first => ((first + 2) / 3).ToString(CultureInfo.InvariantCulture),
                var g => new[] { match, dated, inAddress }.Select(x => x?.Groups[g]).FirstOrDefault(x => x is { Success: true })?.Value ?? "",
            }));
            var name = Fill(definition.Links.Name) ?? linkText;
            if (!Label.IsMatch(name))
            {
                continue;
            }

            var isReleasePage = releasePage?.IsMatch(link.AbsolutePath) == true;
            releases.Add(new ListedRelease(
                name,
                year,
                month,
                match.Groups["stated"] is { Success: true } stated ? Year(stated.Value) : null,
                Date(published?.Match(around).Groups["date"].Value),
                page,
                link,
                isReleasePage ? null : FileOf(definition, link),
                !isReleasePage && NeedsLicense(definition, link))
            {
                PartOf = Fill(definition.Links.PartOf),
                Replaces = match.Groups["replaces"] is { Success: true } replaces
                    ? 1 + (int.TryParse(string.Concat(replaces.Value.Where(char.IsAsciiDigit)), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)
                    : 0,
            });
        }

        // Two files under one name are told apart by their paths, or where a path is not plain, by a short hash of
        // it: either way the same file keeps the same name from one run to the next.
        return [.. releases.DistinctBy(x => x.Link).GroupBy(x => x.Name)
            .SelectMany(g => g.Count() == 1 ? g.AsEnumerable() : g.Select(x => x with
            {
                Name = $"{x.Name} [{(Path.IsMatch(x.Link.PathAndQuery) ? x.Link.PathAndQuery : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(x.Link.AbsoluteUri)))[..12])}]",
            }))];
    }

    /// <summary>
    /// Whether a page that lists no release is as expected all the same: a list of everything a publisher issues, which has
    /// links of the form the definition describes, none of them in a row it looks for (<see cref="LinkRule.Row"/>).
    /// </summary>
    public static bool HasNothingNew(SourceDefinition definition, string html)
    {
        var text = SourceDefinition.Pattern(definition.Links.Text);
        return definition.Links.Row is not null && new HtmlParser().ParseDocument(html).QuerySelectorAll("tr a[href]")
            .Select(a => PageText.Clean(a.TextContent)).Any(t => text.Match(t) is { Success: true } match && match.Length == t.Length);
    }

    /// <summary>
    /// Whether a page has a row the definition looks for (<see cref="LinkRule.Row"/>) that gave none of the releases found on
    /// it: something was published, in a form the definition does not read.
    /// </summary>
    public static bool HasUnreadRow(SourceDefinition definition, Uri page, string html, IReadOnlyList<ListedRelease> found)
    {
        if (definition.Links.Row is null)
        {
            return false;
        }

        var row = SourceDefinition.Pattern(definition.Links.Row);
        var exclude = definition.Links.Exclude is { } e ? SourceDefinition.Pattern(e) : null;
        var links = found.Select(r => r.Link).ToHashSet();
        return new HtmlParser().ParseDocument(html).QuerySelectorAll("tr").Any(r =>
            PageText.Clean(r.TextContent) is var text && row.IsMatch(text) && exclude?.IsMatch(text) != true
            && !r.QuerySelectorAll("a[href]").Any(a => Uri.TryCreate(page, a.GetAttribute("href"), out var link) && links.Contains(Secure(page, link))));
    }

    /// <summary>
    /// The releases a search of the Federal Register lists (ADR 0078): each document whose whole title the link text matches,
    /// with its page as the link, its text on govinfo.gov as the file, and the day it was published. Empty means the answer
    /// is not as expected; a malformed one throws <see cref="DownloadException"/>.
    /// </summary>
    public static IReadOnlyList<ListedRelease> ReadNotices(SourceDefinition definition, Uri page, ReadOnlyMemory<byte> json)
    {
        var text = SourceDefinition.Pattern(definition.Links.Text);
        var exclude = definition.Links.Exclude is { } e ? SourceDefinition.Pattern(e) : null;
        using var answer = ParseCatalog(page, json);
        if (answer.RootElement.ValueKind != JsonValueKind.Object || !answer.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var releases = new List<ListedRelease>();
        foreach (var notice in results.EnumerateArray())
        {
            var title = PageText.Clean(StringOf(notice, "title") ?? string.Empty);
            var match = text.Match(title);
            if (!match.Success || match.Length != title.Length || !match.Groups["year"].Success || exclude?.IsMatch(title) == true
                || !Uri.TryCreate(StringOf(notice, "html_url"), UriKind.Absolute, out var link) || link.Scheme != Uri.UriSchemeHttps || link.IdnHost != FederalRegister
                || FederalRegisterPdf.Match(StringOf(notice, "pdf_url") ?? string.Empty) is not { Success: true } pdf)
            {
                continue;
            }

            var name = definition.Links.Name is { } template
                ? PageText.Clean(LinkRule.Placeholder.Replace(template, m => match.Groups[m.Groups["group"].Value].Value))
                : title;
            if (!Label.IsMatch(name))
            {
                continue;
            }

            releases.Add(new ListedRelease(
                name, Year(match.Groups["year"].Value), null, null, Date(StringOf(notice, "publication_date")), page, link,
                new Uri($"{pdf.Groups["folder"].Value}/html/{pdf.Groups["number"].Value}.htm"), NeedsLicense: false));
        }

        // A correction published under the notice's own title is a second release of the year, told apart by its number.
        return [.. releases.DistinctBy(r => r.File).GroupBy(r => r.Name)
            .SelectMany(g => g.Count() == 1 ? g.AsEnumerable() : g.Select(r => r with { Name = $"{r.Name} [{System.IO.Path.GetFileNameWithoutExtension(r.File!.AbsolutePath)}]" }))];
    }

    private const string FederalRegister = "www.federalregister.gov";

    // The Government Publishing Office keeps each document's PDF and its text side by side, under one number, such as
    // 2026-23601, or C1-2026-23601 for the Federal Register's own correction of it.
    private static readonly Regex FederalRegisterPdf = new(
        @"^(?<folder>https://www\.govinfo\.gov/content/pkg/FR-\d{4}-\d{2}-\d{2})/pdf/(?<number>[A-Z0-9]{1,8}(-\d{1,8}){1,2})\.pdf$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static JsonDocument ParseCatalog(Uri page, ReadOnlyMemory<byte> json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new DownloadException(DownloadFailure.WrongContent, $"{Downloader.Named(page)} is not a JSON catalog.");
        }
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// The releases a Data Catalog Vocabulary (DCAT) catalog lists (ADR 0043): each dataset whose whole title the link
    /// text matches, with the address of its CSV distribution as its file and its modified date as published. Empty means
    /// the catalog is not as expected; a malformed one throws <see cref="DownloadException"/>.
    /// </summary>
    public static IReadOnlyList<ListedRelease> ReadCatalog(SourceDefinition definition, Uri page, ReadOnlyMemory<byte> json)
    {
        var text = SourceDefinition.Pattern(definition.Links.Text);
        var exclude = definition.Links.Exclude is { } e ? SourceDefinition.Pattern(e) : null;
        using (var catalog = ParseCatalog(page, json))
        {
            if (catalog.RootElement.ValueKind != JsonValueKind.Object || !catalog.RootElement.TryGetProperty("dataset", out var datasets) || datasets.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var releases = new List<ListedRelease>();
            foreach (var dataset in datasets.EnumerateArray())
            {
                var title = PageText.Clean(StringOf(dataset, "title") ?? string.Empty);
                var match = text.Match(title);
                if (!match.Success || match.Length != title.Length || !match.Groups["year"].Success)
                {
                    continue;
                }

                // The one CSV distribution, by its format or media type; a dataset with none or several is skipped.
                var files = dataset.TryGetProperty("distribution", out var distributions) && distributions.ValueKind == JsonValueKind.Array
                    ? distributions.EnumerateArray()
                        .Where(d => d.ValueKind == JsonValueKind.Object
                            && (string.Equals(StringOf(d, "format"), "CSV", StringComparison.OrdinalIgnoreCase) || StringOf(d, "mediaType") == "text/csv"))
                        .Select(d => Uri.TryCreate(StringOf(d, "downloadURL"), UriKind.Absolute, out var u) ? Secure(page, u) : null)
                        .Distinct()
                        .ToList()
                    : [];
                if (files is not [{ } link] || (exclude is not null && (exclude.IsMatch(link.AbsoluteUri) || exclude.IsMatch(title))))
                {
                    continue;
                }

                var (year, month) = (Year(match.Groups["year"].Value), Month(match.Groups["month"].Value));
                var name = definition.Links.Name is { } template
                    ? PageText.Clean(LinkRule.Placeholder.Replace(template, m => match.Groups[m.Groups["group"].Value].Value))
                    : title;
                if (!Label.IsMatch(name))
                {
                    continue;
                }

                var published = DateOnly.TryParseExact(StringOf(dataset, "modified"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var modified) ? modified : (DateOnly?)null;
                releases.Add(new ListedRelease(
                    name, year, month, match.Groups["stated"] is { Success: true } stated ? Year(stated.Value) : null, published, page, link, link, NeedsLicense: false));
            }

            return [.. releases.DistinctBy(r => r.Link).GroupBy(r => r.Name).Where(g => g.Count() == 1).SelectMany(g => g)];
        }
    }

    /// <summary>
    /// The release with the one file its own page links under its name, or with the text <see cref="LinkRule.FileText"/>
    /// describes. Without one, its file stays unknown.
    /// </summary>
    public static ListedRelease ReadReleasePage(SourceDefinition definition, ListedRelease release, string html)
    {
        var published = definition.Links.Published is { } p ? SourceDefinition.Pattern(p) : null;
        var fileText = definition.Links.FileText is { } f ? SourceDefinition.Pattern($"^(?:{f})$") : null;
        var document = new HtmlParser().ParseDocument(html);
        var startsOn = definition.Links.StartsOn is { } s && release.Replaces > 0
            ? Date(SourceDefinition.Pattern(s).Match(PageText.Clean(document.QuerySelector("main")?.TextContent ?? "")).Groups["date"].Value)
            : null;
        var links = document.QuerySelectorAll("main a[href]")
            .Where(a => fileText?.IsMatch(PageText.Clean(a.TextContent)) ?? Names(PageText.Clean(a.TextContent), release.Name))
            .Select(a => (Text: PageText.Clean(a.TextContent), Link: Uri.TryCreate(release.Link, a.GetAttribute("href"), out var link) ? Secure(release.Link, link) : release.Link))
            .Where(a => !SourceDefinition.Pattern(definition.ReleasePage!).IsMatch(a.Link.AbsolutePath))
            .DistinctBy(a => a.Link).ToList();
        return links is [var (text, link)]
            ? release with
            {
                Link = link,
                File = FileOf(definition, link),
                NeedsLicense = NeedsLicense(definition, link),
                Published = Date(published?.Match(text).Groups["date"].Value) ?? release.Published,
                StartsOn = startsOn,
            }
            : release with { StartsOn = startsOn };
    }

    // The text starts with the name and goes on, if at all, with something other than a letter or digit: RVU27AR's link
    // does not name RVU27A.
    private static bool Names(string text, string name) =>
        text.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (text.Length == name.Length || !char.IsLetterOrDigit(text[name.Length]));

    // Some pages still write plain HTTP addresses for their own host, such as a license page; those are read over HTTPS
    // like the page itself. Any other plain HTTP address stays as written, so the fetcher refuses it (ING-02).
    private static Uri Secure(Uri page, Uri link) =>
        link.Scheme == Uri.UriSchemeHttp && link.IsDefaultPort && link.UserInfo.Length == 0
            && page.Scheme == Uri.UriSchemeHttps && link.IdnHost.Equals(page.IdnHost, StringComparison.OrdinalIgnoreCase)
            ? new UriBuilder(link) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri
            : link;

    private static Uri? FileOf(SourceDefinition definition, Uri link) =>
        LooksLikeLicensePage(link) ? definition.LicensePages.Select(l => LicensePageLink.Resolve(l, link)).FirstOrDefault(u => u is not null) : link;

    private static bool NeedsLicense(SourceDefinition definition, Uri link) => LooksLikeLicensePage(link) || definition.Terms.LicenseRequired;

    // Anything that looks like a license page but has no known form is never taken for the file itself.
    internal static bool LooksLikeLicensePage(Uri link) =>
        link.PathAndQuery.Contains("license", StringComparison.OrdinalIgnoreCase)
        || link.Query.Contains("file=", StringComparison.OrdinalIgnoreCase);

    private static int Year(string value)
    {
        var year = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return year < 100 ? 2000 + year : year;
    }

    private static int? Month(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 12 ? number
        : DateOnly.TryParseExact(value.TrimEnd('.'), ["MMMM", "MMM"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.Month
        : null;

    private static int? FirstMonth(string quarter) =>
        quarter.Length == 1 && "ABCD1234".IndexOf(char.ToUpperInvariant(quarter[0]), StringComparison.Ordinal) is >= 0 and var i ? 1 + (3 * (i % 4)) : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, ["M/d/yyyy", "M/d/yy", "MMMM d, yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
}
