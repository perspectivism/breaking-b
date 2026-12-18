using System.Globalization;
using System.IO.Compression;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): each 2026 clinical laboratory fee schedule quarter, loaded from its comma-separated copy under
/// an accepted license, against the text copy in the same file, for every row. This checks reading, not an independent
/// calculation. The collection fees and the smear tests' floor are checked against amounts CMS states elsewhere. Skipped where the licensed copies are not in data/licensed/, as in CI; it writes nothing,
/// and reports counts and row positions only, never codes.
/// Expected rates: the text copies of 26CLABQ1 to 26CLABQ4, from
/// https://www.cms.gov/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files, retrieved 2026-12-12.
/// Expected collection fees: MM14345 and transmittal R13576CP, "CMS pays a general specimen collection fee of $9.34", and
/// $11.34 in a skilled nursing facility or for a home health agency. Smear tests' floor: transmittal R13514CP, "The CY
/// 2026 national minimum payment amount is $18.54". All from https://www.cms.gov, retrieved 2026-12-18.
/// </summary>
public sealed class LabLicensedTests
{
    private const string License = "https://www.cms.gov/apps/ama/license.asp?file=/files/zip/";

    private static readonly (string Code, decimal Fee)[] CollectionFees = [("G0471", 11.34m), ("P9612", 9.34m), ("P9615", 9.34m)];

    // The HCPCS Level II codes of the tests R13514CP gives the minimum.
    private static readonly string[] Smears = ["G0123", "G0143", "G0144", "G0145", "G0147", "G0148", "Q0111", "Q0115", "P3000"];

    private const decimal SmearMinimum = 18.54m;

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    [Theory]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-07")]
    [Trait("Rule", "clinical-lab.rate")]
    [InlineData(1, "2026-03-31")]
    [InlineData(2, "2026-06-30")]
    [InlineData(3, "2026-09-30")]
    [InlineData(4, "2026-12-31")]
    public async Task Every_rate_of_a_quarter_prices_as_its_text_copy_lists_it(int quarter, string last)
    {
        var file = $"26clabq{quarter}.zip";
        var path = Path.Combine(Folder, file);
        LicensedFiles.Require(path);
        var day = DateOnly.ParseExact(last, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var data = await LoadAsync(path, file, $"26CLABQ{quarter}");
        data = data with { Codes = Sample.Codes(data.Lab.Releases.Single().Data.Rates.Keys.Select(k => k.Code).Distinct(), ["QW"]) };

        var (compared, mismatched) = (0, new List<string>());
        foreach (var row in Rows(path))
        {
            // A rate the contractor sets, or one not yet in effect on the day, gives no amount.
            decimal? expected = row.Indicator == "N" && row.Effective <= day ? row.Rate : null;
            var line = new LineRequest { Id = "1", Code = row.Code, Modifiers = row.Modifier.Length == 0 ? [] : [row.Modifier], DateOfService = day, Units = 1 };
            var amounts = Sample.Price(line, data).Amounts;
            compared++;
            if (amounts[AmountKind.FeeSchedule].Value != expected || (expected is not null && amounts[AmountKind.PatientResponsibility].Value != 0m))
            {
                mismatched.Add($"row {row.Position}");
            }
        }

        Assert.True(compared > 2000, $"{compared} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {compared} differ, such as {string.Join(", ", mismatched.Take(20))}");

        decimal? Fee(string code) => Sample.Price(new LineRequest { Id = "1", Code = code, DateOfService = day, Units = 1 }, data).Amounts[AmountKind.FeeSchedule].Value;
        Assert.All(CollectionFees, c => Assert.Equal(c.Fee, Fee(c.Code)));
        Assert.All(Smears, c => Assert.True(Fee(c) >= SmearMinimum, c));
    }

    private static async Task<Snapshot> LoadAsync(string path, string file, string release)
    {
        await using var bench = await Bench.CreateAsync("clinical-lab");
        bench.Cms.Links(FakeCms.LabPage, (release, $"/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/{release.ToLowerInvariant()}"));
        bench.Cms.Links($"{FakeCms.LabPage}/{release.ToLowerInvariant()}", (release, License + file));
        bench.Cms.Page(License + file, "<h1>Made-up terms.</h1>");
        bench.Cms.File("/files/zip/" + file, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256("Made-up terms.") });
        await bench.CheckAsync();
        var held = await bench.QueryAsync<string>("SELECT coalesce(held_detail, '') FROM release.release WHERE name = @name", new { name = release });
        Assert.True(await bench.StatusAsync(release) == "published", held);
        await using var connection = await bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }

    // The rows of the text copy: seven fields split by "~", after title rows that differ from quarter to quarter.
    private static IEnumerable<Row> Rows(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.Entries.Single(e => e.Name.Contains("CLFS", StringComparison.Ordinal) && e.Name.EndsWith(".txt", StringComparison.Ordinal));
        using var reader = new StreamReader(entry.Open(), System.Text.Encoding.Latin1);
        var position = 0;
        while (reader.ReadLine() is { } text)
        {
            position++;
            if (text.Split('~') is [var year, var code, var modifier, var effective, var indicator, var rate, _] && year.Length == 4 && year.All(char.IsAsciiDigit))
            {
                yield return new Row(
                    position,
                    code.Trim(),
                    modifier.Trim(),
                    DateOnly.ParseExact(effective.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture),
                    indicator.Trim(),
                    decimal.Parse(rate.Trim(), CultureInfo.InvariantCulture));
            }
        }
    }

    private sealed record Row(int Position, string Code, string Modifier, DateOnly Effective, string Indicator, decimal Rate);
}
