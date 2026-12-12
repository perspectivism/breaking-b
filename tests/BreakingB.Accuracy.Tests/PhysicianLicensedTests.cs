using System.Globalization;
using System.IO.Compression;
using BreakingB.Engine;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): the physician fee schedule against CMS's national payment amount file, for every HCPCS
/// Level II row, where the licensed copies are in data/licensed/. The relative values load as ingestion
/// loads them without a license, so Level I rows are dropped. Skipped elsewhere; it writes nothing, so no amount from
/// these files is committed.
/// Expected amounts: PFALL27A.txt in pfrev27a-posted-11-12-2026.zip, from
/// https://www.cms.gov/medicare/payment/fee-schedules/physician/national-payment-amount-file, retrieved 2026-12-11.
/// </summary>
public sealed class PhysicianLicensedTests
{
    private const string Page = "https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files";
    private const string RelativeValues = "rvu27a-updated-11-24-2026.zip";
    private const string PaymentAmounts = "pfrev27a-posted-11-12-2026.zip";
    private const string Release = "RVU27A";

    // The payment amount file was posted before the relative value file's update of 2026-11-24, which changed this code.
    private static readonly HashSet<string> ChangedSince = ["G0903"];

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ADJ-10")]
    [Trait("Rule", "physician-fee-schedule.formula")]
    [Trait("Rule", "physician-fee-schedule.imaging-cap")]
    public async Task Every_level_two_amount_matches_the_national_payment_amount_file()
    {
        var (relative, amounts) = (Path.Combine(Folder, RelativeValues), Path.Combine(Folder, PaymentAmounts));
        Assert.SkipUnless(File.Exists(relative) && File.Exists(amounts), "No licensed files here.");
        var zips = Localities(relative).Select((l, i) => (l, Zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.l, z => z.Zip);
        var data = await LoadAsync(relative, zips);
        data = data with { Codes = Sample.Codes(data.Physician.Releases.Single().Data.Codes, ["TC"]) };

        var (compared, mismatched) = (0, new List<string>());
        foreach (var row in Rows(amounts))
        {
            foreach (var (setting, expected) in new[] { (PhysicianSystem.NonFacility, row.NonFacility), (PhysicianSystem.Facility, row.Facility) })
            {
                var line = new LineRequest
                {
                    Id = "1",
                    Code = row.Code,
                    Modifiers = row.Modifier.Length == 0 ? [] : [row.Modifier],
                    DateOfService = new DateOnly(2027, 1, 15),
                    Zip = zips[(row.Contractor, row.Locality)],
                    Setting = setting,
                    Qualifying = row.Qualifying,
                };
                var actual = Sample.Price(line, data).Amounts[AmountKind.Allowed].Value;
                compared++;
                if (actual != expected && !ChangedSince.Contains(row.Code))
                {
                    mismatched.Add($"{row.Code} {row.Modifier} {row.Contractor}/{row.Locality} {setting} qp={row.Qualifying}: {expected} expected, {actual?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
                }
            }
        }

        Assert.True(compared > 100_000, $"{compared} amounts compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {compared} differ, such as:\n{string.Join('\n', mismatched.Take(20))}");
    }

    // The contractors and localities of the release's GPCI file, which the ZIP code file must list too.
    private static List<(string Contractor, string Locality)> Localities(string relative)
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

    private static async Task<Snapshot> LoadAsync(string relative, Dictionary<(string Contractor, string Locality), string> zips)
    {
        await using var bench = await Bench.CreateAsync("physician-fee-schedule", "zip-locality");
        bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, [.. zips.Select(z => $"XX{z.Value}{z.Key.Contractor}{z.Key.Locality} Z9   0 A".PadRight(75) + "20271")]));
        bench.Cms.Links(Page, (Release, "/medicare/payment/fee-schedules/physician/pfs-relative-value-files/rvu27a"));
        bench.Cms.Links($"{Page}/rvu27a", ("RVU27A - Updated 11/24/2026 (ZIP)", "/files/zip/" + RelativeValues));
        bench.Cms.File("/files/zip/" + RelativeValues, await File.ReadAllBytesAsync(relative, TestContext.Current.CancellationToken));
        await bench.CheckAsync();
        var held = await bench.QueryAsync<string>("SELECT coalesce(held_detail, '') FROM release.release WHERE name = @name", new { name = Release });
        Assert.True(await bench.StatusAsync(Release) == "published", held);
        await using var connection = await bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }

    // The paid statuses' Level II rows, by the positions in the file's layout (PF27PA.pdf); OPPS-capped rows carry the
    // capped amount. Level I codes and modifiers are skipped unread.
    private static IEnumerable<Row> Rows(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.Entries.Single(e => e.Name.StartsWith("PFALL", StringComparison.Ordinal) && e.Name.EndsWith(".txt", StringComparison.Ordinal));
        using var reader = new StreamReader(entry.Open(), System.Text.Encoding.Latin1);
        while (reader.ReadLine() is { } text)
        {
            if (text.Length < 133)
            {
                continue;
            }

            string At(int from, int to) => text[(from - 1)..to].Trim();
            var (code, modifier) = (At(22, 26), At(30, 31));
            if (CodeShape.IsLevelOne(code) || CodeShape.IsLevelOneModifier(modifier) || At(69, 69) is not ("A" or "R" or "T"))
            {
                continue;
            }

            decimal Amount(int from, int to) => decimal.Parse(At(from, to), CultureInfo.InvariantCulture);
            var capped = At(103, 103) == "1";
            yield return new Row(
                code,
                modifier,
                At(9, 13),
                At(17, 18),
                capped ? Math.Min(Amount(35, 44), Amount(107, 116)) : Amount(35, 44),
                capped ? Math.Min(Amount(48, 57), Amount(120, 129)) : Amount(48, 57),
                At(133, 133) == "1");
        }
    }

    private sealed record Row(string Code, string Modifier, string Contractor, string Locality, decimal NonFacility, decimal Facility, bool Qualifying);
}
