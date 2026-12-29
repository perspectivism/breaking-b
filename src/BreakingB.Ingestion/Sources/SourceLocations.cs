namespace BreakingB.Ingestion.Sources;

/// <summary>What a candidate landing page for a dataset turned out to be (AI-15).</summary>
/// <param name="Status">proposed, held or rejected.</param>
public sealed record LocationVerdict(string Status, string Reason)
{
    public bool Proposed => Status == "proposed";
}

/// <summary>
/// Checks a candidate for a dataset's moved landing page (AI-15) before it is proposed: an official CMS page over HTTPS
/// (ING-02), not a license or user agreement page (ING-20, ING-21), that lists releases of this dataset the way the
/// dataset's source definition reads them (ING-11). A page passing every check is only proposed; an Admin approves it
/// as a source definition change (ING-17), and its files then go through the normal pipeline.
/// </summary>
public static class SourceLocations
{
    /// <summary>Whether a candidate is on the official-host allowlist, so it may be fetched at all.</summary>
    public static bool Official(Uri page) => Definitions.Hosts.Allows(page);

    /// <summary>
    /// Whether a candidate is on the official site the dataset is published on: a CMS dataset never moves to a Medicare
    /// contractor's site, nor a contractor's to CMS's (ING-02).
    /// </summary>
    public static bool OwnSite(SourceDefinition definition, Uri page) =>
        Official(page) && (definition.LandingPages.Any(l => new Uri(l).IdnHost.Equals(page.IdnHost, StringComparison.OrdinalIgnoreCase))
            // The Government Publishing Office publishes the Federal Register's documents.
            || (definition.Catalog == CatalogFormat.FederalRegister && page.IdnHost.Equals("www.govinfo.gov", StringComparison.OrdinalIgnoreCase)));

    /// <summary>The verdict on a candidate page Breaking B fetched; <paramref name="html"/> is null when it was not a web page.</summary>
    public static LocationVerdict Check(SourceDefinition definition, Uri page, string? html)
    {
        if (!OwnSite(definition, page))
        {
            return new("rejected", "Not an official page over HTTPS on the site the dataset is published on.");
        }

        // A catalog is where its datasets are listed; a web page is never taken in its place (ADR 0043).
        if (definition.Catalog != CatalogFormat.Html)
        {
            return new("rejected", $"{definition.Title} is listed in {(definition.Catalog == CatalogFormat.Dcat ? "a data catalog" : "the Federal Register")}, not on a web page.");
        }

        if (Discovery.LooksLikeLicensePage(page) || page.PathAndQuery.Contains("agreement", StringComparison.OrdinalIgnoreCase))
        {
            return new("held", "The page is a license or user agreement page; it is never accepted.");
        }

        if (html is null)
        {
            return new("rejected", "The page is not a web page.");
        }

        var listed = Discovery.Read(definition, page, html);
        if (listed.Count == 0)
        {
            return new("rejected", $"The page lists no releases of {definition.Title}.");
        }

        // A file behind a license page the definition does not know how to read is never taken (ING-21).
        if (listed.Any(r => r.NeedsLicense && r.File is null))
        {
            return new("held", "Its files are behind a license or user agreement page this dataset's definition does not cover.");
        }

        return new("proposed", $"The page lists {listed.Count} releases of {definition.Title}.");
    }
}
