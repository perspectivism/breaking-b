using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using BreakingB.Ingestion.Download;
using Xunit;

namespace BreakingB.Ingestion.Tests;

[Trait("Req", "ING-21")]
public sealed class DownloaderTests
{
    private static readonly Uri Address = new("https://www.cms.gov/files/zip/a.zip");
    private static readonly byte[] Zip = [.. "PK\u0003\u0004"u8, .. new byte[2000]];

    [Fact]
    [Trait("Req", "ING-09")]
    public async Task Saves_the_file_with_its_checksum_and_says_who_is_asking()
    {
        var site = new Site(_ => Ok(Zip));
        using var saved = new MemoryStream();
        var file = await site.DownloadAsync(saved);
        Assert.Equal(Zip, saved.ToArray());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Zip)), file.Sha256);
        Assert.Equal(Zip.Length, file.Length);
        Assert.Contains("github.com/perspectivism/breaking-b", site.Requests.Single().Headers.UserAgent.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task Missing_file_is_reported_at_once_for_rediscovery(HttpStatusCode status)
    {
        var site = new Site(_ => new HttpResponseMessage(status));
        Assert.Equal(DownloadFailure.Gone, await site.FailAsync());
        Assert.Single(site.Requests);
    }

    // Such as a search's, which would fill the screen.
    [Fact]
    [Trait("Req", "ING-14")]
    public async Task A_long_address_is_named_without_its_query()
    {
        var site = new Site(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var downloader = new Downloader(new HttpClient(site), site.Hosts, site.Time);
        Assert.Equal("https://www.cms.gov/a?file=b returned 404.", await FailAsync("https://www.cms.gov/a?file=b"));
        Assert.Equal("https://www.cms.gov/a returned 404.", await FailAsync("https://www.cms.gov/a?file=" + new string('b', 200)));

        async Task<string> FailAsync(string address) =>
            (await Assert.ThrowsAsync<DownloadException>(() => downloader.ReadPageAsync(new Uri(address), TestContext.Current.CancellationToken))).Message;
    }

    // It says nothing about the publisher's server, so the address is not blamed and the file not asked for again.
    [Fact]
    [Trait("Req", "ING-14")]
    public async Task A_full_disk_is_not_the_servers_failure()
    {
        var site = new Site(_ => Ok(Zip));
        await Assert.ThrowsAsync<StorageException>(() => site.DownloadAsync(new FullDisk()));
        Assert.Single(site.Requests);
    }

    private sealed class FullDisk : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("No space left on device");
    }

    [Fact]
    public async Task Transient_failure_is_retried_with_backoff()
    {
        var site = new Site(n => n < 3 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Ok(Zip));
        await site.DownloadAsync(new MemoryStream());
        Assert.Equal([TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(16)], site.Time.Waits);
    }

    [Fact]
    public async Task Retry_after_is_honored()
    {
        var site = new Site(n =>
        {
            if (n > 1)
            {
                return Ok(Zip);
            }

            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return response;
        });
        await site.DownloadAsync(new MemoryStream());
        Assert.Equal([TimeSpan.FromSeconds(90)], site.Time.Waits);
    }

    [Fact]
    public async Task Persistent_failure_gives_up()
    {
        var site = new Site(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        Assert.Equal(DownloadFailure.Unavailable, await site.FailAsync());
        Assert.Equal(4, site.Requests.Count);
    }

    [Fact]
    public async Task Stalled_transfer_starts_over()
    {
        var site = new Site(n => n == 1 ? Ok(new StreamContent(new StalledStream())) : Ok(Zip)) { Timeout = TimeSpan.FromMilliseconds(200) };
        using var saved = new MemoryStream();
        await site.DownloadAsync(saved).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(Zip, saved.ToArray());
    }

    [Fact]
    public async Task Broken_transfer_starts_over()
    {
        var site = new Site(n => n == 1 ? Ok(new StreamContent(new BrokenStream(Zip))) : Ok(Zip));
        using var saved = new MemoryStream();
        await site.DownloadAsync(saved);
        Assert.Equal(Zip, saved.ToArray());
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html>License</html>", "text/html")]
    [InlineData("\n <html><body>Error</body></html>", "application/zip")]
    [InlineData("not an archive", "application/zip")]
    public async Task Page_instead_of_the_file_is_refused_without_saving(string body, string type)
    {
        var site = new Site(_ => Ok(System.Text.Encoding.UTF8.GetBytes(body), type));
        using var saved = new MemoryStream();
        Assert.Equal(DownloadFailure.WrongContent, await site.FailAsync(saved));
        Assert.Equal(0, saved.Length);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(100_000)]
    public async Task Implausible_size_is_refused(int size)
    {
        var site = new Site(_ => Ok([.. Zip[..4], .. new byte[size]]));
        Assert.Equal(DownloadFailure.WrongContent, await site.FailAsync());
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public async Task Redirect_to_another_host_is_never_requested()
    {
        var site = new Site(_ => Redirect("https://example.com/a.zip"));
        Assert.Equal(DownloadFailure.NotAllowed, await site.FailAsync());
        Assert.Single(site.Requests);
    }

    [Fact]
    [Trait("Req", "ING-02")]
    public async Task Redirect_to_another_official_host_is_followed_only_where_allowed()
    {
        // A dataset's files come from the site it is published on; a mapping pack's from GitHub's other hosts too.
        var site = new Site(n => n == 1 ? Redirect("https://medicare.fcso.com/a.zip") : Ok(Zip)) { Hosts = new(["medicare.fcso.com", "www.cms.gov"]) };
        Assert.Equal(DownloadFailure.NotAllowed, await site.FailAsync());
        Assert.Single(site.Requests);

        var across = new Site(n => n == 1 ? Redirect("https://medicare.fcso.com/a.zip") : Ok(Zip)) { Hosts = new(["medicare.fcso.com", "www.cms.gov"], acrossHosts: true) };
        Assert.Equal("medicare.fcso.com", (await across.DownloadAsync(new MemoryStream())).Address.Host);
    }

    [Fact]
    public async Task Redirect_on_the_same_host_is_followed_after_a_pause()
    {
        var site = new Site(n => n == 1 ? Redirect("/files/zip/b.zip") : Ok(Zip));
        var file = await site.DownloadAsync(new MemoryStream());
        Assert.Equal("/files/zip/b.zip", file.Address.AbsolutePath);
        Assert.Equal([TimeSpan.FromSeconds(1)], site.Time.Waits);
    }

    [Fact]
    [Trait("Req", "EDI-01")]
    [Trait("Req", "ING-11")]
    public async Task A_catalog_is_read_as_json_and_anything_else_is_refused()
    {
        var json = "{\"dataset\": []}"u8.ToArray();
        var catalog = new Site(_ => Ok(json, "application/json"));
        Assert.Equal(json, (await catalog.ReadCatalogAsync()).ToArray());

        var page = new Site(_ => Ok("<html></html>"u8.ToArray(), "text/html"));
        Assert.Equal(DownloadFailure.WrongContent, (await Assert.ThrowsAsync<DownloadException>(page.ReadCatalogAsync)).Failure);
    }

    private static HttpResponseMessage Ok(byte[] body, string type = "application/zip")
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return Ok(content);
    }

    private static HttpResponseMessage Ok(HttpContent content) => new(HttpStatusCode.OK) { Content = content };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    /// <summary>A fake site; <c>answer</c> gets the request's number, from 1.</summary>
    private sealed class Site(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public InstantTime Time { get; } = new();

        public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(1);

        public OfficialHosts Hosts { get; init; } = new(["www.cms.gov"]);

        public Task<DownloadedFile> DownloadAsync(Stream destination) =>
            new Downloader(new HttpClient(this) { Timeout = Timeout }, Hosts, Time).DownloadAsync(
                Address, new ExpectedFile(FileFormat.Zip, 1000, 50_000), destination, TestContext.Current.CancellationToken);

        public async Task<ReadOnlyMemory<byte>> ReadCatalogAsync() =>
            await new Downloader(new HttpClient(this) { Timeout = Timeout }, Hosts, Time).ReadCatalogAsync(new Uri("https://www.cms.gov/data.json"), TestContext.Current.CancellationToken);

        public async Task<DownloadFailure> FailAsync(Stream? destination = null) =>
            (await Assert.ThrowsAsync<DownloadException>(() => DownloadAsync(destination ?? new MemoryStream()))).Failure;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var response = answer(Requests.Count);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private sealed class BrokenStream(byte[] content) : MemoryStream(content)
    {
        public override int Read(Span<byte> buffer) => Position > 0 ? throw new IOException() : base.Read(buffer[..1024]);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));
    }

    private sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
