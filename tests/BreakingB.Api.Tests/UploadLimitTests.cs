using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using BreakingB.Api.Hosting;
using BreakingB.Bulk.Reading;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The upload limits (BULK-03, EDI-10), set from streaming large SYNTHETIC files: a file with the most claims and
/// close to the most bytes must be read, not refused. The timings and memory run only in `make budgets`
/// (BREAKINGB_BUDGETS=1), alone, because other tests running at the same time share the process and the CPU.
/// </summary>
public sealed class UploadLimitTests(UploadLimitTests.Factory api) : IClassFixture<UploadLimitTests.Factory>
{
    /// <summary>Lines per claim that bring a file with the most claims close to the most bytes (about 98 MB).</summary>
    public const int LinesAtTheCaps = 38;

    private static readonly bool Measuring = Environment.GetEnvironmentVariable("BREAKINGB_BUDGETS") == "1";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "EDI-10")]
    [Trait("Req", "BULK-03")]
    public void A_file_at_the_byte_and_claim_caps_stays_within_the_segment_cap()
    {
        var limits = UploadLimits.Standard;
        long bytes = 0, segments = 0, longest = 0;
        foreach (var segment in Synthetic837.Large(limits.MostClaims, LinesAtTheCaps))
        {
            bytes += segment.Length;
            segments++;
            longest = Math.Max(longest, segment.Length);
        }

        Report($"File at the caps: {bytes} bytes, {segments} segments, the longest {longest} characters.");
        Assert.InRange(bytes, limits.MostBytes * 95 / 100, limits.MostBytes);
        Assert.True(segments <= limits.MostSegments, $"{segments} segments are more than {limits.MostSegments}.");

        // The cap allows segments averaging 10 characters at the most bytes; these dense lines average more.
        Assert.True(limits.MostSegments * 10 >= limits.MostBytes);
        Assert.True(bytes / segments > 10);
        Assert.True(longest < limits.MostSegmentCharacters);
    }

    [Fact]
    [Trait("Req", "EDI-10")]
    [Trait("Req", "BULK-02")]
    public async Task A_file_with_the_most_claims_is_read_claim_by_claim()
    {
        var limits = UploadLimits.Standard;
        var claims = 0;
        long first = 0, most = 0;
        // make budgets measures the file at the caps; other runs read shorter claims, to stay quick.
        var lines = Measuring ? LinesAtTheCaps : 2;
        using var reader = new StreamReader(new SegmentStream(Synthetic837.Large(limits.MostClaims, lines)), Encoding.ASCII);
        await foreach (var item in ProfessionalClaims.ReadAsync(reader, limits, Cancel))
        {
            Assert.Equal(lines, Assert.IsType<ReadClaim>(item).Lines.Count);
            if (++claims % 5_000 == 1 && Measuring)
            {
                var live = GC.GetTotalMemory(forceFullCollection: true);
                first = claims == 1 ? live : first;
                most = Math.Max(most, live - first);
            }
        }

        Assert.Equal(limits.MostClaims, claims);
        if (Measuring)
        {
            // What the reader holds grows with one claim, never with the file.
            Report($"Reader, {limits.MostClaims} claims of {lines} lines: live memory grew by at most {most / 1024} KiB.");
            Assert.True(most < 16 * 1024 * 1024, $"Live memory grew by {most} bytes while reading.");
        }
    }

    [Fact]
    [Trait("Req", "EDI-10")]
    [Trait("Req", "BULK-03")]
    public async Task An_upload_at_the_caps_is_read_into_review()
    {
        Assert.SkipUnless(Measuring, "Measured by make budgets.");
        var limits = UploadLimits.Standard;
        var client = api.As("owner-at-the-caps");
        client.Timeout = Timeout.InfiniteTimeSpan;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs", UriKind.Relative))
        {
            Content = new StreamContent(new SegmentStream(Synthetic837.Large(limits.MostClaims, LinesAtTheCaps)), 65_536),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");

        var clock = Stopwatch.StartNew();
        using var response = await client.SendAsync(request, Cancel);
        clock.Stop();
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Cancel));
        var job = await response.JsonAsync();
        Assert.Equal("review", job.GetProperty("state").GetString());
        Assert.Equal(limits.MostClaims, job.GetProperty("progress").GetProperty("claimsRead").GetInt32());
        Assert.Equal(limits.MostClaims * LinesAtTheCaps, job.GetProperty("progress").GetProperty("linesRead").GetInt32());

        // A slower server still finishes long before cleanup takes an upload for abandoned.
        Assert.True(clock.Elapsed < JobCleanup.LongestUpload / 4, $"The upload took {clock.Elapsed}.");
        var seconds = clock.Elapsed.TotalSeconds;
        Report(string.Create(
            CultureInfo.InvariantCulture,
            $"Upload, {limits.MostClaims} claims of {LinesAtTheCaps} lines: read and stored in {seconds:F1} s; peak working set {Environment.WorkingSet / 1048576} MiB at the end, {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB at most."));
    }

    [Fact]
    [Trait("Req", "BULK-11")]
    public async Task A_results_page_of_a_job_at_the_caps_reads_only_its_own_rows()
    {
        Assert.SkipUnless(Measuring, "Measured by make budgets.");
        var limits = UploadLimits.Standard;
        var id = await api.ResultsAtTheCapsAsync("owner-results-at-the-caps", limits.MostClaims, LinesAtTheCaps);
        var client = api.As("owner-results-at-the-caps");
        var pages = new[]
        {
            ("first page", string.Empty),
            ("last flagged claim", "?after=1.49950.1"),
            ("near the end", "?after=0.49990.1"),
            ("unavailable lines", "?status=unavailable&after=0.25000.1"),
        };
        foreach (var (name, query) in pages)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri($"/api/v1/jobs/{id}/results{query}", UriKind.Relative), Cancel)).StatusCode);
            var clock = Stopwatch.StartNew();
            using var response = await client.GetAsync(new Uri($"/api/v1/jobs/{id}/results{query}", UriKind.Relative), Cancel);
            clock.Stop();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(100, (await response.JsonAsync()).GetProperty("lines").GetArrayLength());
            Report(string.Create(CultureInfo.InvariantCulture, $"Results page, {name}, of {limits.MostClaims * LinesAtTheCaps} lines: {clock.Elapsed.TotalMilliseconds:F0} ms."));

            // A page is read like one search: within its latency target (SCL-10).
            Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(300), $"The {name} took {clock.Elapsed}.");
        }

        // The first to open the job waits for the count; it is kept for everyone after.
        var first = await TimedAsync(client, $"/api/v1/jobs/{id}/summary");
        var again = await TimedAsync(client, $"/api/v1/jobs/{id}/summary");
        Report(string.Create(CultureInfo.InvariantCulture, $"Summary of {limits.MostClaims * LinesAtTheCaps} lines: {first.TotalSeconds:F1} s counted, {again.TotalMilliseconds:F0} ms after."));
        Assert.True(first < TimeSpan.FromSeconds(30), $"Counting took {first}.");
        Assert.True(again < TimeSpan.FromMilliseconds(300), $"The kept summary took {again}.");
    }

    [Fact]
    [Trait("Req", "BULK-11")]
    public async Task A_large_job_with_results_of_real_size_shows_its_summary_and_downloads()
    {
        Assert.SkipUnless(Measuring, "Measured by make budgets.");

        // A priced line's stored result is a few thousand characters, kept out of its row: reading them all to count is
        // what once took a summary of 25,000 lines past the time a request may take.
        const int Claims = 15_000, Lines = 2;
        var id = await api.ResultsAtTheCapsAsync("owner-real-size", Claims, Lines, padding: 160);
        var client = api.As("owner-real-size");
        foreach (var (path, most) in new[] { ("summary", 3), ("results?status=unavailable", 1), ("results?reason=mue_line_limit", 1), ("results.csv", 30), ("summary.csv", 1) })
        {
            var took = await TimedAsync(client, $"/api/v1/jobs/{id}/{path}");
            Report(string.Create(CultureInfo.InvariantCulture, $"{path} of {Claims * Lines} lines of real size: {took.TotalMilliseconds:F0} ms."));
            Assert.True(took < TimeSpan.FromSeconds(most), $"{path} took {took}.");
        }
    }

    private static async Task<TimeSpan> TimedAsync(HttpClient client, string path)
    {
        var clock = Stopwatch.StartNew();
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await response.Content.ReadAsByteArrayAsync(Cancel);
        return clock.Elapsed;
    }

    private static void Report(string line)
    {
        TestContext.Current.SendDiagnosticMessage(line);
        Console.WriteLine(line);
    }

    /// <summary>The API with its usual logging, so the measurement is not slowed by the job tests' log capture.</summary>
    public sealed class Factory : ApiFactory
    {
        protected override bool Jobs => true;

        /// <summary>
        /// A complete job with a result for every line of a file at the caps, written in the database directly: every
        /// 50th claim flagged, every 10th line unavailable. Returns its ID.
        /// </summary>
        /// <param name="padding">How many times 32 characters each stored result is longer, to have the size of a real one.</param>
        public async Task<Guid> ResultsAtTheCapsAsync(string owner, int claims, int lines, int padding = 0)
        {
            await using var job = Database.Source.CreateCommand(
                """
                INSERT INTO job.job (owner, format, state, created_at, finished_at, expires_at, claims_read, lines_read, upload_key)
                VALUES (@owner, '837p', 'complete', now(), now(), now() + interval '1 day', @claims, @claims * @lines, decode(repeat('ab', 32), 'hex'))
                RETURNING id
                """);
            job.Parameters.AddWithValue("owner", owner);
            job.Parameters.AddWithValue("claims", claims);
            job.Parameters.AddWithValue("lines", lines);
            var id = (Guid)(await job.ExecuteScalarAsync(Cancel))!;
            await using var results = Database.Source.CreateCommand(
                """
                INSERT INTO job.job_result (job_id, claim, line, status, flagged, claim_flagged, payment_system, date_basis, allowed, result)
                SELECT @id, c, l, CASE WHEN l % 10 = 0 THEN 'unavailable' ELSE 'priced' END, c % 50 = 0 AND l = 1, c % 50 = 0,
                  'part-b-drugs', 'requestedDate', CASE WHEN l % 10 = 0 THEN NULL ELSE 30 END,
                  jsonb_build_object('claim', c, 'line', l, 'status', 'test', 'input', jsonb_build_object('code', 'TEST1'),
                    'padding', (SELECT string_agg(md5(c::text || '-' || l || '-' || p), '') FROM generate_series(1, @padding) p))
                FROM generate_series(1, @claims) c, generate_series(1, @lines) l;
                ANALYZE job.job_result;
                """);
            results.Parameters.AddWithValue("id", id);
            results.Parameters.AddWithValue("claims", claims);
            results.Parameters.AddWithValue("lines", lines);
            results.Parameters.AddWithValue("padding", padding);
            results.CommandTimeout = 600;
            await results.ExecuteNonQueryAsync(Cancel);
            return id;
        }
    }

    /// <summary>The segments as ASCII bytes, made as they are read, so the file never sits in memory whole.</summary>
    private sealed class SegmentStream(IEnumerable<string> segments) : Stream
    {
        private readonly IEnumerator<string> _segments = segments.GetEnumerator();
        private byte[] _pending = [];
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var written = 0;
            while (written < count)
            {
                if (_offset == _pending.Length)
                {
                    if (!_segments.MoveNext())
                    {
                        break;
                    }

                    _pending = Encoding.ASCII.GetBytes(_segments.Current);
                    _offset = 0;
                }

                var n = Math.Min(count - written, _pending.Length - _offset);
                Array.Copy(_pending, _offset, buffer, offset + written, n);
                _offset += n;
                written += n;
            }

            return written;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _segments.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
