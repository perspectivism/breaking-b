using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using BreakingB.Engine;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): the physician fee schedule against CMS's national payment amount files, for every row of
/// every locality, Level I rows under an accepted license (decision 0046), in each quarter's release paired with its own
/// relative value file. 26A and 27A are CMS's whole schedules; 26B to 26D hold the rows CMS revised that quarter. Failures
/// name a Level I row by its line in the file, never by its code. Skipped where the files are not, as in CI; it writes
/// nothing, so no amount or code from these files is committed.
/// Expected amounts: the PFREV releases on https://www.cms.gov/medicare/payment/fee-schedules/physician/national-payment-amount-file,
/// retrieved 2026-12-16 (27A on 2026-12-19), with relative values from https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files,
/// retrieved 2026-12-16 (RVU27A on 2026-12-19).
/// </summary>
public sealed class PhysicianLicensedTests
{
    private const string Page = "https://www.cms.gov/medicare/payment/fee-schedules/physician/pfs-relative-value-files";

    // Each payment amount file with the relative value release CMS posted for the same quarter, the link text CMS gives that
    // release, a date of service in the quarter, and the ZIP code file's effective year and quarter.
    private static readonly Quarter[] Quarters =
    [
        new("26A", "rvu26a.zip", "RVU26A - Updated 12/29/2025 (ZIP)", "pfrev26a-updated-12-29-2025.zip", new(2026, 1, 15), "20261"),
        new("26B", "rvu26b-updated-05-01-2026.zip", "RVU26B - Updated 05/01/2026 (ZIP)", "pfrev26b-updated-03-10-2026.zip", new(2026, 4, 15), "20262"),
        new("26C", "rvu26c-updated-06-30-2026.zip", "RVU26C - Updated 06/30/2026 (ZIP)", "pfrev26c-posted-06-30-2026.zip", new(2026, 7, 15), "20263"),
        new("26D", "rvu26d-updated-08-26-2026.zip", "RVU26D - Updated 08/26/2026 (ZIP)", "pfrev26d-posted-08-25-2026.zip", new(2026, 10, 15), "20264"),
        new("27A", "rvu27a-updated-12-17-2026.zip", "RVU27A - Updated 12/17/2026 (ZIP)", "pfrev27a-posted-12-17-2026.zip", new(2027, 1, 15), "20271"),
    ];

    public static TheoryData<string, bool> Cases()
    {
        var cases = new TheoryData<string, bool>();
        foreach (var quarter in Quarters)
        {
            cases.Add(quarter.Name, false);
            cases.Add(quarter.Name, true);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ADJ-10")]
    [Trait("Req", "CPT-02")]
    [Trait("Rule", "physician-fee-schedule.formula")]
    [Trait("Rule", "physician-fee-schedule.imaging-cap")]
    public async Task Every_amount_matches_the_national_payment_amount_file(string name, bool levelOne)
    {
        var quarter = Quarters.Single(q => q.Name == name);
        var (relative, amounts) = (Path.Combine(LicensedFiles.Folder, quarter.RelativeValues), Path.Combine(LicensedFiles.Folder, quarter.Amounts));
        LicensedFiles.Require(relative, amounts);
        var zips = Localities(relative).Select((l, i) => (l, Zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.l, z => z.Zip);
        var (data, _) = await LoadAsync(quarter, relative, zips, levelOne, dental: false);

        // A revision file may revise rows of one level only, so a level can have none; the file as a whole cannot.
        var all = Rows(amounts).ToList();
        Assert.NotEmpty(all);
        var rows = all.Where(r => r.LevelOne == levelOne).ToList();
        var modifiers = rows.Select(r => r.Modifier).Where(m => m.Length > 0).Append("TC").Distinct().ToList();
        data = data with { Codes = Sample.Codes(data.Physician.Releases.Single().Data.Codes, modifiers) };

        // Pricing only reads the snapshot, so the rows are priced in parallel; a race would show as a mismatch.
        // The file also lists a non-facility amount for an interpretation of an abnormal smear (PC/TC indicator 8), which the
        // relative value file's layout says is paid for a hospital's inpatients alone: "No payment is recognized" for "hospital
        // outpatients or non-hospital patients" (RVU27A.pdf, attachment A). There the estimate must refuse it, with the reason.
        var rates = data.Physician.Releases.Single().Data;
        var mismatched = new ConcurrentBag<string>();
        var (compared, refused) = (0, 0);

        // Three tests billed whole by a code of their own have one technical code after them that adds up with the rest.
        Assert.Equal(levelOne ? 3 : 0, rates.Codes.Count(c => rates.Find(c) is { MultipleProcedure: "6" } && rates.TechnicalOnly(c) is not null));
        Parallel.ForEach(rows, row =>
        {
            foreach (var (setting, expected) in new[] { (PhysicianSystem.NonFacility, row.NonFacility), (PhysicianSystem.Facility, row.Facility) })
            {
                var line = new LineRequest
                {
                    Id = "1",
                    Code = row.Code,
                    Modifiers = row.Modifier.Length == 0 ? [] : [row.Modifier],
                    DateOfService = quarter.Service,
                    Zip = zips[(row.Contractor, row.Locality)],
                    Setting = setting,
                    Qualifying = row.Qualifying,
                };
                var priced = Sample.PriceLine(line, data);
                var allowed = priced.Estimates.Count > 0 ? priced.Estimates[0].Amounts[AmountKind.Allowed] : null;
                var actual = allowed?.Value;
                Interlocked.Increment(ref compared);
                if (setting == PhysicianSystem.NonFacility && rates.Find(row.Code, row.Modifier)?.Pctc == "8")
                {
                    Interlocked.Increment(ref refused);
                    if (actual is null && allowed?.Reason?.Code == ReasonCodes.MedicareDoesNotPay)
                    {
                        continue;
                    }
                }

                if (actual != expected)
                {
                    mismatched.Add($"{(row.LevelOne ? $"Level I row at line {row.Line} of {row.File}" : $"{row.Code} {row.Modifier}")} {row.Contractor}/{row.Locality} {setting} qp={row.Qualifying}: {expected} expected, {actual?.ToString(CultureInfo.InvariantCulture) ?? allowed?.Reason?.Code ?? priced.Unavailable?.Code ?? "none"}");
                }
            }
        });

        Assert.Equal(rows.Count * 2, compared);
        Assert.True(compared >= quarter.Least, $"{compared} amounts compared");
        TestContext.Current.SendDiagnosticMessage($"{quarter.Name} {(levelOne ? "Level I" : "Level II")}: {compared} amounts compared, {refused} of them not payable outside a hospital, {mismatched.Count} differ");
        Assert.True(mismatched.IsEmpty, $"{quarter.Name}: {mismatched.Count} of {compared} differ, such as:\n{string.Join('\n', mismatched.Order(StringComparer.Ordinal).Take(20))}");
    }

    /// <summary>
    /// Both sides of a diagnostic imaging, cardiovascular or ophthalmology service under bilateral indicator 0 or 2 pay
    /// CMS's amount for one code: the relative value file's layout pays them "100% of the fee schedule amount for a single
    /// code" (RVU27A.pdf, bilateral surgery indicator), so the diagnostic reduction does not take the second side as a
    /// second service. Checked for every such row of 27A in every locality, as an RT and LT pair and, under indicator 2,
    /// as one line of 2 units, against the national payment amount file's amount for the code. Rows the OPPS amount caps
    /// are left out: CMS does not say how the cap applies to a pair (open items).
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.bilateral")]
    [Trait("Rule", "physician-fee-schedule.multiple-procedures")]
    public async Task Both_sides_of_a_diagnostic_service_paid_as_one_code_pay_the_published_amount_for_one()
    {
        var quarter = Quarters.Single(q => q.Name == "27A");
        var (relative, amounts) = (Path.Combine(LicensedFiles.Folder, quarter.RelativeValues), Path.Combine(LicensedFiles.Folder, quarter.Amounts));
        LicensedFiles.Require(relative, amounts);
        var zips = Localities(relative).Select((l, i) => (l, Zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.l, z => z.Zip);
        var (data, _) = await LoadAsync(quarter, relative, zips, levelOne: true, dental: false);
        var rates = data.Physician.Releases.Single().Data;
        data = data with { Codes = Sample.Codes(rates.Codes, ["LT", "RT", "TC"]) };
        var rows = Rows(amounts)
            .Where(r => r.Modifier.Length == 0 && rates.Find(r.Code) is { MultipleProcedure: "4" or "6" or "7", Bilateral: "0" or "2", Opps.Caps: false })
            .ToList();
        Assert.True(rows.Count >= 1_000, $"{rows.Count} rows");

        var mismatched = new ConcurrentBag<string>();
        var compared = 0;
        Parallel.ForEach(rows, row =>
        {
            foreach (var (setting, expected) in new[] { (PhysicianSystem.NonFacility, row.NonFacility), (PhysicianSystem.Facility, row.Facility) })
            {
                LineRequest Side(string id, params string[] modifiers) => new()
                {
                    Id = id,
                    Code = row.Code,
                    Modifiers = modifiers,
                    DateOfService = quarter.Service,
                    Zip = zips[(row.Contractor, row.Locality)],
                    Setting = setting,
                    Qualifying = row.Qualifying,
                };

                List<(string How, IReadOnlyList<LineRequest> Lines)> ways = [("RT and LT", [Side("1", "RT"), Side("2", "LT")])];
                if (rates.Find(row.Code)!.Bilateral == "2")
                {
                    ways.Add(("2 units", [Side("1") with { Units = 2 }]));
                }

                foreach (var (how, lines) in ways)
                {
                    var amounts = Sample.PriceLines(lines, data).Select(l => l.Estimates.Count > 0 ? l.Estimates[0].Amounts[AmountKind.Allowed].Value : null).ToList();
                    decimal? actual = amounts.Any(a => a is null) ? null : amounts.Sum(a => a!.Value);
                    Interlocked.Increment(ref compared);
                    if (actual != expected)
                    {
                        mismatched.Add($"{(row.LevelOne ? $"Level I row at line {row.Line} of {row.File}" : row.Code)} {row.Contractor}/{row.Locality} {setting} qp={row.Qualifying} {how}: {expected} expected, {actual?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
                    }
                }
            }
        });

        TestContext.Current.SendDiagnosticMessage($"27A diagnostic services for both sides: {compared} compared, {mismatched.Count} differ");
        Assert.True(mismatched.IsEmpty, $"{mismatched.Count} of {compared} differ, such as:\n{string.Join('\n', mismatched.Order(StringComparer.Ordinal).Take(20))}");
    }

    /// <summary>
    /// A first annual wellness visit in Florida locality 99, at CMS's published amount (PFALL26AR.txt, nonqualifying: 173.61),
    /// costs the patient nothing and leaves the deductible as it was (42 CFR 410.152(l) and 410.160(b)): Medicare pays all of
    /// it less 2 percent of sequestration, 173.61 x 0.98 = 170.14.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    public async Task A_wellness_visit_costs_the_patient_nothing_at_the_published_amount()
    {
        var quarter = Quarters.Single(q => q.Name == "26D");
        var relative = Path.Combine(LicensedFiles.Folder, quarter.RelativeValues);
        LicensedFiles.Require(relative);
        var zips = Localities(relative).Select((l, i) => (l, Zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.l, z => z.Zip);
        var (data, _) = await LoadAsync(quarter, relative, zips, levelOne: false, dental: false);
        data = data with { Codes = Sample.Codes(data.Physician.Releases.Single().Data.Codes, []) };

        var line = new LineRequest { Id = "1", Code = "G0438", DateOfService = quarter.Service, Zip = zips[("09102", "99")], Setting = PhysicianSystem.NonFacility, Qualifying = false };
        var request = new PricingRequest { Lines = [line], Deductibles = new Dictionary<int, Deductible> { [2026] = new(DeductibleStatus.NotMet) } };
        var result = PricingEngine.Standard.Price(request, data).Requested!;
        var amounts = Assert.Single(Assert.Single(result.Lines).Estimates).Amounts;
        Assert.Equal([173.61m, 170.14m, 0m], new[] { AmountKind.Allowed, AmountKind.MedicarePayment, AmountKind.PatientResponsibility }.Select(k => amounts[k].Value!.Value));
    }

    /// <summary>
    /// Under an accepted ADA license (CPT-11), every dental row of the relative value file loads with its status and
    /// description, and none is priced from relative values: CMS gives dental rows status R, I or N and no relative values,
    /// its layout says a covered status R service is contractor priced (RVU26D.pdf, RVU27A.pdf), and the national payment
    /// amount files have no dental row. With no contractor's dental fees loaded, R is left to the contractor; Medicare
    /// does not pay I and N. Failures name a row by its line, never by its code.
    /// </summary>
    [Theory]
    [InlineData("26D", "PPRRVU2026_Oct_nonQPP.csv")]
    [InlineData("27A", "PPRRVU2027_Jan.csv")]
    [Trait("Req", "TST-04")]
    [Trait("Req", "CPT-11")]
    [Trait("Req", "PS-09")]
    [Trait("Rule", "physician-fee-schedule.status")]
    public async Task Under_the_ADA_license_every_dental_row_loads_and_none_is_priced_from_relative_values(string name, string member)
    {
        var quarter = Quarters.Single(q => q.Name == name);
        var relative = Path.Combine(LicensedFiles.Folder, quarter.RelativeValues);
        LicensedFiles.Require(relative);
        var zips = Localities(relative).Select((l, i) => (l, Zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.l, z => z.Zip);
        var (data, descriptions) = await LoadAsync(quarter, relative, zips, levelOne: true, dental: true);
        var rows = DentalRows(relative, member).ToList();
        Assert.NotEmpty(rows);
        Assert.Equal(rows.Where(r => r.Described).Select(r => r.Code).Distinct().Count(), descriptions);

        var rates = data.Physician.Releases.Single().Data;
        data = data with { Codes = Sample.Codes(rates.Codes, [.. rows.Select(r => r.Modifier).Where(m => m.Length > 0).Append("TC").Distinct()]) };
        var zip = zips.Values.First();
        var wrong = new List<string>();
        foreach (var row in rows)
        {
            if (rates.Find(row.Code, row.Modifier)?.Status is var loaded && loaded != row.Status)
            {
                wrong.Add($"line {row.Line}: status {row.Status} in the file, {loaded ?? "no row"} loaded");
                continue;
            }

            var line = new LineRequest
            {
                Id = "1",
                Code = row.Code,
                Modifiers = row.Modifier.Length == 0 ? [] : [row.Modifier],
                DateOfService = quarter.Service,
                Zip = zip,
                Setting = PhysicianSystem.NonFacility,
            };
            var priced = Sample.PriceLine(line, data);
            var allowed = priced.Estimates.Count > 0 ? priced.Estimates[0].Amounts[AmountKind.Allowed] : null;
            var outcome = allowed?.Value?.ToString(CultureInfo.InvariantCulture) ?? allowed?.Reason?.Code ?? priced.Unavailable?.Code ?? "none";
            var right = outcome == (row.Status == "R" ? ReasonCodes.ContractorPriced : ReasonCodes.MedicareDoesNotPay);
            if (!right)
            {
                wrong.Add($"line {row.Line}: status {row.Status} gave {outcome}");
            }
        }

        TestContext.Current.SendDiagnosticMessage($"{name}: {rows.Count} dental rows, {descriptions} descriptions, {wrong.Count} wrong");
        Assert.True(wrong.Count == 0, $"{name}: {wrong.Count} of {rows.Count} dental rows wrong, such as:\n{string.Join('\n', wrong.Take(20))}");
    }

    // The dental rows of the relative value file's CSV member, read apart from the loader: code, modifier, status, whether
    // a description is given, and the line.
    private static IEnumerable<DentalRow> DentalRows(string relative, string member)
    {
        using var archive = ZipFile.OpenRead(relative);
        using var reader = new StreamReader(archive.Entries.Single(e => e.Name == member).Open(), System.Text.Encoding.Latin1);
        var number = 0;
        while (reader.ReadLine() is { } text)
        {
            number++;
            if (Cells(text) is [var code, var modifier, var description, var status, ..] && CodeShape.IsDental(code))
            {
                yield return new DentalRow(code, modifier.Trim(), status.Trim(), description.Trim().Length > 0, number);
            }
        }
    }

    // One CSV line's cells, with quoted cells unquoted.
    private static List<string> Cells(string text)
    {
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (quoted)
            {
                if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString());
        return cells;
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

    /// <summary>
    /// Every visit with modifier B1 and B2 against the relative values CMS published for each with the 2027 final rule
    /// (updated 12/08/2026, retrieved 2026-12-26 from
    /// https://www.cms.gov/medicare/payment/fee-schedules/physician/federal-regulation-notices/cms-1848-f): its total relative
    /// value unit with the modifier times the conversion factor, nationally, outside a facility. Breaking B raises the amount
    /// already rounded to the cent, so a cent of rounding is allowed. CMS's file also lists the visits, which must be those
    /// read from Transmittal R13753CP. Reports counts, never a code.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-03")]
    [Trait("Rule", "physician-fee-schedule.visit-complexity")]
    public async Task The_visit_complexity_modifiers_pay_the_relative_values_CMS_published()
    {
        var quarter = Quarters.Single(q => q.Name == "27A");
        var (relative, adjusted) = (Path.Combine(LicensedFiles.Folder, quarter.RelativeValues), Path.Combine(LicensedFiles.Folder, "cy-2027-pfs-final-rule-mod-b1-b2-adjusted-rvus-updated-12-08-2026.zip"));
        LicensedFiles.Require(relative, adjusted);
        var read = PaymentModifierLicensedTests.Read("transmittal-14447", "r13753cp.pdf", sections: false).ToDictionary(r => r.Role, r => r.Modifiers);
        var zips = Localities(relative).Select((l, i) => (l, Zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.l, z => z.Zip);
        var (data, _) = await LoadAsync(quarter, relative, zips, levelOne: true, dental: false);
        data = data with { Codes = Sample.Codes(data.Physician.Releases.Single().Data.Codes, ["B1", "B2"]), PaymentModifiers = read };

        using var archive = ZipFile.OpenRead(adjusted);
        await using var member = archive.Entries.Single(e => e.Name.EndsWith("RVUs.xlsx", StringComparison.Ordinal)).Open();
        using var workbook = new MemoryStream();
        await member.CopyToAsync(workbook, TestContext.Current.CancellationToken);
        workbook.Position = 0;
        var rows = Workbook.Read(workbook, "adjusted.xlsx").Where(r => r.Length > 6 && CodeShape.IsLevelOne(r[0])).ToList();
        Assert.Equal(read["visit-complexity-codes"].Order(StringComparer.Ordinal), rows.Select(r => r[0]).Order(StringComparer.Ordinal));

        var (compared, wrong) = (0, 0);
        foreach (var row in rows)
        {
            foreach (var (modifiers, total) in new[] { (Array.Empty<string>(), row[4]), (["B1"], row[5]), (["B2"], row[6]) })
            {
                var line = new LineRequest { Id = "1", Code = row[0], Modifiers = modifiers, DateOfService = quarter.Service, Setting = PhysicianSystem.NonFacility, Qualifying = false };
                var allowed = Sample.Price(line, data).Amounts[AmountKind.Allowed].Value;
                var factor = data.Physician.Releases.Single().Data.Find(row[0])!.ConversionFactor;
                var expected = decimal.Round(decimal.Parse(total, NumberStyles.Float, CultureInfo.InvariantCulture) * factor, 2, MidpointRounding.AwayFromZero);
                compared++;
                wrong += allowed is { } amount && Math.Abs(amount - expected) <= 0.01m ? 0 : 1;
            }
        }

        TestContext.Current.SendDiagnosticMessage($"visit complexity: {compared} amounts compared, {wrong} differ by more than a cent");
        Assert.Equal((51, 0), (compared, wrong));
    }

    private static async Task<(Snapshot Data, int Descriptions)> LoadAsync(
        Quarter quarter, string relative, Dictionary<(string Contractor, string Locality), string> zips, bool levelOne, bool dental)
    {
        await using var bench = await Bench.CreateAsync("physician-fee-schedule", "zip-locality");
        if (levelOne)
        {
            // The license page CMS shows for the file's path, and an Admin's acceptance of its text.
            bench.Cms.Page("https://www.cms.gov/license/ama?file=/files/zip/" + quarter.RelativeValues, "<h1>The terms.</h1>");
            await bench.ExecuteAsync(
                """
                INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
                INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin');
                """,
                new { sha = BreakingB.Ingestion.Download.PageText.Sha256("The terms.") });
        }

        if (dental)
        {
            // An Admin's confirmation of the ADA notice (CPT-11).
            await bench.ExecuteAsync(
                "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @sha, 'x', 'admin')",
                new { sha = BreakingB.Admin.DentalNotice.Sha256 });
        }

        var release = "RVU" + quarter.Name;
        var releasePage = $"{Page}/{release.ToLowerInvariant()}";
        bench.Cms.Links(FakeCms.ZipPage, ("Zip Code to Carrier Locality File - Updated 11/19/2026 (ZIP)", "/files/zip/zip.zip"));
        bench.Cms.File("/files/zip/zip.zip", Files.Zips(1_000_000, [.. zips.Select(z => $"XX{z.Value}{z.Key.Contractor}{z.Key.Locality} Z9   0 A".PadRight(75) + quarter.ZipQuarter)]));
        bench.Cms.Links(Page, (release, new Uri(releasePage).AbsolutePath));
        bench.Cms.Links(releasePage, (quarter.LinkText, "/files/zip/" + quarter.RelativeValues));
        bench.Cms.File("/files/zip/" + quarter.RelativeValues, await File.ReadAllBytesAsync(relative, TestContext.Current.CancellationToken));
        await bench.CheckAsync();
        var held = await bench.QueryAsync<string>("SELECT coalesce(held_detail, '') FROM release.release WHERE name = @name", new { name = release });
        Assert.True(await bench.StatusAsync(release) == "published", held);
        await using var connection = await bench.Database.Source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var descriptions = await bench.QueryAsync<long>("SELECT count(DISTINCT code) FROM ref.dental_description WHERE description IS NOT NULL");
        return (await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle")), (int)descriptions);
    }

    // Every payment amount file of a release: 2027's one, whose column 133 says whether a row is a qualifying participant's,
    // and 2026's two inner archives, one of qualifying participants' amounts (_QP) and one of the others' (_nonQP).
    private static IEnumerable<Row> Rows(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        foreach (var entry in archive.Entries.Where(e => e.Name.EndsWith(".txt", StringComparison.Ordinal)))
        {
            foreach (var row in Rows(entry.Open(), entry.Name, qualifying: null))
            {
                yield return row;
            }
        }

        foreach (var inner in archive.Entries.Where(e => e.Name.EndsWith(".zip", StringComparison.Ordinal)))
        {
            var qualifying = inner.Name.Contains("_nonQP", StringComparison.Ordinal)
                ? false
                : inner.Name.Contains("_QP", StringComparison.Ordinal) ? true : throw new InvalidDataException($"{inner.Name} names neither kind of amount.");
            using var copy = new MemoryStream();
            using (var stream = inner.Open())
            {
                stream.CopyTo(copy);
            }

            copy.Position = 0;
            using var nested = new ZipArchive(copy);
            var text = nested.Entries.Single(e => e.Name.EndsWith(".txt", StringComparison.Ordinal));
            foreach (var row in Rows(text.Open(), $"{inner.Name}/{text.Name}", qualifying))
            {
                yield return row;
            }
        }
    }

    // The paid statuses' rows, by the positions in the file's layout (PF26PA.pdf, PF27PA.pdf); OPPS-capped rows carry the
    // capped amount. A row is Level I by its code or its modifier.
    private static IEnumerable<Row> Rows(Stream stream, string file, bool? qualifying)
    {
        using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
        var number = 0;
        while (reader.ReadLine() is { } text)
        {
            number++;
            if (text.Length < 129)
            {
                continue;
            }

            string At(int from, int to) => text[(from - 1)..to].Trim();
            var (code, modifier) = (At(22, 26), At(30, 31));
            if (At(69, 69) is not ("A" or "R" or "T"))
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
                qualifying ?? At(133, 133) switch
                {
                    "1" => true,
                    "9" => false,
                    var other => throw new InvalidDataException($"Line {number} of {file} has QPP indicator '{other}'."),
                },
                CodeShape.IsLevelOne(code) || CodeShape.IsLevelOneModifier(modifier),
                file,
                number);
        }
    }

    private sealed record Quarter(string Name, string RelativeValues, string LinkText, string Amounts, DateOnly Service, string ZipQuarter)
    {
        // A whole schedule compares hundreds of thousands of amounts at each level; a quarter's revisions, whatever it revised.
        public int Least => Name.EndsWith('A') ? 100_000 : 0;
    }

    private sealed record DentalRow(string Code, string Modifier, string Status, bool Described, int Line);

    private sealed record Row(
        string Code, string Modifier, string Contractor, string Locality, decimal NonFacility, decimal Facility, bool Qualifying, bool LevelOne, string File, int Line);
}
