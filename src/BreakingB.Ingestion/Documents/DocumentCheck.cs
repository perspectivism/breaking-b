using System.Security.Cryptography;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Releases;
using BreakingB.Ingestion.Storage;

namespace BreakingB.Ingestion.Documents;

/// <summary>Keeps the documents up to date (DOC-01). A problem with one leaves its last version in use and the others alone.</summary>
internal sealed class DocumentCheck(Downloader downloader, FileArchive archive, TimeProvider time)
{
    private static readonly ExpectedFile Expected = new(FileFormat.Pdf, 1000, 50 * 1024 * 1024);

    private static readonly ExpectedFile ExpectedPage = new(FileFormat.Html, 1000, 2 * 1024 * 1024);

    private string? _termsProblem;
    private bool _termsRead;

    public async Task RunAsync(DocumentStore store, DocumentList list, TimeSpan every, CancellationToken cancellationToken)
    {
        foreach (var document in list.Documents)
        {
            var now = time.GetUtcNow();
            if (await store.CheckedAtAsync(document.Id) > now - every)
            {
                continue;
            }

            try
            {
                await UpdateAsync(store, list, document, cancellationToken);
                await store.NoticeAsync(document.Id, await ModifierNoticeAsync(store, document));
                await store.MarkCheckedAsync(document.Id, now);
            }
            catch (Exception e) when (e is ContentException or DownloadException)
            {
                await store.NoticeAsync(document.Id, $"{document.Title} cannot be updated: {e.Message}");
            }
        }
    }

    private async Task UpdateAsync(DocumentStore store, DocumentList list, DocumentDefinition document, CancellationToken cancellationToken)
    {
        var current = await store.CurrentAsync(document.Id);
        var known = current?.ListVersion == list.Version ? current : null;

        // The payment modifiers are read while the file is in hand and CPT content is enabled (ADR 0021), and passages
        // that may hold Level I content keep their text (DOC-02); a version put in use before then is fetched again.
        var keepsCpt = await store.KeepsCptAsync();
        var reads = PaymentModifierReader.Reads(document.Id) && keepsCpt;
        var unread = reads && current is not null && !await store.HasReadingsAsync(document.Id);
        var withheld = keepsCpt && current is not null && await store.WithholdsTextAsync(document.Id);
        var again = unread || withheld;
        var (file, content) = document.Url is { } url
            ? await DownloadAsync(list, new Uri(url), document.Part is null ? Expected : ExpectedPage, again ? null : known, cancellationToken)
            : await FromReleaseAsync(store, document, cancellationToken);
        if (file is null || (file.Sha256 == known?.Sha256 && !again))
        {
            return;
        }

        var lines = document.Part is { } part ? DocumentText.Page(content!, part, document.Title) : DocumentText.Read(content!, document.Title);
        var chunks = Chunk.Split(lines, document.Sections);
        if (chunks.Count == 0)
        {
            throw new ContentException("no numbered sections were found.");
        }

        var readings = reads ? PaymentModifierReader.Read(document.Id, chunks) : [];
        if (file.Sha256 == known?.Sha256)
        {
            // The same file: the version in use gets what it lacks, so nothing reads as changed (AI-06).
            if (withheld)
            {
                await store.KeepTextAsync(document.Id, chunks);
            }

            if (unread)
            {
                await store.AddReadingsAsync(document.Id, readings);
            }

            return;
        }

        // A manual opens with the revision of the whole.
        var revision = document.Sections ? lines.FirstOrDefault(l => l.Text.StartsWith("(Rev", StringComparison.Ordinal))?.Text.Trim('(', ')') : null;
        await store.ReplaceAsync(document, file with { PublisherVersion = file.PublisherVersion ?? revision }, chunks, list, readings, keepsCpt);
    }

    // The Admins hear of payment modifiers to confirm, or that CMS changed, until they confirm them (ADR 0021). The
    // confirmed ones keep pricing meanwhile. The notice names no modifier: they are CPT content.
    private static async Task<string?> ModifierNoticeAsync(DocumentStore store, DocumentDefinition document) =>
        PaymentModifierReader.Reads(document.Id) && await store.KeepsCptAsync() && await store.UnconfirmedModifiersAsync(document.Id) is > 0 and var count
            ? $"{document.Title}: {count} payment {(count == 1 ? "list waits" : "lists wait")} for an Admin, new or changed by Medicare. On the CPT content page, see what each says and choose Use Medicare's lists and save."
            : null;

    private async Task<(DocumentFile?, byte[]?)> DownloadAsync(DocumentList list, Uri address, ExpectedFile expected, DocumentVersion? known, CancellationToken cancellationToken)
    {
        await CheckTermsAsync(list, cancellationToken);
        using var content = new MemoryStream();
        var modified = known?.LastModified is { } m ? new DateTimeOffset(m, TimeSpan.Zero) : (DateTimeOffset?)null;
        var file = await downloader.DownloadIfChangedAsync(address, expected, content, known?.Etag, modified, cancellationToken);
        return file is null
            ? (null, null)
            : (new DocumentFile(file.Address.AbsoluteUri, null, null, file.Sha256, file.Length, file.ETag, file.LastModified, file.RetrievedAt), content.ToArray());
    }

    // The release's own terms were checked when it was retrieved.
    private async Task<(DocumentFile?, byte[]?)> FromReleaseAsync(DocumentStore store, DocumentDefinition document, CancellationToken cancellationToken)
    {
        if (await store.SourceAsync(document.Dataset!) is not { } source || !archive.Has(source.ArchivedSha256))
        {
            return (null, null);
        }

        using var zip = new SourceArchive(archive.Open(source.ArchivedSha256));
        var member = zip.Find(document.Member!);
        using var content = new MemoryStream();
        await using (var stream = zip.Open(member))
        {
            await stream.CopyToAsync(content, cancellationToken);
        }

        var bytes = content.ToArray();
        var retrieved = new DateTimeOffset(source.RetrievedAt, TimeSpan.Zero);
        return (new DocumentFile(source.Url, member, source.Release, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, null, null, retrieved), bytes);
    }

    private async Task CheckTermsAsync(DocumentList list, CancellationToken cancellationToken)
    {
        if (!_termsRead)
        {
            var page = list.Terms.Permits ? PageText.Main(await downloader.ReadPageAsync(new Uri(list.Terms.Source), cancellationToken), list.Terms.Part) : null;
            _termsProblem = page?.Contains(PageText.Clean(list.Terms.Quote), StringComparison.OrdinalIgnoreCase) == true
                ? null
                : $"the terms at {list.Terms.Source} are not verified, or have changed.";
            _termsRead = true;
        }

        if (_termsProblem is not null)
        {
            throw new ContentException(_termsProblem);
        }
    }
}
