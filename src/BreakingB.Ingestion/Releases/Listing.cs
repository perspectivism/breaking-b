using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Sources;

namespace BreakingB.Ingestion.Releases;

/// <summary>What a dataset's landing pages list now. Reads pages only, also those of each release; downloads no files.</summary>
internal static class Listing
{
    /// <summary>The releases, oldest first as far as the pages tell.</summary>
    /// <param name="unread">Takes the pages with a row for a release the definition does not read.</param>
    public static async Task<IReadOnlyList<ListedRelease>> ReadAsync(
        Downloader downloader, SourceDefinition definition, CancellationToken cancellationToken, ICollection<Uri>? unread = null)
    {
        var listed = new List<ListedRelease>();
        foreach (var (page, mayBeEmpty) in definition.PagesIn(downloader.Today.Year))
        {
            foreach (var release in await ReadPageAsync(downloader, definition, page, mayBeEmpty, unread, cancellationToken))
            {
                listed.Add(await WithFileAsync(downloader, definition, release, cancellationToken));
            }
        }

        // Pages list the newest first.
        return [.. listed.Index().OrderBy(x => x.Item.Year).ThenBy(x => x.Item.Month).ThenBy(x => x.Item.Replaces).ThenByDescending(x => x.Index).Select(x => x.Item)];
    }

    /// <param name="mayBeEmpty">Whether a missing page, or one that lists nothing, is as expected: a new year's.</param>
    private static async Task<IReadOnlyList<ListedRelease>> ReadPageAsync(
        Downloader downloader, SourceDefinition definition, Uri page, bool mayBeEmpty, ICollection<Uri>? unread, CancellationToken cancellationToken)
    {
        string? html = null;
        IReadOnlyList<ListedRelease> found;
        try
        {
            found = definition.Catalog switch
            {
                CatalogFormat.Dcat => Discovery.ReadCatalog(definition, page, await downloader.ReadCatalogAsync(page, cancellationToken)),
                CatalogFormat.FederalRegister => Discovery.ReadNotices(definition, page, await downloader.ReadCatalogAsync(page, cancellationToken)),
                _ => Discovery.Read(definition, page, html = await downloader.ReadPageAsync(page, cancellationToken)),
            };
        }
        catch (DownloadException e) when (mayBeEmpty && e.Failure == DownloadFailure.Gone)
        {
            return [];
        }

        if (html is not null && Discovery.HasUnreadRow(definition, page, html, found))
        {
            unread?.Add(page);
            return found;
        }

        return found.Count > 0 || mayBeEmpty || (html is not null && Discovery.HasNothingNew(definition, html))
            ? found
            : throw new DownloadException(DownloadFailure.WrongContent, $"{Downloader.Named(page)} lists no releases.");
    }

    private static async Task<ListedRelease> WithFileAsync(
        Downloader downloader, SourceDefinition definition, ListedRelease release, CancellationToken cancellationToken)
    {
        if (definition.ReleasePage is null || !SourceDefinition.Pattern(definition.ReleasePage).IsMatch(release.Link.AbsolutePath)
            || !SourceLocations.OwnSite(definition, release.Link))
        {
            return release;
        }

        try
        {
            return Discovery.ReadReleasePage(definition, release, await downloader.ReadPageAsync(release.Link, cancellationToken));
        }
        catch (DownloadException e) when (e.Failure != DownloadFailure.Unavailable)
        {
            return release;
        }
    }
}
