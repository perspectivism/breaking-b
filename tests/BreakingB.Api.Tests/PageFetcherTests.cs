using System.Net;
using System.Text;
using BreakingB.Ai;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The page fetcher's server-side request forgery (SSRF) protections (SEC-06) and the publisher list (AI-04). Pages are
/// served by a fake handler; example.com names and documentation address ranges stand in for real sites.
/// </summary>
public sealed class PageFetcherTests
{
    private static readonly Uri Page = new("https://www.example.com/fees/page.html");

    [Theory]
    [Trait("Req", "SEC-06")]
    [InlineData("http://www.example.com/", "Only HTTPS")]
    [InlineData("https://www.example.com:8443/", "standard HTTPS port")]
    [InlineData("https://someone@www.example.com/", "standard HTTPS port")]
    [InlineData("https://localhost/", "not a public name")]
    [InlineData("https://metadata/", "not a public name")]
    [InlineData("https://db.internal/", "not a public name")]
    [InlineData("https://printer.local/", "not a public name")]
    [InlineData("https://127.0.0.1/", "not public")]
    [InlineData("https://10.1.2.3/", "not public")]
    [InlineData("https://169.254.169.254/", "not public")]
    [InlineData("https://192.0.2.10/", "not public")]
    [InlineData("https://[::1]/", "not public")]
    [InlineData("https://[fd00::1]/", "not public")]
    [InlineData("ftp://www.example.com/", "Only HTTPS")]
    public void Addresses_that_are_not_public_HTTPS_are_refused(string address, string problem) =>
        Assert.Contains(problem, PageFetcher.Problem(new Uri(address)));

    [Fact]
    [Trait("Req", "SEC-06")]
    public void A_public_HTTPS_name_is_allowed() => Assert.Null(PageFetcher.Problem(Page));

    [Theory]
    [Trait("Req", "SEC-06")]
    [InlineData("0.0.0.0")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.2.1")]
    [InlineData("192.168.1.1")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    [InlineData("2001:db8::1")]
    public void Internal_and_reserved_addresses_are_not_public(string address) =>
        Assert.False(PageFetcher.IsPublic(IPAddress.Parse(address)));

    [Fact]
    [Trait("Req", "SEC-06")]
    public void Reserved_ranges_inside_public_looking_space_are_not_public()
    {
        // Built from bytes, as written they look like public addresses: protocol assignments, benchmarking, Teredo and 6to4.
        Assert.False(PageFetcher.IsPublic(new IPAddress([192, 0, 0, 8])));
        Assert.False(PageFetcher.IsPublic(new IPAddress([198, 18, 0, 1])));
        Assert.False(PageFetcher.IsPublic(new IPAddress([198, 19, 255, 1])));
        Assert.False(PageFetcher.IsPublic(new IPAddress(V6(0x20, 0x01, 0x00, 0x00))));
        Assert.False(PageFetcher.IsPublic(new IPAddress(V6(0x20, 0x02, 0x0a, 0x00))));
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public void Global_unicast_addresses_are_public()
    {
        // Built from bytes: any address outside the reserved ranges will do.
        Assert.True(PageFetcher.IsPublic(new IPAddress([23, 1, 2, 3])));
        Assert.True(PageFetcher.IsPublic(new IPAddress([23, 1, 2, 3]).MapToIPv6()));
        Assert.True(PageFetcher.IsPublic(new IPAddress(V6(0x26, 0x00, 0x00, 0x00))));
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public async Task A_name_that_resolves_to_any_internal_address_is_not_connected()
    {
        var endPoint = new DnsEndPoint("www.example.com", 443);
        Task<IPAddress[]> Mixed(string host, CancellationToken token) => Task.FromResult(new[] { new IPAddress([23, 1, 2, 3]), IPAddress.Parse("10.0.0.5") });
        Task<IPAddress[]> None(string host, CancellationToken token) => Task.FromResult(Array.Empty<IPAddress>());

        await Assert.ThrowsAsync<HttpRequestException>(async () => await PageFetcher.ConnectPublicAsync(endPoint, Mixed, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(async () => await PageFetcher.ConnectPublicAsync(endPoint, None, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await PageFetcher.ConnectPublicAsync(new DnsEndPoint("127.0.0.1", 443), Mixed, TestContext.Current.CancellationToken));
    }

    [Theory]
    [Trait("Req", "SEC-06")]
    [InlineData("https://10.0.0.1/inside", FetchFailure.NotAllowed)]
    [InlineData("http://www.example.com/plain", FetchFailure.NotAllowed)]
    [InlineData("https://localhost/admin", FetchFailure.NotAllowed)]
    public async Task Every_redirect_is_checked_again(string target, FetchFailure failure)
    {
        var site = new Site { [Page.AbsolutePath] = _ => Redirect(target) };
        var e = await Assert.ThrowsAsync<FetchException>(() => Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken));
        Assert.Equal(failure, e.Failure);
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public async Task A_redirect_to_a_public_page_is_followed()
    {
        var site = new Site
        {
            [Page.AbsolutePath] = _ => Redirect("/moved.html"),
            ["/moved.html"] = _ => Html("<p>Moved here</p>"),
        };

        var page = await Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken);

        Assert.Equal("https://www.example.com/moved.html", page.Address.AbsoluteUri);
        Assert.Equal("Moved here", page.Text);
    }

    // A failed fetch says which failure it was: a failed secure connection is not a slow site, and only a timeout
    // mentions time.
    [Theory]
    [InlineData("tls", "No secure connection could be made to the site, most often because its certificate could not be verified, so the page was not read.")]
    [InlineData("dns", "The page could not be reached.")]
    [InlineData("broken", "The page could not be reached.")]
    [InlineData("timeout", "The page could not be read in time.")]
    [Trait("Req", "SEC-06")]
    public async Task A_failed_fetch_says_why(string failure, string message)
    {
        Exception thrown = failure switch
        {
            "tls" => new HttpRequestException(HttpRequestError.SecureConnectionError, "synthetic failure"),
            "dns" => new HttpRequestException(HttpRequestError.NameResolutionError, "synthetic failure"),
            "broken" => new IOException("synthetic failure"),
            _ => new TaskCanceledException("synthetic timeout"),
        };
        var site = new Site { [Page.AbsolutePath] = _ => throw thrown };
        var e = await Assert.ThrowsAsync<FetchException>(() => Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken));
        Assert.Equal((FetchFailure.Unavailable, message), (e.Failure, e.Message));
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public async Task Redirect_loops_stop()
    {
        var site = new Site { [Page.AbsolutePath] = _ => Redirect(Page.AbsolutePath) };
        var e = await Assert.ThrowsAsync<FetchException>(() => Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken));
        Assert.Equal(FetchFailure.Unavailable, e.Failure);
        Assert.Equal(PageFetcher.MostRedirects + 1, site.Requests.Count(r => r == Page.AbsolutePath));
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public async Task Pages_over_the_size_limit_are_not_read()
    {
        var big = new string('a', PageFetcher.MostBytes + 1);
        var stated = new Site { [Page.AbsolutePath] = _ => Html(big) };
        var unstated = new Site { [Page.AbsolutePath] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(big))) { Headers = { ContentType = new("text/html") } } } };

        Assert.Equal(FetchFailure.TooLarge, (await Assert.ThrowsAsync<FetchException>(() => Fetcher(stated).FetchAsync(Page, TestContext.Current.CancellationToken))).Failure);
        Assert.Equal(FetchFailure.TooLarge, (await Assert.ThrowsAsync<FetchException>(() => Fetcher(unstated).FetchAsync(Page, TestContext.Current.CancellationToken))).Failure);
    }

    // Rows and cells are kept, so a check can tell what belongs to an amount; a layout table's cell is no row of data.
    [Fact]
    [Trait("Req", "AI-04")]
    public async Task A_tables_rows_and_cells_are_kept()
    {
        var site = new Site
        {
            [Page.AbsolutePath] = _ => Html(
                """
                <html><body><table><tr><td><h1>Synthetic fees</h1><table><tr><th>Code</th><th colspan="2">Amount</th></tr>
                <tr><td><p>E0100</p><p>NU</p></td><td></td><td>$1.00</td></tr></table></td></tr></table></body></html>
                """),
        };

        var page = await Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken);

        Assert.Equal(["Synthetic fees", "Code\tAmount\t", "E0100 NU\t\t$1.00"], page.Text.Split('\n'));
    }

    [Fact]
    [Trait("Req", "AI-04")]
    public async Task Only_pages_text_price_files_and_PDFs_are_read()
    {
        var site = new Site { [Page.AbsolutePath] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("application/zip") } } } };
        var e = await Assert.ThrowsAsync<FetchException>(() => Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken));
        Assert.Equal(FetchFailure.WrongContent, e.Failure);
    }

    [Fact]
    [Trait("Req", "AI-04")]
    public async Task A_page_gives_its_words_without_scripts_and_its_HTTPS_links()
    {
        var site = new Site
        {
            [Page.AbsolutePath] = _ => Html(
                """
                <html><head><script>ignore()</script><style>p{}</style></head>
                <body><p>Synthetic   fee
                schedule</p><a href="/next.html#top">Next</a><a href="http://www.example.com/plain">Plain</a>
                <a href="https://www.example.org/other">Other</a><noscript>Hidden</noscript></body></html>
                """),
        };

        var page = await Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken);

        Assert.Equal("Synthetic fee schedule\nNext Plain Other", page.Text);
        Assert.Equal(["https://www.example.com/next.html", "https://www.example.org/other"], page.Links.Select(l => l.AbsoluteUri));
        Assert.Equal(64, page.Sha256.Length);
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("User-agent: *\nDisallow: /fees/", false)]
    [InlineData("User-agent: *\nDisallow: /fees/\nAllow: /fees/page.html", true)]
    [InlineData("User-agent: *\nDisallow: /\n\nUser-agent: BreakingB\nAllow: /fees/", true)]
    [InlineData("User-agent: BreakingB\nDisallow: /fees/\n\nUser-agent: *\nAllow: /", false)]
    [InlineData("User-agent: *\nDisallow: /*.html$", false)]
    [InlineData("User-agent: *\nDisallow: /*.pdf$", true)]
    [InlineData("User-agent: *\nDisallow:", true)]
    [InlineData("# nothing for anyone", true)]
    public async Task Robots_rules_are_respected(string robots, bool fetched)
    {
        var site = new Site
        {
            ["/robots.txt"] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(robots) },
            [Page.AbsolutePath] = _ => Html("<p>Fees</p>"),
        };

        var fetch = Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken);

        if (fetched)
        {
            Assert.Equal("Fees", (await fetch).Text);
        }
        else
        {
            Assert.Equal(FetchFailure.Blocked, (await Assert.ThrowsAsync<FetchException>(() => fetch)).Failure);
            Assert.DoesNotContain(Page.AbsolutePath, site.Requests);
        }
    }

    [Fact]
    [Trait("Req", "AI-04")]
    public async Task A_robots_file_the_server_cannot_give_disallows_everything()
    {
        var site = new Site
        {
            ["/robots.txt"] = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            [Page.AbsolutePath] = _ => Html("<p>Fees</p>"),
        };

        var e = await Assert.ThrowsAsync<FetchException>(() => Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken));

        Assert.Equal(FetchFailure.Blocked, e.Failure);
    }

    [Fact]
    [Trait("Req", "AI-04")]
    public async Task Robots_files_are_read_once_a_day_for_each_host()
    {
        var clock = new ShiftingClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var site = new Site { [Page.AbsolutePath] = _ => Html("<p>Fees</p>") };
        var fetcher = new PageFetcher(new HttpClient(site), clock);

        await fetcher.FetchAsync(Page, TestContext.Current.CancellationToken);
        await fetcher.FetchAsync(Page, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromHours(25));
        await fetcher.FetchAsync(Page, TestContext.Current.CancellationToken);

        Assert.Equal(2, site.Requests.Count(r => r == "/robots.txt"));
    }

    [Theory]
    [Trait("Req", "AI-04")]
    [InlineData("https://www.cms.gov/files/fees.pdf", Publisher.Cms, "CMS")]
    [InlineData("https://cms.gov/", Publisher.Cms, "CMS")]
    [InlineData("https://www.cgsmedicare.com/jc/fees.html", Publisher.Contractor, "CGS")]
    [InlineData("https://med.noridianmedicare.com/web/jddme/fees", Publisher.Contractor, "Noridian")]
    [InlineData("https://www.cms.gov.example.com/", Publisher.Other, "cms.gov.example.com")]
    [InlineData("https://notcgsmedicare.com/", Publisher.Other, "notcgsmedicare.com")]
    [InlineData("http://www.cms.gov/", Publisher.Other, "www.cms.gov")]
    [InlineData("https://www.example.org/prices", Publisher.Other, "example.org")]
    public void Publishers_are_known_by_host(string address, string kind, string name)
    {
        var publisher = Publishers.Of(new Uri(address));
        Assert.Equal((kind, name), (publisher.Kind, publisher.Name));
        Assert.Equal(kind != Publisher.Other, publisher.MayVerify);
    }

    [Fact]
    [Trait("Req", "AI-04")]
    public void A_synthetic_publisher_for_tests_can_only_be_on_a_reserved_example_host()
    {
        Assert.Throws<ArgumentException>(() => Publishers.AddSynthetic("Synthetic", "synthetic-contractor.com"));
        Assert.Equal(Publisher.Other, Publishers.Of(new Uri("https://synthetic-contractor.com/")).Kind);

        Publishers.AddSynthetic("Synthetic Contractor", "contractor.example");
        var publisher = Publishers.Of(new Uri("https://www.contractor.example/fees.html"));
        Assert.Equal((Publisher.Contractor, "Synthetic Contractor"), (publisher.Kind, publisher.Name));
    }

    // A small file that unfolds into far more work than its size: each is refused, and before it takes long.
    [Theory]
    [Trait("Req", "SEC-06")]
    [InlineData("letters")]
    [InlineData("unpacks")]
    [InlineData("same content many times")]
    [InlineData("form drawn many times")]
    [InlineData("tags")]
    public async Task A_page_that_unfolds_past_a_limit_is_refused(string kind)
    {
        var page = kind switch
        {
            "letters" => Pdf(Packed("BT /F1 12 Tf 72 720 Td " + Repeat("(A) Tj ", 400_000) + " ET")),
            "unpacks" => Pdf(Packed("BT /F1 12 Tf 72 720 Td (A) Tj ET" + new string(' ', 60_000_000))),
            "same content many times" => Pdf(Plain("BT /F1 12 Tf 72 720 Td (A) Tj ET" + new string(' ', 100_000)), contents: "[" + Repeat("4 0 R ", 1000) + "]"),
            "form drawn many times" => Pdf(Packed(Repeat("/X1 Do ", 2_000)), form: Plain("BT /F1 12 Tf 72 720 Td " + Repeat("(A) Tj ", 1_000) + " ET")),
            _ => Encoding.UTF8.GetBytes(Repeat("<b><p>", 300_000)),
        };
        Assert.True(page.Length < 3_000_000, $"{page.Length} bytes");
        var site = new Site { [Page.AbsolutePath] = _ => Content(page, kind == "tags" ? "text/html" : "application/pdf") };
        var started = System.Diagnostics.Stopwatch.StartNew();

        var e = await Assert.ThrowsAsync<FetchException>(() => Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken));

        Assert.Equal(FetchFailure.TooLarge, e.Failure);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(15), $"took {started.Elapsed}");
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public async Task An_ordinary_PDF_is_read_whether_or_not_its_content_is_packed()
    {
        foreach (var content in new[] { Packed("BT /F1 12 Tf 72 720 Td (Fee schedule) Tj ET"), Plain("BT /F1 12 Tf 72 720 Td (Fee schedule) Tj ET") })
        {
            var site = new Site { [Page.AbsolutePath] = _ => Content(Pdf(content), "application/pdf") };
            Assert.Equal("Fee schedule", (await Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken)).Text);
        }
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public async Task Styling_that_spans_blocks_does_not_multiply_the_page_and_its_words_stay()
    {
        // As a browser reads it, every paragraph repeats all 1,000 open styles.
        var html = "<p>" + string.Concat(Enumerable.Range(0, 1_000).Select(i => $"<font size={i}>")) + "</p>" + Repeat("<p>x</p>", 50_000) + "<table><tr><td><b>K0001</b><td><i>$1.23</i></table>";
        var site = new Site { [Page.AbsolutePath] = _ => Html(html) };
        var started = System.Diagnostics.Stopwatch.StartNew();

        var text = (await Fetcher(site).FetchAsync(Page, TestContext.Current.CancellationToken)).Text;

        Assert.EndsWith("K0001\t$1.23", text, StringComparison.Ordinal);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(15), $"took {started.Elapsed}");
    }

    private static string Repeat(string text, int times) => new StringBuilder(text.Length * times).Insert(0, text, times).ToString();

    private static HttpResponseMessage Content(byte[] bytes, string type) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) { Headers = { ContentType = new(type) } } };

    private static (string Dictionary, byte[] Data) Plain(string content) => ("", Encoding.ASCII.GetBytes(content));

    private static (string Dictionary, byte[] Data) Packed(string content)
    {
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(Encoding.ASCII.GetBytes(content));
        }

        return ("/Filter /FlateDecode", packed.ToArray());
    }

    /// <summary>A PDF of one page, written by hand: its content is object 4 and a form it may draw, object 6.</summary>
    private static byte[] Pdf((string Dictionary, byte[] Data) content, string contents = "4 0 R", (string Dictionary, byte[] Data)? form = null)
    {
        using var file = new MemoryStream();
        var offsets = new List<long>();
        Write("%PDF-1.4\n");
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {contents} /Resources << /Font << /F1 5 0 R >> /XObject << /X1 6 0 R >> >> >>");
        Stream(content.Dictionary, content.Data);
        Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var drawn = form ?? Plain("q Q");
        Stream($"/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> {drawn.Dictionary}", drawn.Data);
        var table = file.Length;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return file.ToArray();

        void Write(string text) => file.Write(Encoding.ASCII.GetBytes(text));

        void Object(string text)
        {
            offsets.Add(file.Length);
            Write($"{offsets.Count} 0 obj\n{text}\nendobj\n");
        }

        void Stream(string dictionary, byte[] data)
        {
            offsets.Add(file.Length);
            Write($"{offsets.Count} 0 obj\n<< /Length {data.Length} {dictionary} >>\nstream\n");
            file.Write(data);
            Write("\nendstream\nendobj\n");
        }
    }

    private static byte[] V6(byte a, byte b, byte c, byte d)
    {
        var bytes = new byte[16];
        (bytes[0], bytes[1], bytes[2], bytes[3], bytes[15]) = (a, b, c, d, 1);
        return bytes;
    }

    private static PageFetcher Fetcher(Site site) => new(new HttpClient(site), TimeProvider.System);

    private static HttpResponseMessage Html(string html) =>
        new(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };

    /// <summary>Serves pages by path; a missing robots.txt is a 404, so everything is allowed.</summary>
    private sealed class Site : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _pages = [];

        public List<string> Requests { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> this[string path]
        {
            set => _pages[path] = value;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            var response = _pages.TryGetValue(path, out var page) ? page(request) : new HttpResponseMessage(HttpStatusCode.NotFound);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
