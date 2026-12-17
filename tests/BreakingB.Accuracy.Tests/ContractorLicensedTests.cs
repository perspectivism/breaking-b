using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;
using BreakingB.Engine;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): First Coast's 2026 contractor-priced fees for Florida localities 03, 04 and 99, loaded as
/// ingestion loads them without a license, with the 2026 relative values whose status C sends a code to them, priced
/// against the same files read here on their own: for every HCPCS Level II row, the participating, non-participating and
/// limiting charge amounts the contractor lists. Skipped where the maintainer's copies are not in data/licensed/, as in
/// CI; it writes nothing, and reports counts and row positions only, never codes.
/// Expected amounts: mpfsdb-fl03-c-2026.zip, mpfsdb-fl04-c-2026.zip and mpfsdb-fl99-c-2026.zip, from
/// https://medicare.fcso.com/fees, retrieved 2026-12-08 (a Medicare contractor's published amounts for the rates it sets).
/// </summary>
public sealed class ContractorLicensedTests
{
    private const string Page = "https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files";
    private const string RelativeValues = "rvu26d-updated-08-26-2026.zip";
    private const string Release = "RVU26D";
    private const string Contractor = "09102";
    private const string Terms = "https://medicare.fcso.com/help-and-references/terms-use";

    private static readonly string[] Localities = ["03", "04", "99"];

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    private static readonly DateOnly Day = new(2026, 12, 15);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "PS-09")]
    [Trait("Req", "PS-03")]
    [Trait("Rule", "physician-fee-schedule.contractor-fee")]
    [Trait("Rule", "physician-fee-schedule.participation")]
    [Trait("Rule", "physician-fee-schedule.limiting-charge")]
    public async Task Every_level_two_fee_prices_as_the_contractor_lists_it()
    {
        var files = Localities.Select(l => Path.Combine(Folder, FileName(l))).Append(Path.Combine(Folder, RelativeValues)).ToList();
        LicensedFiles.Require(files);
        var zips = GpciLocalities(Path.Combine(Folder, RelativeValues)).Select((l, i) => (l, Zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.l, z => z.Zip);
        var data = await LoadAsync(zips);
        Assert.Equal(3, data.ContractorFees.Releases.Count);
        // The NCCI tables are loaded but empty, so the charge is compared with the limiting charge on every row.
        data = data with
        {
            Codes = Sample.Codes(data.Physician.Releases.Single().Data.Codes, ["TC"]),
            AddOnEdits = Sample.MadeUp("ncci-add-on", new AddOnEdits(FrozenDictionary<string, AddOnEdit[]>.Empty, false)),
            PractitionerPairs = Sample.MadeUp("ncci-ptp-practitioner", new PairEdits(Sample.MadeUpRow.File, [], false)),
            PractitionerUnitLimits = Sample.MadeUp("ncci-mue-practitioner", new UnitLimits(FrozenDictionary<string, UnitLimit>.Empty, false)),
        };

        var (compared, mismatched) = (0, new List<string>());
        foreach (var locality in Localities)
        {
            var rows = Rows(Path.Combine(Folder, FileName(locality))).ToList();
            var facility = rows.Where(r => r.Note == "#").Select(r => (r.Code, r.Modifier)).ToHashSet();
            foreach (var row in rows.Where(r => !CodeShape.IsLevelOne(r.Code) && !CodeShape.IsLevelOneModifier(r.Modifier)))
            {
                // A row without the facility note is the amount in every setting the contractor lists no other for.
                var settings = row.Note == "#" ? [PhysicianSystem.Facility]
                    : facility.Contains((row.Code, row.Modifier)) ? new[] { PhysicianSystem.NonFacility }
                    : [PhysicianSystem.NonFacility, PhysicianSystem.Facility];
                foreach (var setting in settings)
                {
                    var line = new LineRequest
                    {
                        Id = "1",
                        Code = row.Code,
                        Modifiers = row.Modifier.Length == 0 ? [] : [row.Modifier],
                        DateOfService = Day,
                        Zip = zips[(Contractor, locality)],
                        Setting = setting,
                        ProviderType = ProviderType.Physician,
                        Charge = 1_000_000,
                    };
                    var allowed = Sample.Price(line, data).Amounts[AmountKind.Allowed];
                    var participating = allowed.Value;
                    var nonParticipating = Sample.Price(line with { Participation = Participation.NonParticipating }, data).Amounts[AmountKind.Allowed].Value;
                    var review = Sample.Price(line with { Participation = Participation.NonAssigned }, data).Facts.ChargeReview;
                    var limiting = review.LimitingCharge;
                    compared++;
                    if (participating != row.Par || nonParticipating != row.Nonpar || limiting != row.LimitingCharge)
                    {
                        mismatched.Add($"locality {locality} row {row.Position} {setting}: {allowed.Reason?.Code ?? review.Reason?.Code}");
                    }
                }
            }
        }

        Assert.True(compared > 90, $"{compared} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {compared} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    private static string FileName(string locality) => $"mpfsdb-fl{locality}-c-2026.zip";

    private static async Task<Snapshot> LoadAsync(Dictionary<(string Contractor, string Locality), string> zips)
    {
        await using var bench = await Bench.CreateAsync("physician-fee-schedule", "zip-locality", "contractor-fees-first-coast");
        bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, [.. zips.Select(z => $"XX{z.Value}{z.Key.Contractor}{z.Key.Locality} Z9   0 A".PadRight(75) + "20264")]));
        bench.Cms.Links(Page, (Release, "/medicare/payment/fee-schedules/physician/pfs-relative-value-files/rvu26d"));
        bench.Cms.Links($"{Page}/rvu26d", ("RVU26D - Updated 08/26/2026 (ZIP)", "/files/zip/" + RelativeValues));
        bench.Cms.File("/files/zip/" + RelativeValues, await File.ReadAllBytesAsync(Path.Combine(Folder, RelativeValues), Cancel));

        // The page's layout: a line for each locality, its archive and its PDF both linked as "Download".
        bench.Cms.Page("https://medicare.fcso.com/fees", string.Concat(Localities.Select(l =>
            $"<p>Loc {l} <a href=\"/data/fees/2026/mpfsdb-fl{l}-c-2026.zip\">Download</a> | <a href=\"/data/fees/2026/mpfsdb-fl{l}-c-2026.pdf\">Download</a></p>")));
        const string TermsPage = "<article><p>You may download and make copies of the content and other downloadable items displayed on this site for personal, noncommercial use only.</p></article>";
        bench.Cms.Page(Terms, TermsPage);

        // Nothing of First Coast's is used until an Admin accepts its terms (ADR 0050).
        await bench.ExecuteAsync(
            "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('contractor-fees-first-coast', 'use', @sha256, 'x', 'admin')",
            new { sha256 = BreakingB.Ingestion.Download.PageText.Sha256(BreakingB.Ingestion.Download.PageText.Main(TermsPage, "article")!) });
        foreach (var locality in Localities)
        {
            bench.Cms.File($"https://medicare.fcso.com/data/fees/2026/{FileName(locality)}", await File.ReadAllBytesAsync(Path.Combine(Folder, FileName(locality)), Cancel));
        }

        await bench.CheckAsync();
        var held = await bench.ListAsync<string>("SELECT name || ': ' || status || ' ' || coalesce(held_detail, '') FROM release.release WHERE status <> 'published' ORDER BY name");
        Assert.True(await bench.StatusAsync(Release) == "published", string.Join("; ", held));
        foreach (var locality in Localities)
        {
            Assert.True(await bench.StatusAsync($"First Coast contractor-priced fees 2026, Florida locality {locality}") == "published", string.Join("; ", held));
        }

        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }

    // The contractors and localities of the release's GPCI file, which the ZIP code file must list too.
    private static List<(string Contractor, string Locality)> GpciLocalities(string relative)
    {
        using var archive = ZipFile.OpenRead(relative);
        using var reader = new StreamReader(archive.Entries.Single(e => e.Name.StartsWith("GPCI", StringComparison.Ordinal) && e.Name.EndsWith(".csv", StringComparison.Ordinal)).Open());
        var found = new List<(string, string)>();
        while (reader.ReadLine() is { } text)
        {
            if (text.Split(',') is [var contractor, _, var locality, ..] && contractor.Length == 5 && contractor.All(char.IsAsciiDigit) && locality.Length == 2)
            {
                found.Add((contractor, locality));
            }
        }

        return found;
    }

    // The tab-separated copy: note, code, modifier, and the three amounts (First Coast's PDF legend).
    private static IEnumerable<Row> Rows(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.Entries.Single(e => e.Name.EndsWith(".txt", StringComparison.Ordinal));
        using var reader = new StreamReader(entry.Open(), System.Text.Encoding.Latin1);
        var position = 0;
        while (reader.ReadLine() is { } text)
        {
            position++;
            if (text.Split('\t') is [var note, var code, var modifier, var par, var nonpar, var limiting])
            {
                static decimal Amount(string value) => decimal.Parse(value.Trim(), CultureInfo.InvariantCulture);
                yield return new Row(position, note.Trim(), code.Trim(), modifier.Trim(), Amount(par), Amount(nonpar), Amount(limiting));
            }
        }
    }

    private sealed record Row(int Position, string Note, string Code, string Modifier, decimal Par, decimal Nonpar, decimal LimitingCharge);
}
