using System.Text.RegularExpressions;

namespace BreakingB.Ai;

/// <summary>One location a hospital's price file index lists: its name, the page that links its file, and the file.</summary>
public sealed record PriceIndexEntry(string LocationName, Uri? SourcePage, Uri? File);

/// <summary>
/// A hospital's price file index (PS-11): the <c>cms-hpt.txt</c> file that hospital price transparency rules require at
/// the root of the website hosting a hospital's machine-readable file (45 CFR 180.50(d)(6), in force from January 1, 2024).
/// Each entry has <c>location-name</c>, <c>source-page-url</c>, <c>mrf-url</c>, <c>contact-name</c> and
/// <c>contact-email</c> lines, entries separated by a blank line (CMS, "Hospital Price Transparency TXT File Frequently
/// Asked Questions", updated August 29, 2024, and the field layout of CMS's TXT file generator, retrieved 2026-12-10).
/// A page the index lists for a location is that hospital's own publication.
/// </summary>
public static partial class PriceIndex
{
    public const string Path = "/cms-hpt.txt";

    /// <summary>Where a host's index is: the root of the website.</summary>
    public static Uri Of(Uri page) => new UriBuilder(Uri.UriSchemeHttps, page.Host) { Path = Path }.Uri;

    /// <summary>
    /// Reads the entries. Fetched text has its line breaks folded into spaces, so fields are found by their names; each
    /// <c>location-name</c> starts an entry. Addresses that are not absolute HTTPS are left out.
    /// </summary>
    public static IReadOnlyList<PriceIndexEntry> Parse(string text)
    {
        var entries = new List<PriceIndexEntry>();
        string? name = null;
        Uri? source = null, file = null;
        foreach (Match field in Field().Matches(text))
        {
            var key = field.Groups["key"].Value.ToLowerInvariant();
            var value = field.Groups["value"].Value.Trim();
            if (key == "location-name")
            {
                Add();
                (name, source, file) = (WebFindings.Clean(value), null, null);
            }
            else if (key == "source-page-url")
            {
                source = Address(value);
            }
            else if (key == "mrf-url")
            {
                file = Address(value);
            }
        }

        Add();
        return entries;

        void Add()
        {
            if (name is { Length: > 0 and <= 200 })
            {
                entries.Add(new PriceIndexEntry(name, source, file));
            }
        }
    }

    /// <summary>The entry that lists this page, as its source page or its file, for this provider; null when none does.</summary>
    public static PriceIndexEntry? Listing(IReadOnlyList<PriceIndexEntry> entries, Uri page, string? provider) =>
        entries.FirstOrDefault(e => (Same(e.SourcePage, page) || Same(e.File, page)) && (provider is null || WebFindings.SameProvider(e.LocationName, provider)));

    private static bool Same(Uri? listed, Uri page) => listed is not null && listed.AbsoluteUri == page.AbsoluteUri;

    private static Uri? Address(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps ? new UriBuilder(address) { Fragment = "" }.Uri : null;

    [GeneratedRegex(@"(?<key>location-name|source-page-url|mrf-url|contact-name|contact-email)\s*:\s*(?<value>.*?)(?=\s*(?:location-name|source-page-url|mrf-url|contact-name|contact-email)\s*:|\s*$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Field();
}
