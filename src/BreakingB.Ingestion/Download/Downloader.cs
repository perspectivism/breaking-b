using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace BreakingB.Ingestion.Download;

public enum DownloadFailure
{
    /// <summary>404 or 410: look for the file on its landing page again.</summary>
    Gone,

    /// <summary>The address, or one it redirects to, is not an official host.</summary>
    NotAllowed,

    /// <summary>The server answered with something else.</summary>
    WrongContent,

    /// <summary>Still failing after the retries.</summary>
    Unavailable,
}

public sealed class DownloadException(DownloadFailure failure, string message) : Exception(message)
{
    public DownloadFailure Failure { get; } = failure;
}

/// <summary>A file could not be written on this computer, such as on a full disk.</summary>
public sealed class StorageException(Exception inner) : Exception("The file could not be saved.", inner);

public sealed record DownloadedFile(
    Uri Address, string Sha256, long Length, DateTimeOffset RetrievedAt, string? ETag, DateTimeOffset? LastModified);

/// <summary>
/// Fetches files from official hosts only, politely (ING-02, ING-09, ING-21). The client must not
/// follow redirects itself, so that every hop is checked.
/// </summary>
public sealed class Downloader(HttpClient client, OfficialHosts hosts, TimeProvider time)
{
    public const string UserAgent = "BreakingB/0.0 (+https://github.com/perspectivism/breaking-b)";

    private const int Attempts = 4;
    private const int MaximumPageBytes = 5 * 1024 * 1024;

    // data.cms.gov's catalog was 18 MB on 2026-12-13; it lists every dataset on the site.
    private const int MaximumCatalogBytes = 64 * 1024 * 1024;
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    private DateTimeOffset _nextRequest = DateTimeOffset.MinValue;

    /// <summary>The day, for the pages a publisher keeps by year.</summary>
    internal DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    public static HttpClient CreateClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };

    /// <summary>Writes the file to <paramref name="destination"/>, an empty seekable stream.</summary>
    public async Task<DownloadedFile> DownloadAsync(
        Uri address, ExpectedFile expected, Stream destination, CancellationToken cancellationToken) =>
        (await DownloadIfChangedAsync(address, expected, destination, null, null, cancellationToken))!;

    /// <summary>As <see cref="DownloadAsync"/>, or null when the server says the file is still the one described.</summary>
    public Task<DownloadedFile?> DownloadIfChangedAsync(
        Uri address, ExpectedFile expected, Stream destination, string? etag, DateTimeOffset? lastModified, CancellationToken cancellationToken) =>
        GetAsync(
            address,
            request =>
            {
                if (etag is not null)
                {
                    request.Headers.TryAddWithoutValidation("If-None-Match", etag);
                }

                request.Headers.IfModifiedSince = lastModified;
            },
            async (response, limit) => response.StatusCode == HttpStatusCode.NotModified
                ? null
                : await SaveAsync(response, expected, destination, limit),
            cancellationToken);

    /// <summary>The text of a web page.</summary>
    public Task<string> ReadPageAsync(Uri address, CancellationToken cancellationToken) =>
        GetAsync(
            address,
            _ => { },
            async (response, limit) =>
            {
                if (response.Content.Headers.ContentType?.MediaType != "text/html")
                {
                    throw new DownloadException(DownloadFailure.WrongContent, $"{Named(address)} is not a web page.");
                }

                await using var body = await response.Content.ReadAsStreamAsync(limit);
                var buffer = new byte[MaximumPageBytes + 1];
                var length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, limit);
                return length <= MaximumPageBytes
                    ? Encoding.UTF8.GetString(buffer, 0, length)
                    : throw new DownloadException(DownloadFailure.WrongContent, $"{Named(address)} is too large.");
            },
            cancellationToken);

    /// <summary>A data catalog in JSON (ADR 0043), as its bytes.</summary>
    public Task<ReadOnlyMemory<byte>> ReadCatalogAsync(Uri address, CancellationToken cancellationToken) =>
        GetAsync(
            address,
            _ => { },
            async (response, limit) =>
            {
                if (response.Content.Headers.ContentType?.MediaType != "application/json")
                {
                    throw new DownloadException(DownloadFailure.WrongContent, $"{Named(address)} is not a JSON catalog.");
                }

                await using var body = await response.Content.ReadAsStreamAsync(limit);
                using var copy = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(buffer, limit)) > 0)
                {
                    if (copy.Length + read > MaximumCatalogBytes)
                    {
                        throw new DownloadException(DownloadFailure.WrongContent, $"{Named(address)} is too large.");
                    }

                    copy.Write(buffer, 0, read);
                }

                return (ReadOnlyMemory<byte>)copy.ToArray();
            },
            cancellationToken);

    private async Task<T> GetAsync<T>(
        Uri address, Action<HttpRequestMessage> prepare, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            string problem;
            TimeSpan? asked = null;

            // The client's own limit ends with the headers; this one covers the content too.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(client.Timeout);
            try
            {
                using var response = await SendAsync(address, prepare, limit.Token);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    throw new DownloadException(DownloadFailure.Gone, $"{Named(address)} returned {(int)response.StatusCode}.");
                }

                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotModified)
                {
                    return await read(response, limit.Token);
                }

                problem = $"{Named(address)} returned {(int)response.StatusCode}";
                if (!IsTransient(response.StatusCode))
                {
                    throw new DownloadException(DownloadFailure.Unavailable, problem + ".");
                }

                asked = response.Headers.RetryAfter is { } retry ? retry.Delta ?? retry.Date - time.GetUtcNow() : null;
            }
            catch (Exception e) when (e is HttpRequestException or IOException
                || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                problem = $"{Named(address)} could not be read ({e.GetType().Name})";
            }

            var wait = asked is { } a && a > TimeSpan.Zero ? a : TimeSpan.FromSeconds(Math.Pow(4, attempt));
            if (attempt == Attempts || wait > LongestWait)
            {
                throw new DownloadException(DownloadFailure.Unavailable, $"{problem}; gave up after {attempt} attempts.");
            }

            await Task.Delay(wait, time, cancellationToken);
        }
    }

    /// <summary>An address as a message says it: a long one, such as a search's, without what follows its path.</summary>
    internal static string Named(Uri address) => address.AbsoluteUri.Length > 150 ? address.GetLeftPart(UriPartial.Path) : address.AbsoluteUri;

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;

    private async Task<HttpResponseMessage> SendAsync(
        Uri address, Action<HttpRequestMessage> prepare, CancellationToken cancellationToken)
    {
        var first = address;
        for (var hop = 0; hop <= MaximumRedirects; hop++)
        {
            if (hop == 0 ? !hosts.Allows(address) : !hosts.AllowsRedirect(first, address))
            {
                throw new DownloadException(DownloadFailure.NotAllowed, $"{address.Host} is not an official host over HTTPS.");
            }

            var wait = _nextRequest - time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, time, cancellationToken);
            }

            _nextRequest = time.GetUtcNow() + Spacing;
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            prepare(request);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
            {
                return response;
            }

            response.Dispose();
            address = new Uri(address, location);
        }

        throw new DownloadException(DownloadFailure.Unavailable, "Too many redirects.");
    }

    private async Task<DownloadedFile> SaveAsync(
        HttpResponseMessage response, ExpectedFile expected, Stream destination, CancellationToken cancellationToken)
    {
        // A retry after a broken transfer starts over.
        destination.SetLength(0);

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        var read = await body.ReadAtLeastAsync(buffer, FileFormats.HeadLength, throwOnEndOfStream: false, cancellationToken);
        var mismatch = FileFormats.Mismatch(
            expected.Format,
            response.Content.Headers.ContentType?.MediaType,
            buffer.AsSpan(0, Math.Min(read, FileFormats.HeadLength)));
        if (mismatch is not null)
        {
            throw new DownloadException(DownloadFailure.WrongContent, mismatch);
        }

        long length = 0;
        while (read > 0)
        {
            length += read;
            if (length > expected.MaximumBytes)
            {
                throw new DownloadException(DownloadFailure.WrongContent, "the file is larger than expected");
            }

            hash.AppendData(buffer, 0, read);
            try
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            catch (IOException e)
            {
                // This computer's disk, not the publisher's server: another attempt would fail the same.
                throw new StorageException(e);
            }

            read = await body.ReadAsync(buffer, cancellationToken);
        }

        if (length < expected.MinimumBytes)
        {
            throw new DownloadException(DownloadFailure.WrongContent, "the file is smaller than expected");
        }

        return new DownloadedFile(
            response.RequestMessage!.RequestUri!,
            Convert.ToHexStringLower(hash.GetHashAndReset()),
            length,
            time.GetUtcNow(),
            response.Headers.ETag?.ToString(),
            response.Content.Headers.LastModified);
    }
}
