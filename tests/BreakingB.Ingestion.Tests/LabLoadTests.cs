using BreakingB.Ingestion.Download;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>Clinical laboratory fee schedule releases through the pipeline. Every amount is made up.</summary>
public sealed class LabLoadTests : IAsyncLifetime
{
    private const string Name = "26CLABQ4";
    private const string License = "https://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4.zip";

    private Bench _bench = null!;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("clinical-lab");
        _bench.Cms.Links(FakeCms.LabPage, (Name, "/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4"));

        // As published: the release page links its file through a license page, by a plain HTTP address.
        _bench.Cms.Links($"{FakeCms.LabPage}/26clabq4", (Name, License.Replace("https:", "http:", StringComparison.Ordinal)));
        _bench.Cms.Page(License, "<h1>The terms.</h1><form action=\"/files/zip/26clabq4.zip\"><button>Accept</button></form>");
        _bench.Cms.File("/files/zip/26clabq4.zip", Files.Zip(
            (LabSourceTests.Member, LabSourceTests.Csv(
                LabSourceTests.Row("G0480"),
                LabSourceTests.Row("G0480", "QW"),
                LabSourceTests.Row("G0476", effective: "20261101", indicator: "L", rate: "00000.00"),
                LabSourceTests.Row(Files.LevelOneShape))),
            ("padding", new byte[100_000])));
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "ING-04")]
    [Trait("Req", "ING-21")]
    [Trait("Req", "CPT-09")]
    public async Task A_quarter_waits_for_its_license_and_then_loads_without_level_one_rows_unless_kept()
    {
        await _bench.CheckAsync();
        Assert.Equal("held license", await _bench.StatusAsync(Name));
        Assert.Equal(0, _bench.Cms.FilesSent);

        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'none'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256("The terms.") });
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal(
            ["G0480||2026-10-01|N|12.34|[2026-10-01,2027-01-01)", "G0480|QW|2026-10-01|N|12.34|[2026-10-01,2027-01-01)", "G0476||2026-11-01|L|0.00|[2026-10-01,2027-01-01)"],
            await _bench.ListAsync<string>("SELECT concat_ws('|', code, modifier, effective, indicator, rate, service_dates) FROM ref.rate_clfs ORDER BY source_row"));
    }

    // CMS revises a quarter as a new version, such as 25CLABQ3V2. Listed below the original here, it still replaces it.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_revised_version_of_a_quarter_replaces_it_wherever_the_page_lists_it()
    {
        const string Revised = "26CLABQ4V2";
        const string RevisedLicense = "https://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4v2.zip";
        _bench.Cms.Links(
            FakeCms.LabPage,
            (Name, "/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4"),
            (Revised, "/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4v2"));
        _bench.Cms.Links($"{FakeCms.LabPage}/26clabq4v2", (Revised, RevisedLicense));
        _bench.Cms.Page(RevisedLicense, "<h1>The terms.</h1><form action=\"/files/zip/26clabq4v2.zip\"><button>Accept</button></form>");
        _bench.Cms.File("/files/zip/26clabq4v2.zip", Files.Zip(
            (LabSourceTests.Member, LabSourceTests.Csv(LabSourceTests.Row("G0480", rate: "00013.00"), LabSourceTests.Row("G0480", "QW", rate: "00013.00"), LabSourceTests.Row("G0476", effective: "20261101", indicator: "L", rate: "00000.00"))),
            ("padding", new byte[100_000])));
        await _bench.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin')",
            new { sha = PageText.Sha256("The terms.") });
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Revised));
        Assert.Equal([13.00m, 13.00m], await _bench.PricesAsync("rate_clfs", "rate", "G0480", "2026-12-01"));
    }

    // An instance that lists the revised version first, and the original only on a later check, still prices from the
    // revised version: its rank, not the order it was listed in, decides (ADR 0048).
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_revised_version_listed_before_its_original_still_replaces_it()
    {
        const string Revised = "26CLABQ4V2";
        const string RevisedLicense = "https://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4v2.zip";
        (string, string) original = (Name, "/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4");
        (string, string) revised = (Revised, "/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4v2");
        _bench.Cms.Links(FakeCms.LabPage, revised);
        _bench.Cms.Links($"{FakeCms.LabPage}/26clabq4v2", (Revised, RevisedLicense));
        _bench.Cms.Page(RevisedLicense, "<h1>The terms.</h1><form action=\"/files/zip/26clabq4v2.zip\"><button>Accept</button></form>");
        _bench.Cms.File("/files/zip/26clabq4v2.zip", Files.Zip(
            (LabSourceTests.Member, LabSourceTests.Csv(LabSourceTests.Row("G0480", rate: "00013.00"), LabSourceTests.Row("G0480", "QW", rate: "00013.00"), LabSourceTests.Row("G0476", effective: "20261101", indicator: "L", rate: "00000.00"))),
            ("padding", new byte[100_000])));
        await _bench.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin')",
            new { sha = PageText.Sha256("The terms.") });
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Revised));

        _bench.Cms.Links(FakeCms.LabPage, original, revised);
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Name));
        Assert.Equal([13.00m, 13.00m], await _bench.PricesAsync("rate_clfs", "rate", "G0480", "2026-12-01"));
    }

    // As CMS revised the third quarter of 2025: the row kept its page address, its link text became 25CLABQ3V2, and the
    // original's row was gone.
    [Fact]
    [Trait("Req", "ING-22")]
    public async Task A_quarter_renamed_to_its_revised_version_on_the_same_page_replaces_it()
    {
        const string Revised = "26CLABQ4V2";
        const string RevisedLicense = "https://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4v2.zip";
        await _bench.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin')",
            new { sha = PageText.Sha256("The terms.") });
        await _bench.CheckAsync();
        Assert.Equal("published", await _bench.StatusAsync(Name));

        _bench.Cms.Links(FakeCms.LabPage, (Revised, "/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4"));
        _bench.Cms.Links($"{FakeCms.LabPage}/26clabq4", (Revised, RevisedLicense));
        _bench.Cms.Page(RevisedLicense, "<h1>The terms.</h1><form action=\"/files/zip/26clabq4v2.zip\"><button>Accept</button></form>");
        _bench.Cms.File("/files/zip/26clabq4v2.zip", Files.Zip(
            (LabSourceTests.Member, LabSourceTests.Csv(LabSourceTests.Row("G0480", rate: "00013.00"), LabSourceTests.Row("G0480", "QW", rate: "00013.00"), LabSourceTests.Row("G0476", effective: "20261101", indicator: "L", rate: "00000.00"))),
            ("padding", new byte[100_000])));
        await _bench.CheckAsync();

        Assert.Equal("published", await _bench.StatusAsync(Revised));
        Assert.Equal([13.00m, 13.00m], await _bench.PricesAsync("rate_clfs", "rate", "G0480", "2026-12-01"));
    }
}
