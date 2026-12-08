using System.Net;
using System.Security.Cryptography;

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

public sealed record DownloadedFile(Uri Address, string Sha256, long Length, DateTimeOffset RetrievedAt);

/// <summary>
/// Fetches files from official hosts only, politely (ING-02, ING-09, ING-21). The client must not
/// follow redirects itself, so that every hop is checked.
/// </summary>
public sealed class Downloader(HttpClient client, OfficialHosts hosts, TimeProvider time)
{
    public const string UserAgent = "BreakingB/0.0 (+https://github.com/perspectivism/breaking-b)";

    private const int Attempts = 4;
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    private DateTimeOffset _nextRequest = DateTimeOffset.MinValue;

    public static HttpClient CreateClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };

    /// <summary>Writes the file to <paramref name="destination"/>, an empty seekable stream.</summary>
    public async Task<DownloadedFile> DownloadAsync(
        Uri address, ExpectedFile expected, Stream destination, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            string problem;
            TimeSpan? asked = null;
            try
            {
                using var response = await SendAsync(address, cancellationToken);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    throw new DownloadException(DownloadFailure.Gone, $"{address} returned {(int)response.StatusCode}.");
                }

                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return await SaveAsync(response, expected, destination, cancellationToken);
                }

                problem = $"{address} returned {(int)response.StatusCode}";
                if (!IsTransient(response.StatusCode))
                {
                    throw new DownloadException(DownloadFailure.Unavailable, problem + ".");
                }

                asked = response.Headers.RetryAfter is { } retry ? retry.Delta ?? retry.Date - time.GetUtcNow() : null;
            }
            catch (Exception e) when (e is HttpRequestException or IOException
                || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                problem = $"{address} could not be read ({e.GetType().Name})";
            }

            var wait = asked is { } a && a > TimeSpan.Zero ? a : TimeSpan.FromSeconds(Math.Pow(4, attempt));
            if (attempt == Attempts || wait > LongestWait)
            {
                throw new DownloadException(DownloadFailure.Unavailable, $"{problem}; gave up after {attempt} attempts.");
            }

            await Task.Delay(wait, time, cancellationToken);
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;

    private async Task<HttpResponseMessage> SendAsync(Uri address, CancellationToken cancellationToken)
    {
        for (var hop = 0; hop <= MaximumRedirects; hop++)
        {
            if (!hosts.Allows(address))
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
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } location)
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
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            read = await body.ReadAsync(buffer, cancellationToken);
        }

        if (length < expected.MinimumBytes)
        {
            throw new DownloadException(DownloadFailure.WrongContent, "the file is smaller than expected");
        }

        return new DownloadedFile(
            response.RequestMessage!.RequestUri!, Convert.ToHexStringLower(hash.GetHashAndReset()), length, time.GetUtcNow());
    }
}
