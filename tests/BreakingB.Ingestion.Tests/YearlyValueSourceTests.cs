using System.Net;
using System.Text;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;
using BreakingB.Pricing;
using Npgsql;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The amounts a document sets for its year (ADR 0078): the Part B deductible from its Federal Register notice, and the
/// laboratory rate per mile from CMS's transmittal. The documents are made up in the words of the real ones. The amounts for
/// 2025 to 2027 are those CMS published, as data/rules/policy.json records them with their sources; any later one is synthetic.
/// </summary>
public sealed class YearlyValueSourceTests
{
    internal const string Transmittals = "https://www.cms.gov/medicare/regulations-guidance/transmittals/";

    private static readonly DateOnly Cy2028 = new(2028, 1, 1);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    internal static SourceDefinition Deductible { get; } = SourceDefinition.Read(Repository.Source("part-b-deductible"));

    private static SourceDefinition Travel { get; } = SourceDefinition.Read(Repository.Source("lab-travel-rate"));

    /// <summary>A search of the Federal Register, as its public interface answers.</summary>
    internal static byte[] Search(params (int Year, string Number, string Published)[] notices) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        count = notices.Length,
        results = notices.Select(n => new
        {
            title = $"Medicare Program; Medicare Part B Monthly Actuarial Rates, Premium Rates, and Annual Deductible Beginning January 1, {n.Year}",
            publication_date = n.Published,
            html_url = Page(n.Number),
            pdf_url = Text(n.Number, n.Published).Replace("/html/", "/pdf/", StringComparison.Ordinal).Replace(".htm", ".pdf", StringComparison.Ordinal),
        }).Prepend(new
        {
            title = "Medicare Program; CY 2027 Inpatient Hospital Deductible and Hospital and Extended Care Services Coinsurance Amounts",
            publication_date = "2026-11-19",
            html_url = Page("2026-1"),
            pdf_url = "https://www.govinfo.gov/content/pkg/FR-2026-11-19/pdf/2026-1.pdf",
        }),
    });

    internal static string Page(string number) => $"https://www.federalregister.gov/documents/{number}/synthetic";

    internal static string Text(string number, string published) => $"https://www.govinfo.gov/content/pkg/FR-{published}/html/{number}.htm";

    /// <summary>A notice as the Government Publishing Office serves its text: one long pre element, its lines broken anywhere.</summary>
    internal static string Notice(int year, string amount) =>
        $"<html><head><title>Federal Register</title></head><body><pre>\nSUMMARY: In addition, this notice announces the deductible for {year}.\nThe annual \ndeductible for {year} is ${amount} for all Part B beneficiaries.\n"
        + $"{string.Concat(Enumerable.Repeat("Synthetic words of a notice, which state no other amount.\n", 200))}The Part B\ndeductible for calendar year {year} is ${amount}.</pre></body></html>";

    internal static void ServeTerms(FakeCms cms) =>
        cms.Whole(Deductible.Terms.Source, $"<html><body><main>Title 17 provides that: {Deductible.Terms.Quote}, but it may hold others.</main></body></html>");

    /// <summary>A row of CMS's list of a year's transmittals.</summary>
    internal static string Row(string number, string issued, string subject, string implemented) =>
        $"""
        <tr> <td class="number"><a href="/medicare/regulations-guidance/transmittals/{issued[..4]}-transmittals/{number.ToLowerInvariant()}">{number}</a> </td> <td><time datetime="{issued}T13:42:05Z">{issued}</time> </td>
        <td><p>{subject}… </td> <td><time datetime="{implemented}T13:42:48Z">{implemented}</time> </td> <td>14345 </td> <td>MLN Matters Article MM14345 </td> <td><time>{issued}</time> </td> </tr>
        """;

    internal static string Table(params string[] rows) => $"<table><tbody>{string.Concat(rows)}</tbody></table>";

    internal const string Subject = "Clinical Laboratory Fee Schedule – Medicare Travel Allowance Fees for Collection of Specimens";

    private const string Another = "Update to the Internet-Only Manual, Synthetic";

    /// <summary>A transmittal, long enough to be plausible, that also quotes a code in the Level I shape.</summary>
    internal static byte[] Transmittal(int year, string mileage, string personnel, string total)
    {
        using var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        string[] first =
        [
            $"EFFECTIVE DATE: January 1, {year}", $"The collection code {Files.LevelOneShape} is paid as before.", "Contractors shall pay P9603 where the average trip exceeds",
            $"20 miles round trip, at ${mileage} per mile, plus an additional ${personnel} per mile to", $"cover the personnel expenses, for a total of ${total} per mile (rounded to",
            "reflect system capabilities).", "The eligible miles are multiplied by the rate, yielding a total of $112.50.",
        ];
        foreach (var lines in Enumerable.Repeat(0, 40).Select(_ => Enumerable.Range(0, 35).Select(_ => $"Synthetic words {Guid.NewGuid()}").ToArray()).Prepend(first))
        {
            var page = builder.AddPage(PageSize.A4);
            foreach (var (i, line) in lines.Index())
            {
                page.AddText(line, 10, new PdfPoint(40, 800 - (20 * i)), font);
            }
        }

        return builder.Build();
    }

    [Fact]
    [Trait("Req", "ING-01")]
    [Trait("Req", "ING-02")]
    [Trait("Req", "ING-11")]
    public void Each_years_notice_is_found_by_its_title_and_read_from_the_publishing_office()
    {
        var page = new Uri(Deductible.LandingPages[0]);
        Assert.True(Definitions.Hosts.Allows(page));
        var found = Discovery.ReadNotices(Deductible, page, Search((2027, "2026-23601", "2026-11-19"), (2026, "2025-20251", "2025-11-19"), (2024, "2023-22823", "2023-10-17")));

        // Not another notice the search also finds, nor a year Breaking B does not offer (ADR 0066).
        Assert.Equal(
            ["Part B deductible 2027|2027|2026-11-19|" + Text("2026-23601", "2026-11-19"), "Part B deductible 2026|2026|2025-11-19|" + Text("2025-20251", "2025-11-19")],
            found.Select(r => $"{r.Name}|{r.Year}|{r.Published:yyyy-MM-dd}|{r.File}"));
        Assert.All(found, r => Assert.True(SourceLocations.OwnSite(Deductible, r.File!)));
        Assert.Equal(Page("2026-23601"), found[0].Link.AbsoluteUri);

        // A correction under the notice's own title is a release of its own.
        Assert.Equal(
            ["Part B deductible 2027 [2026-24000]", "Part B deductible 2027 [2026-23601]"],
            Discovery.ReadNotices(Deductible, page, Search((2027, "2026-24000", "2026-12-20"), (2027, "2026-23601", "2026-11-19"))).Select(r => r.Name));

        // The Federal Register's own corrections have a number of two parts, and some say so in their title.
        var corrections = Encoding.UTF8.GetString(Search((2027, "C1-2026-23601", "2026-12-21"), (2027, "2026-23601", "2026-11-19")));
        Assert.Equal(["Part B deductible 2027 [C1-2026-23601]", "Part B deductible 2027 [2026-23601]"], Discovery.ReadNotices(Deductible, page, Encoding.UTF8.GetBytes(corrections)).Select(r => r.Name));
        Assert.Equal(2, Discovery.ReadNotices(Deductible, page, Encoding.UTF8.GetBytes(Replaced(corrections, "January 1, 2027\"", "January 1, 2027; Correction\""))).Count);

        // An address of another site, or none a browser should open, is not taken for the notice's page.
        Assert.All(
            ["https://example.com/", "http://www.federalregister.gov/", "javascript:"],
            other => Assert.Empty(Discovery.ReadNotices(Deductible, page, Encoding.UTF8.GetBytes(Replaced(Encoding.UTF8.GetString(Search((2027, "2026-23601", "2026-11-19"))), "https://www.federalregister.gov/", other)))));

        static string Replaced(string text, string from, string to)
        {
            Assert.Contains(from, text, StringComparison.Ordinal);
            return text.Replace(from, to, StringComparison.Ordinal);
        }

        Assert.Empty(Discovery.ReadNotices(Deductible, page, "{\"count\": 0}"u8.ToArray()));
        Assert.Empty(Discovery.ReadNotices(Deductible, page, "[]"u8.ToArray()));
        Assert.Throws<DownloadException>(() => Discovery.ReadNotices(Deductible, page, "<html>"u8.ToArray()));

        // Neither the page of another site nor one that lists files takes the search's place (AI-15).
        Assert.False(SourceLocations.OwnSite(Deductible, new Uri("https://www.cms.gov/medicare")));
        Assert.False(SourceLocations.OwnSite(Travel, new Uri("https://www.govinfo.gov/x")));
        Assert.Contains("Federal Register", SourceLocations.Check(Deductible, new Uri("https://www.federalregister.gov/x"), "<a href='/x'>x</a>").Reason, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-01")]
    [Trait("Req", "ING-11")]
    public void A_travel_allowance_transmittal_is_found_among_all_the_others_by_its_row()
    {
        var page = new Uri(Transmittals + "2026-transmittals");
        var html = Table(
            Row("R14095MSP", "2026-12-22", Another, "2027-01-27"),
            Row("R13746CP", "2026-04-17", "Laboratory Specimen Collection Travel Allowance Billing to the Tenth of a Mile", "2026-04-06"),
            Row("R13576CP", "2026-01-08", Subject, "2026-01-05"),
            // Issued before the year it is for, as in 2017.
            Row("R13942CP", "2026-12-23", Subject, "2027-01-22"));
        var found = Discovery.Read(Travel, page, html);
        Assert.Equal(
            ["Laboratory travel rate 2026, R13576CP|2026|2026-01-08", "Laboratory travel rate 2027, R13942CP|2027|2026-12-23"],
            found.Select(r => $"{r.Name}|{r.Year}|{r.Published:yyyy-MM-dd}"));

        var release = Discovery.ReadReleasePage(Travel, found[0], """
            <main><a href="/medicare/regulations-guidance/transmittals/2026-transmittals/r13576cp">R13576CP</a><a href="/files/document/r13576cp.pdf">R13576CP</a>
            <a href="/files/document/mm14345.pdf">MM14345 - Travel Allowance Fees</a></main>
            """);
        Assert.Equal("https://www.cms.gov/files/document/r13576cp.pdf", release.File!.AbsoluteUri);

        // A page whose address CMS ended in -0 is a page all the same.
        var numbered = Assert.Single(Discovery.Read(Travel, page, Table(Row("R14100CP", "2027-01-08", Subject, "2027-01-05")).Replace("/r14100cp\"", "/r14100cp-0\"", StringComparison.Ordinal)));
        Assert.Null(numbered.File);
        Assert.EndsWith("/r14100cp.pdf", Discovery.ReadReleasePage(Travel, numbered, "<main><a href=\"/files/document/r14100cp.pdf\">R14100CP (PDF)</a></main>").File!.AbsoluteUri, StringComparison.Ordinal);

        // Without an implementation date, the year it was issued.
        var undated = Table(Row("R14100CP", "2027-01-08", Subject, "2027-01-05")).Replace("<time datetime=\"2027-01-05T13:42:48Z\">2027-01-05</time>", "N/A", StringComparison.Ordinal);
        Assert.Contains("N/A", undated, StringComparison.Ordinal);
        Assert.Equal(2027, Assert.Single(Discovery.Read(Travel, page, undated)).Year);

        // A row for a rate that gives no release is not nothing new.
        var unread = undated.Replace("2027-01-08", "January", StringComparison.Ordinal);
        Assert.Empty(Discovery.Read(Travel, page, unread));
        Assert.True(Discovery.HasUnreadRow(Travel, page, unread, []));
        Assert.False(Discovery.HasUnreadRow(Travel, page, html, found));
        Assert.True(Discovery.HasUnreadRow(Travel, page, html, [found[0]]));

        // Others only: nothing new, which is not a page that changed.
        Assert.True(Discovery.HasNothingNew(Travel, Table(Row("R14095MSP", "2026-12-22", Another, "2027-01-27"))));
        Assert.False(Discovery.HasNothingNew(Travel, "<p>CMS is updating this page.</p>"));
        Assert.False(Discovery.HasNothingNew(SourceDefinition.Read(Repository.Source("ambulance")), Table("<tr><td><a href='/x'>CY 2027 File (ZIP)</a></td></tr>")));
    }

    [Fact]
    [Trait("Req", "ADJ-06")]
    [Trait("Req", "ING-03")]
    [Trait("Req", "ING-05")]
    [Trait("Req", "ING-19")]
    [Trait("Req", "EXP-03")]
    public async Task A_new_years_deductible_prices_once_its_notice_is_read_and_a_strange_one_waits()
    {
        await using var bench = await Bench.CreateAsync("part-b-deductible");
        ServeTerms(bench.Cms);
        bench.Time.Advance(new DateTimeOffset(2027, 11, 18, 0, 0, 0, TimeSpan.Zero) - bench.Time.GetUtcNow());
        bench.Cms.Json(Deductible.LandingPages[0], Search((2028, "2027-1", "2027-11-18"), (2027, "2026-23601", "2026-11-19")));
        bench.Cms.Whole(Text("2026-23601", "2026-11-19"), Notice(2027, "292.00"));
        bench.Cms.Whole(Text("2027-1", "2027-11-18"), Notice(2028, "930"));
        await bench.CheckAsync();

        // Too far from the year before: a person reads it first, and there is no amount meanwhile, as before it was published.
        Assert.Equal(["Part B deductible 2027"], await bench.InUseAsync());
        Assert.Equal("held validation", await bench.StatusAsync("Part B deductible 2028"));
        Assert.Contains("too far from $292.00 in 2027", await bench.QueryAsync<string>("SELECT held_detail FROM release.release WHERE name = 'Part B deductible 2028'"), StringComparison.Ordinal);
        Assert.Null((await PolicyAsync(bench)).Find(Policy.Deductible, Cy2028));

        // The publisher corrected it. The amount prices with the notice as its source; the built-in one still serves its own years.
        bench.Cms.Whole(Text("2027-1", "2027-11-18"), Notice(2028, "301"));
        await bench.CheckAsync();
        var policy = await PolicyAsync(bench);
        var found = policy.Find(Policy.Deductible, Cy2028)!;
        Assert.Equal((301m, "Part B deductible 2028", Text("2027-1", "2027-11-18")), (found.Value, found.Source.Title, found.Source.Url.AbsoluteUri));
        Assert.Null(policy.Find(Policy.Deductible, Cy2028.AddYears(1)));
        Assert.Equal((292m, "Part B deductible 2027"), (policy.Find(Policy.Deductible, new DateOnly(2027, 6, 1))!.Value, policy.Find(Policy.Deductible, new DateOnly(2027, 6, 1))!.Source.Title));
        Assert.Equal(Policy.BuiltIn.Find(Policy.Deductible, new DateOnly(2026, 6, 1)), policy.Find(Policy.Deductible, new DateOnly(2026, 6, 1)));
        Assert.Equal(Policy.BuiltIn.Find(Policy.Sequestration, Cy2028), policy.Find(Policy.Sequestration, Cy2028));

        // As published on an earlier day, neither; the corrected notice counts from the day it was seen (ING-19).
        Assert.Null((await PolicyAsync(bench, new DateOnly(2027, 11, 17))).Find(Policy.Deductible, Cy2028));
        Assert.Null((await PolicyAsync(bench, new DateOnly(2026, 11, 18))).Find(Policy.Deductible, new DateOnly(2027, 1, 1)));
        Assert.Equal(301m, (await PolicyAsync(bench, DateOnly.FromDateTime(bench.Time.GetUtcNow().Date))).Find(Policy.Deductible, Cy2028)!.Value);
    }

    [Fact]
    [Trait("Req", "ING-11")]
    [Trait("Req", "ING-03")]
    [Trait("Req", "CPT-09")]
    public async Task The_years_rate_per_mile_loads_from_its_transmittal_and_only_the_sentences_read_are_kept()
    {
        await using var bench = await Bench.CreateAsync("lab-travel-rate");
        var year = bench.Time.GetUtcNow().Year;

        // Nothing about the rate yet, and no page for the new year: not a fault.
        bench.Cms.Page($"{Transmittals}{year - 1}-transmittals", Table(Row("R14095MSP", $"{year - 1}-12-22", Another, $"{year}-01-27")));
        await bench.CheckAsync();
        Assert.Empty(await bench.NoticesAsync());
        Assert.Equal(0, await bench.QueryAsync<long>("SELECT count(*) FROM release.release"));
        Assert.Equal((true, 0), await bench.QueryAsync<(bool, int)>("SELECT checked_at IS NOT NULL, failed_runs FROM release.dataset WHERE id = 'lab-travel-rate'"));

        // Published in January, on the new year's page.
        var known = Policy.BuiltIn.Find(Policy.LabMileageRate, new DateOnly(year, 1, 1))!;
        var detail = $"{Transmittals}{year}-transmittals/r13576cp";
        bench.Cms.Page($"{Transmittals}{year}-transmittals", Table(Row("R13576CP", $"{year}-01-08", Subject, $"{year}-01-05"), Row("R13575MSP", $"{year}-01-08", Another, $"{year}-02-05")));
        bench.Cms.Page(detail, "<a href=\"/files/document/r13576cp.pdf\">R13576CP</a>");
        bench.Cms.Pdf("/files/document/r13576cp.pdf", Transmittal(year, "0.725", "0.52", "1.25"));
        await bench.CheckAsync();
        var name = $"Laboratory travel rate {year}, R13576CP";
        Assert.Equal([name], await bench.InUseAsync());
        var found = (await PolicyAsync(bench)).Find(Policy.LabMileageRate, new DateOnly(year, 7, 1))!;
        Assert.Equal((known.Value, name, "https://www.cms.gov/files/document/r13576cp.pdf"), (found.Value, found.Source.Title, found.Source.Url.AbsoluteUri));

        // The transmittal quotes a Level I code, so of it only the sentences read are archived, and they read the same again.
        using (var archive = System.IO.Compression.ZipFile.OpenRead(Assert.Single(bench.Archived)))
        {
            using var reader = new StreamReader(Assert.Single(archive.Entries).Open());
            var kept = await reader.ReadToEndAsync(Cancel);
            Assert.Contains("for a total of $1.25 per mile", kept, StringComparison.Ordinal);
            Assert.DoesNotContain(Files.LevelOneShape, kept, StringComparison.Ordinal);
            Assert.DoesNotContain("Synthetic", kept, StringComparison.Ordinal);
        }

        using (var copy = new SourceArchive(File.OpenRead(Assert.Single(bench.Archived))))
        {
            Assert.Equal(1.25m, Assert.Single(new MappedFile(copy, Travel.Files[0], keepLevelOne: false, mayHoldLevelOne: true).Read()).Fields["amount"].Value);
        }

        // A page that is no list of transmittals any more is a fault, and what is loaded keeps serving.
        bench.Cms.Page($"{Transmittals}{year - 1}-transmittals", "<p>CMS is updating this page.</p>");
        await bench.CheckAsync();
        Assert.Contains("lists no releases", Assert.Single(await bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Equal([name], await bench.InUseAsync());
    }

    [Fact]
    [Trait("Req", "ING-11")]
    [Trait("Req", "ING-14")]
    public async Task A_years_document_that_is_not_found_is_said_once_it_is_due()
    {
        await using var bench = await Bench.CreateAsync("lab-travel-rate");
        bench.Time.Advance(new DateTimeOffset(2027, 3, 29, 0, 0, 0, TimeSpan.Zero) - bench.Time.GetUtcNow());
        var list = $"{Transmittals}2027-transmittals";
        bench.Cms.Page($"{Transmittals}2026-transmittals", Table(Row("R14095MSP", "2026-12-22", Another, "2027-01-27")));

        // Under a subject the definition does not know, it looks like any other transmittal.
        bench.Cms.Page(list, Table(Row("R14100CP", "2027-01-08", "Travel Fees for Specimens, Synthetic", "2027-01-05")));
        await bench.CheckAsync();
        await bench.CheckAsync();
        Assert.Empty(await bench.NoticesAsync());
        await bench.CheckAsync();
        Assert.Contains("nothing was found for 2027, though it is usually published by April 1", Assert.Single(await bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Equal(0, await bench.QueryAsync<int>("SELECT failed_runs FROM release.dataset WHERE id = 'lab-travel-rate'"));

        // With the subject it looks for but no date it can read, it says so whatever the day.
        bench.Cms.Page(list, Table(Row("R14100CP", "2027-01-08", Subject, "2027-01-05")).Replace("2027-01", "January", StringComparison.Ordinal));
        await bench.CheckAsync();
        var said = Assert.Single(await bench.NoticesAsync());
        Assert.Contains($"{list} lists a release in a form Breaking B does not read", said, StringComparison.Ordinal);

        // Found again: nothing left to say, and the rate is the year's.
        bench.Cms.Page(list, Table(Row("R14100CP", "2027-01-08", Subject, "2027-01-05")));
        bench.Cms.Page($"{list}/r14100cp", "<a href=\"/files/document/r14100cp.pdf\">R14100CP</a>");
        bench.Cms.Pdf("/files/document/r14100cp.pdf", Transmittal(2027, "0.725", "0.545", "1.27"));
        await bench.CheckAsync();
        Assert.Empty(await bench.NoticesAsync());
        Assert.Equal(["Laboratory travel rate 2027, R14100CP"], await bench.InUseAsync());
    }

    // The deductible is built in for 2027, so a search that finds only its notice is no news until 2028's is due, in 2027.
    [Fact]
    [Trait("Req", "ING-14")]
    public async Task A_year_the_built_in_values_cover_is_not_missed()
    {
        await using var bench = await Bench.CreateAsync("part-b-deductible");

        // Before the first check, after an update that adds the dataset, Status has its name all the same.
        await using (var source = NpgsqlDataSource.Create(bench.Database.ConnectionString))
        {
            await using var connection = await source.OpenConnectionAsync(Cancel);
            Assert.Equal(0, await bench.QueryAsync<long>("SELECT count(*) FROM release.dataset"));
            var data = await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, DateOnly.MaxValue));
            Assert.Equal(new Snapshot().Datasets.Select(d => (d.Id, d.Title)), data.Datasets.Select(d => (d.Id, d.Title)));
        }

        ServeTerms(bench.Cms);
        bench.Cms.Json(Deductible.LandingPages[0], Search((2027, "2026-23601", "2026-11-19")));
        bench.Cms.Whole(Text("2026-23601", "2026-11-19"), Notice(2027, "292.00"));
        bench.Time.Advance(new DateTimeOffset(2027, 11, 29, 0, 0, 0, TimeSpan.Zero) - bench.Time.GetUtcNow());
        await bench.CheckAsync();
        Assert.Empty(await bench.NoticesAsync());
        await bench.CheckAsync();
        Assert.Contains("nothing was found for 2028, though it is usually published by December 1.", Assert.Single(await bench.NoticesAsync()), StringComparison.Ordinal);
        Assert.Equal(["Part B deductible 2027"], await bench.InUseAsync());

        // Found, but not to be loaded: automatic downloads are off, then an Admin takes it out of use.
        bench.Cms.Json(Deductible.LandingPages[0], Search((2028, "2027-23601", "2027-11-18"), (2027, "2026-23601", "2026-11-19")));
        bench.Cms.Whole(Text("2027-23601", "2027-11-18"), Notice(2028, "301.00"));
        await bench.SetAsync(new IngestionSettings { YearsBack = 0, AutoDownload = false });
        await bench.CheckAsync();
        Assert.Contains("the release for 2028 was found and is not loaded, because automatic downloads are off", Assert.Single(await bench.NoticesAsync()), StringComparison.Ordinal);
        await bench.SetAsync(new IngestionSettings { YearsBack = 0 });
        await bench.CheckAsync();
        Assert.Empty(await bench.NoticesAsync());
        Assert.Contains("Part B deductible 2028", await bench.InUseAsync());
        Assert.Equal("Done.", await bench.CommandAsync("roll_back", "Part B deductible 2028"));
        await bench.CheckAsync();
        Assert.Contains("an Admin took the release for 2028 out of use, and no other was found. Until it is loaded, estimates for 2028", Assert.Single(await bench.NoticesAsync()), StringComparison.Ordinal);
    }

    /// <summary>The Government Publishing Office laid its page out anew: the words on it are what permits the use, not where they stand.</summary>
    [Fact]
    [Trait("Req", "ING-20")]
    public async Task A_new_layout_of_the_terms_page_stops_nothing_while_it_states_the_same()
    {
        await using var bench = await Bench.CreateAsync("part-b-deductible");
        ServeTerms(bench.Cms);
        bench.Cms.Json(Deductible.LandingPages[0], Search((2027, "2026-23601", "2026-11-19")));
        bench.Cms.Whole(Text("2026-23601", "2026-11-19"), Notice(2027, "292.00"));
        await bench.CheckAsync();
        Assert.Equal(["Part B deductible 2027"], await bench.InUseAsync());

        bench.Cms.Whole(Deductible.Terms.Source, $"<html><body><div class=\"new\"><p>Title 17 provides that:\n {Deductible.Terms.Quote}, but it may hold others.</p></div></body></html>");
        bench.Time.Advance(TimeSpan.FromDays(1));
        await bench.CheckAsync();
        Assert.Empty(await bench.NoticesAsync());

        // Without the words, what is loaded stays in use, and the notice says so.
        bench.Cms.Whole(Deductible.Terms.Source, "<html><body><main>Ask before you use anything here.</main></body></html>");
        bench.Time.Advance(TimeSpan.FromDays(1));
        await bench.CheckAsync();
        Assert.Equal(
            "Part B deductible 2027 could not be checked for a correction. The version loaded stays in use, and the next check tries again. "
            + $"The publisher's terms of use, {Deductible.Terms.Source}, no longer state the permission this version relies on.",
            Assert.Single(await bench.NoticesAsync()));
        Assert.Equal(["Part B deductible 2027"], await bench.InUseAsync());
    }

    [Theory]
    [Trait("Req", "ING-05")]
    // As published, and rounded up from 1.035, whose parts are printed whole.
    [InlineData("clfs-mileage-rate", 2026, "1.25", "0.725", "0.52", null)]
    [InlineData("clfs-mileage-rate", 2027, "1.27", "0.725", "0.545", null)]
    [InlineData("clfs-mileage-rate", 2027, "1.27", "0.725", "0.52", "not the sum of its parts")]
    [InlineData("clfs-mileage-rate", 2026, "1.26", "0.73", "0.53", "Breaking B has $1.25 for 2026")]
    [InlineData("clfs-mileage-rate", 2027, "1.60", "0.80", "0.80", "too far from $1.25 in 2026")]
    [InlineData("deductible", 2027, "292", null, null, null)]
    [InlineData("deductible", 2028, "301.50", null, null, "whole dollars")]
    [InlineData("deductible", 2028, "209", null, null, "too far from $292.00 in 2027")]
    // Two years on, twice the room.
    [InlineData("deductible", 2029, "440", null, null, null)]
    [InlineData("deductible", 2029, "460", null, null, "too far from $292.00 in 2027")]
    [InlineData("synthetic", 2028, "1", null, null, "no synthetic for an earlier year")]
    public void An_amount_that_does_not_add_up_or_moved_too_far_fails(string name, int year, string amount, string? mileage, string? personnel, string? problem)
    {
        var result = FormulaChecks.Yearly(new YearlyRow(name, Number(amount)!.Value, Number(mileage), Number(personnel)), new DateOnly(year, 1, 1), null);
        Assert.Equal(problem is null, result.Passed);
        Assert.Contains(problem ?? $"${amount}", result.Detail, StringComparison.Ordinal);

        static decimal? Number(string? text) => text is null ? null : decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_later_year_is_compared_with_the_latest_loaded_one()
    {
        var row = new YearlyRow(Policy.Deductible, 460, null, null);
        Assert.False(FormulaChecks.Yearly(row, new DateOnly(2030, 1, 1), (new DateOnly(2029, 1, 1), 310)).Passed);
        Assert.True(FormulaChecks.Yearly(row, new DateOnly(2030, 1, 1), (new DateOnly(2029, 1, 1), 440)).Passed);

        // One loaded for a year before the built-in ones does not take their place.
        Assert.Contains("$292.00 in 2027", FormulaChecks.Yearly(row with { Amount = 300 }, Cy2028, (new DateOnly(2025, 1, 1), 257)).Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    [Trait("Req", "ING-14")]
    public void A_document_in_other_words_or_with_two_amounts_is_refused()
    {
        Assert.Equal("292", Read(Notice(2027, "292")));
        Assert.Equal("292", Read(Notice(2027, "292").Replace("calendar year 2027 is $292", "calendar year 2027 is $292.00", StringComparison.Ordinal)));
        Assert.Contains("states different values for the Part B deductible: 292 and 293.", Assert.Throws<ContentException>(() => Read(Notice(2027, "292").Replace("calendar year 2027 is $292", "calendar year 2027 is $293", StringComparison.Ordinal))).Message, StringComparison.Ordinal);
        var changed = Assert.Throws<LayoutException>(() => Read(Notice(2027, "292").Replace("deductible for", "deductible in", StringComparison.Ordinal).Replace("deductible \nfor", "deductible in", StringComparison.Ordinal)));
        Assert.Equal(["the Part B deductible", "the deductible's year"], changed.Diff.Missing);

        static string Read(string html)
        {
            using var archive = new SourceArchive(new MemoryStream(Encoding.UTF8.GetBytes(html)), plainName: "notice.htm");
            return Assert.Single(new MappedFile(archive, Deductible.Files[0], keepLevelOne: false, mayHoldLevelOne: false).Read()).Fields["amount"].Value!.ToString()!;
        }
    }

    [Theory]
    [Trait("Req", "ING-15")]
    [InlineData("part-b-deductible", "linkYear", "linkYearOnward", "by its words")]
    [InlineData("part-b-deductible", "(?<value>\\d{2,4}(\\.\\d{2})?)", "\\d{2,4}", "by its words")]
    [InlineData("part-b-deductible", "expectedBy: \"12-01\"", "expectedBy: \"02-29\"", "month and day")]
    [InlineData("part-b-deductible", "expectedBy: \"12-01\"", "", "goes with expectedBy")]
    [InlineData("part-b-deductible", "expectedBy: \"12-01\"", "expectedBy: January", "month and day")]
    [InlineData("part-b-deductible", "format: page", "format: zip", "download.format page")]
    [InlineData("part-b-deductible", "  name: \"Part B", "  row: x\n  name: \"Part B", "links.row")]
    [InlineData("part-b-deductible", "    fields:", "    notes: x\n    fields:", "by its words")]
    [InlineData("lab-travel-rate", "{year}-transmittals", "{yaer}-transmittals", "landingPages")]
    [InlineData("lab-travel-rate", "  row: \"Clinical Laboratory Fee Schedule .{1,3} Medicare Travel Allowance\"", "  row: ''", "blank entry")]
    public void A_definition_that_cannot_be_read_so_is_refused(string dataset, string from, string to, string problem)
    {
        var yaml = Repository.Source(dataset);
        Assert.Contains(from, yaml, StringComparison.Ordinal);
        Assert.Contains(problem, Assert.Throws<InvalidDataException>(() => SourceDefinition.Read(yaml.Replace(from, to, StringComparison.Ordinal))).Message, StringComparison.Ordinal);
    }

    private static async Task<Policy> PolicyAsync(Bench bench, DateOnly? cutoff = null)
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(bench.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(Cancel);
        var data = await PricingData.ReadAsync(connection, await BundledReleases.PublishedByAsync(connection, cutoff ?? DateOnly.MaxValue));
        return (cutoff is { } day ? new PublishedBy(day, "", null, []).Label(data) : data).Policy;
    }
}
