using System.Collections.Frozen;
using BreakingB.Engine;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): CMS's October 2026 OPPS Addendum B, loaded under an accepted license, priced for every row the
/// OPPS pays on its own, one line at a time, at a made-up hospital whose wage index is 1, which met quality reporting
/// and is neither in addendum R nor rural. The CY 2026 final rule's steps (90 FR 53448, section II.H) then leave the
/// national unadjusted rate as it is, so each estimate must equal the rate Addendum B publishes: the testing strategy's
/// "published rates before wage adjustment". Comprehensive (J1) rows need addendum A and are left out; drugs (G and K),
/// whose rates have three decimals, are priced for a thousand units. Skipped where the
/// maintainer's copy is not in data/licensed/, as in CI; it writes nothing, and reports counts and row positions only,
/// never codes. Expected amounts: October-2026-OPPS-Addendum-B.zip, column Payment Rate, through the license page of
/// https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates,
/// retrieved 2026-12-12.
/// </summary>
public sealed class OppsLicensedTests
{
    private const string Addendum = "October-2026-OPPS-Addendum-B.zip";
    private const string CodeEditor = "i-oce-quarterly-data-files-v273-r0.zip";
    private const string Page = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates";
    private const string EditorPage = "https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files";
    private const string Terms = "Made-up terms.";
    private const string Hospital = "SYN001";

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    private static readonly DateOnly Day = new(2026, 10, 15);

    private static readonly DateOnly NewYear = new(2027, 1, 4);

    // Paid at a rate of their own when alone on a claim (addendum D1).
    private static readonly FrozenSet<string> Alone = FrozenSet.Create("G", "J2", "K", "O1", "Q1", "Q2", "Q3", "R", "S", "S1", "T", "U", "V");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Rule", "opps.rate")]
    [Trait("Rule", "opps.wage-index")]
    public async Task Every_row_paid_alone_prices_at_its_published_rate_where_the_wage_index_is_1()
    {
        LicensedFiles.Require(Path.Combine(Folder, Addendum));
        var data = await LoadAsync();
        var rows = data.Opps.Releases.Single().Data.Codes.Where(r => Alone.Contains(r.Value.Indicator) && r.Value.Rate is not null).ToList();
        var mismatched = Differing(AtMadeUpHospital(data), Day, rows, []);

        // Dental rows, under the ADA notice, priced like the others: the addendum publishes rates for some of them.
        var dental = rows.Count(r => CodeShape.IsDental(r.Key));
        TestContext.Current.SendDiagnosticMessage($"OPPS: {rows.Count} rows compared, {dental} of them dental, {mismatched.Count} differ");
        Assert.True(dental > 0, "No dental row was compared.");
        Assert.True(rows.Count > 2000, $"{rows.Count} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {rows.Count} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    /// <summary>
    /// The same for 2027, from the final rule's own addendum B, which prices January to March until CMS posts that
    /// quarter's (ADR 0053). Drug lines carry modifier ND: the drug was not acquired under the 340B program, so its rate
    /// is the published one. Expected amounts: 2027-fr-opps-addenda-updated-11-10-2026.zip, addendum B, column Payment
    /// Rate, through the license page of https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/cms-1850-fc,
    /// retrieved 2026-12-12.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Rule", "opps.rate")]
    [Trait("Rule", "opps.drug-340b")]
    public async Task Every_2027_row_paid_alone_prices_at_the_final_rules_rate_where_the_wage_index_is_1()
    {
        LicensedFiles.Require([.. Rules.Select(r => Path.Combine(Folder, r.File))]);
        var data = await LoadRulesAsync();
        var served = data.Opps.On(NewYear)!;
        Assert.Contains(served.Release, data.OppsFinalRule);
        var rows = served.Data.Codes.Where(r => Alone.Contains(r.Value.Indicator) && r.Value.Rate is not null).ToList();
        var mismatched = Differing(AtMadeUpHospital(data with { Opps = data.Opps with { Releases = [served] } }), NewYear, rows, ["ND"]);
        TestContext.Current.SendDiagnosticMessage($"OPPS 2027: {rows.Count} rows compared, {mismatched.Count} differ");
        Assert.True(rows.Count > 2000 && rows.Any(r => r.Value.Indicator == "O1"), $"{rows.Count} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {rows.Count} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    /// <summary>
    /// The drugs Medicare pays at hospitals' average cost from 2027, with modifier JG: each keeps its published rate (91 FR
    /// 70284, section V.C.5). Expected: the rows of the drug sheet of 2027-fr-opps-cost-statistics-files.zip, through the
    /// license page of the final rule's page above, retrieved 2027-01-02, whose mean unit cost is their own 2027 payment
    /// rate and which CMS's January 2027 payment limit file does not list; the cost file's own rates give 41, and addendum B has
    /// since changed one of them. No other drug without a limit has an estimate, and
    /// every drug with one is lowered or has none. It reports counts and row positions only.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Rule", "opps.drug-340b")]
    public async Task Every_2027_drug_paid_at_average_cost_keeps_its_rate_under_the_340b_program()
    {
        LicensedFiles.Require([.. Rules.Concat(DrugPrices).Select(r => Path.Combine(Folder, r.File))]);
        var data = await LoadRulesAsync(withDrugs: true);
        var served = data.Opps.On(NewYear)!;
        var made = AtMadeUpHospital(data with { Opps = data.Opps with { Releases = [served] } });
        made = made with { Codes = Sample.Codes(served.Data.Codes.Keys, ["JG"]) };
        var (kept, lowered, unknown) = (0, 0, 0);
        foreach (var (code, row) in served.Data.Codes.Where(r => r.Value is { Indicator: "K", Rate: not null }))
        {
            var estimate = Sample.Price(new LineRequest { Id = "1", Code = code, Modifiers = ["JG"], DateOfService = NewYear, Units = 1000, Setting = OppsSystem.Setting, Ccn = Hospital }, made);
            var fee = estimate.Amounts[AmountKind.FeeSchedule];
            var atCost = estimate.Facts.Labels.Any(l => l.Code == ReasonCodes.Drug340BPaidAtCost);
            var limited = data.Drugs.On(NewYear)!.Data.Limits.GetValueOrDefault(code)?.Limit is not null;
            Assert.True(!atCost || (!limited && fee.Value == row.Rate * 1000), $"row {row.Row.Number}: paid at cost, but limited or changed");
            Assert.True(limited || atCost || fee.Reason?.Code == ReasonCodes.Drug340BRateUnknown, $"row {row.Row.Number}: no limit, but priced");
            (kept, lowered, unknown) = (kept + (atCost ? 1 : 0), lowered + (fee.Value < row.Rate * 1000 ? 1 : 0), unknown + (fee.Value is null ? 1 : 0));
        }

        TestContext.Current.SendDiagnosticMessage($"OPPS 340B 2027: {kept} drugs paid at average cost, {lowered} lowered, {unknown} without an estimate");
        Assert.Equal(40, kept);
        Assert.True(lowered > 300, $"{lowered} drugs lowered");
    }

    private static List<string> Differing(Snapshot data, DateOnly day, IEnumerable<KeyValuePair<string, OppsRate>> rows, string[] drugModifiers)
    {
        var mismatched = new List<string>();
        foreach (var (code, row) in rows)
        {
            // A drug's rate has three decimals: a thousand units show them all, as for Part B drugs.
            var drug = row.Indicator is "G" or "K";
            var units = drug ? 1000 : 1;
            var line = new LineRequest { Id = "1", Code = code, Modifiers = drug ? drugModifiers : [], DateOfService = day, Units = units, Setting = OppsSystem.Setting, Ccn = Hospital };
            var estimate = Sample.Price(line, data);
            var fee = estimate.Amounts[AmountKind.FeeSchedule];
            if (estimate.System != "opps" || fee.Value != row.Rate * units)
            {
                // Reason codes and row positions only: a reason's text could quote a code.
                mismatched.Add($"row {row.Row.Number}: {fee.Reason?.Code ?? (estimate.System != "opps" ? estimate.System : "amount differs")}");
            }
        }

        return mismatched;
    }

    /// <summary>
    /// CMS's Integrated Outpatient Code Editor (IOCE) quarterly data files V273.R0, for October 2026, as
    /// https://www.cms.gov/files/zip/i-oce-quarterly-data-files-v273-r0.zip served them through the license page of
    /// https://www.cms.gov/medicare/coding-billing/outpatient-code-editor-oce/quarterly-release-files on 2026-12-17, loaded
    /// under an accepted license with Addendum B above, and the modifiers each role names read from the claims manual
    /// (chapters 4, 12 and 23, as PaymentModifierLicensedTests reads them). Every T, S and V row with a rate, Level I rows
    /// included, is priced at the made-up hospital as the code editor assigns the discount (open item 93; ADR 0049). The
    /// expected amount is the row's Addendum B Payment Rate times the share of the formula the IOCE specification v27.3
    /// assigns (the tables in 5.3.1 and 5.3.2), with the discount D and the terminated share T both 50 percent (chapter 4, 10.5
    /// and 20.6.4), rounded to the cent, for every code but those the editor
    /// denies alone: one line with the bilateral modifier, 1 + D for a T procedure on a conditional or
    /// independent bilateral code (formula 4) and 2 for an S or V service on one (formula 8), otherwise 1; discontinued
    /// before anesthesia or reduced, T (formula 3), a device-intensive procedure's rate less its device offset from the same
    /// files where discontinued before anesthesia; discontinued after anesthesia, 1 (chapter 4, 20.6.4); a T procedure twice on a date, 1 and D (formulas 2
    /// and 5), or 1 and 1 with a repeat procedure modifier on the second (5.3.1); an inherently bilateral code twice with
    /// no repeat procedure modifier, rejected (edit 17); and the bilateral and discontinued modifiers on a conditional or
    /// independent bilateral code, returned (edit 37). It reports counts and row positions only, never codes or modifiers.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-09")]
    [Trait("Rule", "opps.multiple-procedures")]
    public async Task Every_procedure_prices_by_the_code_editors_formula_for_its_modifiers()
    {
        var manuals = Path.Combine(Folder, "manuals");
        LicensedFiles.Require(Path.Combine(Folder, Addendum), Path.Combine(Folder, CodeEditor), Path.Combine(manuals, "clm104c04.pdf"), Path.Combine(manuals, "clm104c12.pdf"), Path.Combine(manuals, "clm104c23.pdf"));
        var editor = (await LoadCodeEditorAsync()).CodeEditor;
        var roles = new[] { ("claims-manual-04", "clm104c04.pdf"), ("claims-manual-12", "clm104c12.pdf"), ("claims-manual-23", "clm104c23.pdf") }
            .SelectMany(d => PaymentModifierReader.Read(d.Item1, Chunk.Split(DocumentText.Read(File.ReadAllBytes(Path.Combine(manuals, d.Item2)), d.Item2), true)))
            .Where(r => r.Modifiers.Count > 0)
            .ToDictionary(r => r.Role, r => (IReadOnlyList<string>)[.. r.Modifiers]);
        var data = AtMadeUpHospital(await LoadAsync()) with { CodeEditor = editor, PaymentModifiers = roles };
        var flags = editor.On(Day)!.Data;
        Assert.False(flags.Filtered);
        string Role(string role) => roles[role].Single();

        var rows = data.Opps.Releases.Single().Data.Codes.Where(r => r.Value.Indicator is "T" or "S" or "V" && r.Value.Rate is not null && !DeniedAlone(flags, r.Key)).ToList();
        var mismatched = new List<string>();
        var (compared, levelOne, bilateral, inherent, devices) = (0, 0, 0, 0, 0);
        foreach (var (code, row) in rows)
        {
            var rate = row.Rate!.Value;
            var kind = flags.Code(code, Day) is { } flagged ? flagged.Bilateral : BilateralKind.None;
            var device = flags.Code(code, Day)?.TerminatedDevice == true;
            var withheld = device ? Math.Min(rate, decimal.Round(flags.DeviceOffset(code, Day)!.Value, 2, MidpointRounding.AwayFromZero)) : 0;
            var both = kind is BilateralKind.Conditional or BilateralKind.Independent;
            (levelOne, bilateral, inherent, devices) = (levelOne + (CodeShape.IsLevelOne(code) ? 1 : 0), bilateral + (both ? 1 : 0), inherent + (kind == BilateralKind.Inherent ? 1 : 0), devices + (device ? 1 : 0));

            void Expect(string scenario, IReadOnlyList<object> expected, params LineRequest[] lines)
            {
                var estimates = PriceAll(data, lines);
                for (var i = 0; i < lines.Length; i++)
                {
                    compared++;
                    var allowed = estimates[i].Amounts[AmountKind.Allowed];
                    var ok = expected[i] is decimal share
                        ? allowed.Value == decimal.Round(decimal.Round(rate * share, 8), 2, MidpointRounding.AwayFromZero)
                        : allowed.Reason?.Code == (string)expected[i];
                    if (!ok)
                    {
                        // Reason codes and row positions only: a reason's text could quote a code.
                        mismatched.Add($"row {row.Row.Number}, {scenario}, line {i + 1}: {allowed.Reason?.Code ?? "amount differs"}");
                    }
                }
            }

            LineRequest Line(string id, params string[] modifiers) =>
                new() { Id = id, Code = code, DateOfService = Day, Units = 1, Setting = OppsSystem.Setting, Ccn = Hospital, Modifiers = modifiers };

            Expect("bilateral", [both ? (row.Indicator == "T" ? 1.5m : 2m) : 1m], Line("1", Role("bilateral")));
            Expect("discontinued before anesthesia", [0.5m * (rate - withheld) / rate], Line("1", Role("terminated-before-anesthesia")));
            Expect("reduced", [0.5m], Line("1", Role("reduced-services")));
            Expect("discontinued after anesthesia", [1m], Line("1", Role("terminated-after-anesthesia")));
            if (both)
            {
                Expect("bilateral and discontinued", [ReasonCodes.ModifiersConflict], Line("1", Role("bilateral"), Role("terminated-before-anesthesia")));
            }

            if (row.Indicator == "T")
            {
                Expect("twice", kind == BilateralKind.Inherent ? [ReasonCodes.LinesConflict, ReasonCodes.LinesConflict] : [1m, 0.5m], Line("1"), Line("2"));
                Expect("repeated by the same practitioner", [1m, 1m], Line("1"), Line("2", Role("repeat-by-same-practitioner")));
                Expect("repeated by another practitioner", [1m, 1m], Line("1"), Line("2", Role("repeat-by-other-practitioner")));
            }
        }

        TestContext.Current.SendDiagnosticMessage($"IOCE: {rows.Count} rows, {levelOne} of them Level I, {bilateral} conditionally or independently bilateral, {inherent} inherently bilateral, {devices} device-intensive; {compared} lines compared, {mismatched.Count} differ");
        Assert.True(levelOne > 1000 && bilateral > 100 && inherent > 10 && devices > 0, $"{levelOne} Level I, {bilateral} bilateral, {inherent} inherent, {devices} device-intensive rows");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {compared} differ, such as {string.Join("; ", mismatched.Take(20))}");
    }

    /// <summary>
    /// The same files, for the modifiers of off-campus departments and older imaging equipment (MOD-03): every row paid by
    /// APC on its own, Level I rows included, at the made-up hospital. The expected amount is the row's Addendum B Payment
    /// Rate times CMS's share, rounded to the cent. For PN, the share is 40 percent (chapter 4, 20.6.12), or the whole rate for
    /// a code the code editor pays in full; no estimate for radiation treatment paid through an APC no file names, or for an
    /// emergency visit or critical care, which edit 101 returns. With PO, 40 percent for the clinic visit and drug
    /// administration APCs, and the whole rate for the rest (20.6.11). With CT, FX and FY, 85, 80 and 90 percent for the codes
    /// the code editor lists, and the whole rate for the rest (20.6.13 to 20.6.15). The code editor's lists are read as
    /// Breaking B loads them, so this checks loading and the rules over every code, not CMS's own result. It reports counts
    /// and row positions only.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "MOD-03")]
    [Trait("Rule", "opps.off-campus")]
    [Trait("Rule", "opps.older-imaging")]
    public async Task Every_service_prices_at_the_share_its_off_campus_or_imaging_modifier_leaves()
    {
        LicensedFiles.Require(Path.Combine(Folder, Addendum), Path.Combine(Folder, CodeEditor));
        var data = AtMadeUpHospital(await LoadAsync()) with { CodeEditor = (await LoadCodeEditorAsync()).CodeEditor };
        string[] modifiers = ["CT", "FX", "FY", "PN", "PO"];
        var published = data.Opps.Releases.Single().Data.Codes;

        // Without addendum A, each APC takes the status indicator of a service paid under it, S where every one is conditional.
        var groups = published.Values.Where(r => r is { Apc: not null, Rate: not null }).GroupBy(r => r.Apc!).ToFrozenDictionary(
            g => g.Key,
            g => new OppsApc(g.Key, "Made-up title", g.Select(r => r.Indicator).FirstOrDefault(i => i is "S" or "T" or "V") ?? "S", g.First().Rate, null, null, null, Sample.MadeUpRow));
        data = data with { Codes = Sample.Codes(published.Keys, modifiers), OppsApc = Sample.MadeUp("opps-apc", groups) };
        var lists = data.CodeEditor.On(Day)!.Data;
        Assert.True(lists.ReadsModifierLists);

        // A direct referral for observation (G0379) is packaged without the observation it leads to.
        var rows = published.Where(r => r.Key != "G0379" && !DeniedAlone(lists, r.Key) && r.Value.Indicator is "J2" or "Q1" or "Q2" or "Q3" or "S" or "T" or "V" && r.Value.Rate is not null).ToList();
        var mismatched = new List<string>();
        var (ct, xray, inFull, administration, returned) = (0, 0, 0, 0, 0);
        foreach (var (code, row) in rows)
        {
            var listed = lists.Code(code, Day);
            var emergency = CodeShape.IsLevelOne(code) && row.Apc is "5021" or "5022" or "5023" or "5024" or "5025" or "5041";
            var unsettled = code is "G0175" or "G0380" or "G0381" or "G0382" or "G0383" or "G0384";
            var drugs = row.Apc is "5691" or "5692" or "5693" or "5694";
            (ct, xray, inFull) = (ct + (listed?.CtScan == true ? 1 : 0), xray + (listed?.XRay == true ? 1 : 0), inFull + (listed?.OffCampusInFull == true ? 1 : 0));
            (administration, returned) = (administration + (drugs ? 1 : 0), returned + (emergency ? 1 : 0));
            foreach (var modifier in modifiers)
            {
                object expected = modifier switch
                {
                    "CT" => listed?.CtScan == true ? 0.85m : 1m,
                    "FX" => listed?.XRay == true ? 0.8m : 1m,
                    "FY" => listed?.XRay == true ? 0.9m : 1m,
                    "PO" => code == "G0463" || drugs ? 0.4m : 1m,
                    _ => emergency ? ReasonCodes.InputInvalid : unsettled || listed?.OtherOffCampusApc == true ? ReasonCodes.NotImplementedInRelease : listed?.OffCampusInFull == true ? 1m : 0.4m,
                };
                var line = new LineRequest { Id = "1", Code = code, Modifiers = [modifier], DateOfService = Day, Units = 1, Setting = OppsSystem.Setting, Ccn = Hospital };
                var allowed = PriceAll(data, line)[0].Amounts[AmountKind.Allowed];
                if (expected is decimal share ? allowed.Value != decimal.Round(row.Rate!.Value * share, 2, MidpointRounding.AwayFromZero) : allowed.Reason?.Code != (string)expected)
                {
                    mismatched.Add($"row {row.Row.Number}, {modifier}: {allowed.Reason?.Code ?? "amount differs"}");
                }
            }
        }

        TestContext.Current.SendDiagnosticMessage($"OPPS modifiers: {rows.Count} rows, {ct} CT scans, {xray} X-rays, {inFull} paid in full off campus, {administration} drug administration, {returned} emergency; {mismatched.Count} differ");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {rows.Count * modifiers.Length} differ, such as {string.Join("; ", mismatched.Take(20))}");
        Assert.True(ct > 30 && xray > 300 && inFull > 0 && administration > 10 && returned > 5, $"{ct} CT scans, {xray} X-rays, {inFull} paid in full, {administration} drug administration, {returned} emergency");
    }

    // A made-up hospital whose wage index is 1, which met quality reporting and is neither in addendum R nor rural, and
    // a claim no comprehensive, composite or complexity rule packages.
    private static Snapshot AtMadeUpHospital(Snapshot data) => data with
    {
        Codes = Sample.Codes(data.Opps.Releases.Single().Data.Codes.Keys, ["ND"]),
        OppsHospitals = Sample.MadeUp("opps-hospitals", new Dictionary<string, OppsHospital> { [Hospital] = new(Hospital, "Made-up hospital", "99", false, 1, false, Sample.MadeUpRow) }.ToFrozenDictionary()),
        OppsProviders = Sample.MadeUp("opsf", new Dictionary<string, OppsProvider> { [Hospital] = new(Hospital, null, new DateOnly(2020, 1, 1), null, "00", "1", Sample.MadeUpRow) }.ToFrozenDictionary()),
        OppsRule = Sample.MadeUp("opps-rule", new OppsRule(
            FrozenDictionary<string, OppsRank>.Empty,
            FrozenDictionary<(string, string), OppsComplexity>.Empty,
            FrozenDictionary<string, OppsComposite>.Empty,
            FrozenDictionary<string, FileRow>.Empty)),
    };

    private static LineEstimate[] PriceAll(Snapshot data, params LineRequest[] lines)
    {
        var request = new PricingRequest { Lines = lines, Deductibles = new Dictionary<int, Deductible> { [Day.Year] = new(DeductibleStatus.Met) } };
        var result = PricingEngine.Standard.Price(request, data);
        Assert.Empty(result.Problems);
        return [.. result.Requested!.Lines.Select(l => Assert.Single(l.Estimates))];
    }

    // The code editor's release, behind the license CMS shows for it, accepted as an Admin accepts it (ADR 0049).
    private static async Task<Snapshot> LoadCodeEditorAsync()
    {
        await using var bench = await Bench.CreateAsync("ioce");
        const string path = "/files/zip/" + CodeEditor;
        bench.Cms.Page(EditorPage, $"<h2>October 2026</h2><ul><li><a href=\"/apps/aha/license.asp?file={path}\">I/OCE Quarterly Data Files V273.R0</a></li></ul>");
        bench.Cms.Page("https://www.cms.gov/apps/aha/license.asp?file=" + path, $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
        bench.Cms.File(path, await File.ReadAllBytesAsync(Path.Combine(Folder, CodeEditor), Cancel));
        await bench.CheckAsync();
        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ioce', 'use', @sha, 'x', 'admin');
            -- Level I rows are kept only with CPT content set to download, which takes the AMA license (CPT-02).
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@ama, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256(Terms), ama = PageText.Sha256("The AMA's made-up terms.") });
        await bench.CheckAsync();
        var held = await bench.ListAsync<string>("SELECT concat_ws(': ', name, status, held_detail) FROM release.release WHERE status <> 'published' UNION ALL SELECT concat_ws(' ', license, source_url, sha256 = '" + PageText.Sha256(Terms) + "') FROM release.license_text");
        Assert.True(await bench.StatusAsync("I/OCE Quarterly Data Files V273.R0") == "published", string.Join("; ", held));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }

    private static readonly (string Page, string Link, string File)[] Rules =
    [
        ("cms-1834-fc", "2026 NFRM OPPS Addenda", "2026-nfrm-opps-addenda.zip"),
        ("cms-1850-fc", "2027 FR OPPS Addenda - Updated 11/10/2026", "2027-fr-opps-addenda-updated-11-10-2026.zip"),
    ];

    private static readonly (string Page, string Link, string File)[] DrugPrices =
    [
        ("hospital-outpatient/regulations-notices/cms-1850-fc", "2027 FR OPPS Cost Statistics Files", "2027-fr-opps-cost-statistics-files.zip"),
        ("asp", "January 2027 Medicare Part B Payment Limit Files", "january-2027-medicare-part-b-payment-limit-files-12-22-2026-final-file.zip"),
    ];

    // Both final rules' addenda. A year's changes pass the usual limits, so they are widened here as an Admin would
    // approve the release.
    // Trauma activation and the software add-on codes, which the code editor denies without the service they go with (edits 76
    // and 106).
    private static bool DeniedAlone(CodeEditorData editor, string code) => code == "G0390" || editor.Code(code, Day)?.SoftwareAddOn == true;

    private static async Task<Snapshot> LoadRulesAsync(bool withDrugs = false)
    {
        await using var bench = withDrugs ? await Bench.CreateAsync("opps-rule", "opps-drug-costs", "part-b-drugs") : await Bench.CreateAsync("opps-rule");
        await bench.SetAsync(new() { Bounds = new() { ExtremeShare = 100, LargeChangeShare = 100, RowChangePercent = 100 } });
        foreach (var (page, link, name) in Rules)
        {
            var file = "/files/zip/" + name;
            bench.Cms.Links($"https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices/{page}", [(link, "/license/ama?file=" + file), .. withDrugs && page == "cms-1850-fc" ? [(DrugPrices[0].Link, "/license/ama?file=/files/zip/" + DrugPrices[0].File)] : Array.Empty<(string, string)>()]);
            await ServeAsync(name);
        }

        if (withDrugs)
        {
            bench.Cms.Links("https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files", (DrugPrices[1].Link, "/files/zip/" + DrugPrices[1].File));
            await ServeAsync(DrugPrices[0].File);
            await ServeAsync(DrugPrices[1].File);
        }

        async Task ServeAsync(string name)
        {
            var file = "/files/zip/" + name;
            bench.Cms.Page("https://www.cms.gov/license/ama?file=" + file, $"<h1>{Terms}</h1>");
            bench.Cms.File(file, await File.ReadAllBytesAsync(Path.Combine(Folder, name), Cancel));
        }

        await AcceptAsync(bench);
        await bench.CheckAsync();
        var held = await bench.ListAsync<string>("SELECT concat_ws(': ', name, status, held_detail) FROM release.release WHERE status <> 'published'");
        Assert.True(await bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'") == (withDrugs ? 4 : 2), string.Join("; ", held));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }

    private static Task AcceptAsync(Bench bench) =>
        bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            -- The ADA notice confirmed, so the dental rows load and are compared too (CPT-11).
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @ada, 'x', 'admin');
            """,
            new { sha = PageText.Sha256(Terms), ada = BreakingB.Admin.DentalNotice.Sha256 });

    private static async Task<Snapshot> LoadAsync()
    {
        await using var bench = await Bench.CreateAsync("opps");
        var file = "/files/zip/" + Addendum;
        bench.Cms.Page(Page, "<p><a href=\"/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates/october-2026-addendum-b\">October 2026 - Updated 10/15/2026</a></p>");
        bench.Cms.Page(Page + "/october-2026-addendum-b", $"<p><a href=\"/license/ama?file={file}\">Addendum B - Updated 10/15/2026</a></p>");
        bench.Cms.Page("https://www.cms.gov/license/ama?file=" + file, $"<h1>{Terms}</h1><form action=\"{file}\"><button>Accept</button></form>");
        bench.Cms.File(file, await File.ReadAllBytesAsync(Path.Combine(Folder, Addendum), Cancel));
        await AcceptAsync(bench);
        await bench.CheckAsync();
        var held = await bench.ListAsync<string>("SELECT concat_ws(': ', dataset_id, name, status, held_detail) FROM release.release WHERE status <> 'published' UNION ALL SELECT n::text FROM release.notice n");
        Assert.True(await bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'") == 1, string.Join("; ", held));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }
}
