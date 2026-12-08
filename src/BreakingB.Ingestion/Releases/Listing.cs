using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Sources;

namespace BreakingB.Ingestion.Releases;

/// <summary>What a dataset's landing pages list now. Reads pages only; downloads no files.</summary>
internal static class Listing
{
    /// <summary>The releases, oldest first as far as the pages tell.</summary>
    public static async Task<IReadOnlyList<ListedRelease>> ReadAsync(Downloader downloader, SourceDefinition definition, CancellationToken cancellationToken)
    {
        var listed = new List<ListedRelease>();
        foreach (var page in definition.LandingPages.Select(p => new Uri(p)))
        {
            var found = Discovery.Read(definition, page, await downloader.ReadPageAsync(page, cancellationToken));
            if (found.Count == 0)
            {
                throw new DownloadException(DownloadFailure.WrongContent, $"{page} lists no releases.");
            }

            listed.AddRange(found);
        }

        // Pages list the newest first.
        return [.. listed.Index().OrderBy(x => x.Item.Year).ThenBy(x => x.Item.Month).ThenByDescending(x => x.Index).Select(x => x.Item)];
    }
}
