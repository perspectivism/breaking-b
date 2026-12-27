using System.Globalization;
using System.IO.Compression;
using System.Text;
using BreakingB.Engine;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Licensed tier (TST-04): CMS's January 2027 NCCI tables, loaded under an accepted license, priced against the same
/// files read here on their own: every MUE, every add-on code edit in effect, and PTP edits in effect (every pair of two
/// HCPCS Level II codes, and one row in 97 of the rest). This checks reading and the effects ENG-10 applies, not an
/// independent calculation. Skipped where the licensed copies are not in data/licensed/, as in CI; it
/// writes nothing, and reports counts and row positions only, never codes. Expected values: the tables at
/// https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits, retrieved 2026-12-12; the
/// effects: Medicare NCCI Policy Manual, 2027, chapter I, sections E, V and W.
/// </summary>
public sealed class CodingEditLicensedTests
{
    private const string Base = "https://www.cms.gov/medicare/coding-billing/national-correct-coding-initiative-ncci-edits/";
    private const string Terms = "Made-up terms.";
    private const string VisitComplexity = "G2211";

    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    private static readonly DateOnly Day = new(2027, 1, 15);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.mue")]
    [InlineData("practitioner", "ncci-mue-practitioner", "Practitioner Services MUE Table (ZIP)")]
    [InlineData("dme-supplier", "ncci-mue-dme-supplier", "DME Supplier Services MUE Table (ZIP)")]
    [InlineData("facility-outpatient-hospital", "ncci-mue-outpatient-hospital", "Facility Outpatient Hospital Services MUE Table (ZIP)")]
    public async Task Every_mue_denies_units_above_it_as_its_indicator_says(string setting, string dataset, string text)
    {
        var file = $"medicare-ncci-q1-2027-{setting}-services-mue-table.zip";
        var path = Path.Combine(Folder, file);
        LicensedFiles.Require(path);
        await using var bench = await Bench.CreateAsync(dataset);
        bench.Cms.Page(Base + "medicare-ncci-medically-unlikely-edits-mues", $"<ul><li><a href=\"/files/zip/{file}\">{text}</a> - Effective January 1, 2027; Posted December 5, 2026</li></ul>");
        bench.Cms.Page(Base + "medicare-ncci-medically-unlikely-edit-mue-archive", $"<p><a href=\"/files/zip/medicare-ncci-2026-q4-{setting}-services-mue-table.zip\">Effective Oct. 1, 2026 (ZIP)</a></p>");
        Serve(bench, file, await File.ReadAllBytesAsync(path, Cancel));
        var rows = MueRows(path).ToList();
        var data = await LoadAsync(bench, rows.Select(r => r.Code));
        var system = new EveryCode(setting switch { "dme-supplier" => EditSetting.Supplier, "practitioner" => EditSetting.Practitioner, _ => EditSetting.OutpatientHospital });

        var mismatched = new List<string>();
        foreach (var row in rows)
        {
            // At the limit nothing is denied; one unit above, every unit is.
            var at = row.Units > 0 ? Allowed(system, data, "1", Line("1", row.Code, row.Units)) : (0m, ReasonCodes.NoEditMatched);
            var above = Allowed(system, data, "1", Line("1", row.Code, row.Units + 1));
            var denied = row.Indicator == 1 ? ReasonCodes.MueLineDenied : ReasonCodes.MueDayDenied;
            if (setting == "dme-supplier" && row.Units > 0 && Spans(row.Code))
            {
                // Billed for a range of dates, so nothing is denied until the line says how many days it covers.
                if (above != (10 * (row.Units + 1), ReasonCodes.MueDaysNeeded))
                {
                    mismatched.Add($"row {row.Position} without days: {above.Finding}");
                }

                above = Allowed(system, data, "1", Line("1", row.Code, row.Units + 1) with { Days = 1 });
                denied = ReasonCodes.MueDaysDenied;
            }

            if (at.Allowed != 10 * row.Units || above.Allowed != 0 || above.Finding != denied)
            {
                mismatched.Add($"row {row.Position}: {at.Finding}, {above.Finding}");
            }
        }

        Assert.True(rows.Count > 3000, $"{rows.Count} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {rows.Count} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.add-on-edits")]
    public async Task Every_add_on_code_edit_in_effect_finds_its_primary_codes()
    {
        const string file = "medicare-ncci-q1-add-code-edits-120126.zip";
        var path = Path.Combine(Folder, file);
        LicensedFiles.Require(path);
        await using var bench = await Bench.CreateAsync("ncci-add-on");
        bench.Cms.Links(Base + "medicare-ncci-add-code-edits", ("Add-On Code Edits for Medicare effective 01012027 (ZIP)", "/files/zip/" + file));
        Serve(bench, file, await File.ReadAllBytesAsync(path, Cancel));
        var rows = AddOnRows(path).Where(r => r.Effective <= Day && Day < r.Until).ToList();
        var data = await LoadAsync(bench, rows.SelectMany(r => r.Primary is { } p ? new[] { r.AddOn, p } : [r.AddOn]));
        var system = new EveryCode(EditSetting.Practitioner);

        var mismatched = new List<string>();
        // CMS stopped paying the visit complexity code when 2027 began (91 FR 71098), though the table still lists it, so no line has it.
        foreach (var edits in rows.Where(r => r.AddOn != VisitComplexity).GroupBy(r => r.AddOn))
        {
            var alone = Allowed(system, data, "1", Line("1", edits.Key, 1));
            var expected = edits.All(e => e.Type == 1) ? ReasonCodes.AddOnWithoutPrimary : ReasonCodes.AddOnContractorPrimary;
            var paired = edits.FirstOrDefault(e => e.Primary is not null) is { } first
                ? Allowed(system, data, "1", Line("1", edits.Key, 1), Line("2", first.Primary!, 1)).Finding
                : ReasonCodes.AddOnWithPrimary;
            if (alone.Finding != expected || alone.Allowed != 10 || paired != ReasonCodes.AddOnWithPrimary)
            {
                mismatched.Add($"row {edits.First().Position}");
            }
        }

        Assert.True(rows.Count > 5000, $"{rows.Count} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} add-on codes differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    [Theory]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData(EditSetting.Practitioner, "ncci-ptp-practitioner", "practitioner-ptp-edits-ccipra", "Practitioner PTP Edits")]
    [InlineData(EditSetting.OutpatientHospital, "ncci-ptp-outpatient-hospital", "hospital-ptp-edits-ccioph", "Hospital PTP Edits")]
    public async Task Ptp_edits_in_effect_deny_the_column_two_code_unless_a_modifier_bypasses_them(EditSetting setting, string dataset, string name, string text)
    {
        var files = Enumerable.Range(1, 4).Select(p => $"medicare-ncci-q1-2027-{name}-v330r0-f{p}.zip").ToList();
        LicensedFiles.Require(files.Select(f => Path.Combine(Folder, f)));
        await using var bench = await Bench.CreateAsync(dataset);
        var links = new StringBuilder();
        foreach (var (file, part) in files.Select((f, i) => (f, i + 1)))
        {
            links.Append(CultureInfo.InvariantCulture, $"<p><a href=\"/license/ama?file=/files/zip/{file}\">{text} v330r0 (1 Records) A/B -- C/D</a> - Effective January 1, 2027; Posted December 1, 2026</p>");
            Serve(bench, file, await File.ReadAllBytesAsync(Path.Combine(Folder, file), Cancel));
        }

        bench.Cms.Page(Base + "medicare-ncci-procedure-procedure-ptp-edits", links.ToString());
        var rows = files.SelectMany(f => PtpRows(Path.Combine(Folder, f))).Where(r => r.Effective <= Day && (r.Deletion is not { } end || Day < end)).ToList();
        var data = await LoadAsync(bench, rows.SelectMany(r => new[] { r.One, r.Two }));
        var system = new EveryCode(setting);

        // A pair listed twice in effect could have two indicators; those are left out.
        var once = rows.GroupBy(r => (r.One, r.Two)).Where(g => g.Count() == 1).Select(g => g.Single()).ToList();
        var compared = once.Where((r, i) => (CodeShape.IsLevelTwo(r.One) && CodeShape.IsLevelTwo(r.Two)) || i % 97 == 0).ToList();
        var mismatched = new List<string>();
        foreach (var row in compared)
        {
            var plain = Allowed(system, data, "2", Line("1", row.One, 1), Line("2", row.Two, 1));
            var modified = Allowed(system, data, "2", Line("1", row.One, 1), Line("2", row.Two, 1) with { Modifiers = ["XU"] });
            var expected = row.Modifier switch
            {
                '0' => (ReasonCodes.PtpDenied, 0m, ReasonCodes.PtpDenied, 0m),
                '1' => (ReasonCodes.PtpDeniedWithoutModifier, 0m, ReasonCodes.PtpBypassed, 10m),
                _ => (ReasonCodes.NoEditMatched, 10m, ReasonCodes.NoEditMatched, 10m),
            };
            if ((plain.Finding, plain.Allowed, modified.Finding, modified.Allowed) != expected)
            {
                mismatched.Add($"row {row.Position} of part {row.Part}");
            }
        }

        TestContext.Current.SendDiagnosticMessage($"PTP {setting}: {rows.Count} edits in effect, {compared.Count} compared, {mismatched.Count} differ");
        Assert.True(compared.Count > 10000, $"{compared.Count} rows compared");
        Assert.True(mismatched.Count == 0, $"{mismatched.Count} of {compared.Count} differ, such as {string.Join(", ", mismatched.Take(20))}");
    }

    // In a hospital outpatient department, where only the hospital tables look.
    // What DME contractors take only with a first and last date: test strips, lancets, and nutrition but its pumps
    // (Noridian, Date Span Requirements on Claims, S13 in docs/payment-systems/coding-edits.md).
    private static bool Spans(string code) => code is "A4253" or "A4259" || (code[0] == 'B' && code is not ("B9002" or "B9004" or "B9006"));

    private static LineRequest Line(string id, string code, decimal units) => new() { Id = id, Code = code, DateOfService = Day, Units = units, Setting = OppsSystem.Setting };

    // The target line's allowed amount, and what its edit checks found besides "no match".
    private static (decimal? Allowed, string Finding) Allowed(EveryCode system, Snapshot data, string target, params LineRequest[] lines)
    {
        var result = new PricingEngine([system]).Price(new PricingRequest { Lines = lines }, data);
        if (result.Requested is null)
        {
            // Not the problem's text: it could quote a code.
            return (null, "request refused");
        }

        var estimate = Assert.Single(Assert.Single(result.Requested!.Lines, l => l.Line.Id == target).Estimates);
        var finding = estimate.Checks.SelectMany(c => c.Findings).Select(f => f.Reason.Code).FirstOrDefault(c => c != ReasonCodes.NoEditMatched) ?? ReasonCodes.NoEditMatched;
        return (estimate.Amounts[AmountKind.Allowed].Value, finding);
    }

    private static void Serve(Bench bench, string file, byte[] content)
    {
        var path = "/files/zip/" + file;
        bench.Cms.Page("https://www.cms.gov/license/ama?file=" + path, $"<h1>{Terms}</h1><form action=\"{path}\"><button>Accept</button></form>");
        bench.Cms.File(path, content);
    }

    // Under the AMA license and the ADA confirmation (CPT-11), so the dental rows CMS's tables hold are compared too.
    private static async Task<Snapshot> LoadAsync(Bench bench, IEnumerable<string> codes)
    {
        await bench.ExecuteAsync(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by) VALUES (@sha, 'x', 'admin');
            INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @ada, 'x', 'admin');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { sha = PageText.Sha256(Terms), ada = BreakingB.Admin.DentalNotice.Sha256 });
        await bench.CheckAsync();
        var published = await bench.QueryAsync<long>("SELECT count(*) FROM release.release WHERE status = 'published'");
        var held = await bench.ListAsync<string>("SELECT concat_ws(': ', name, held_detail) FROM release.release WHERE status <> 'published'");
        Assert.True(published > 0, string.Join("; ", held));
        await using var connection = await bench.Database.Source.OpenConnectionAsync(Cancel);
        var data = await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
        return data with { Codes = Sample.Codes(codes.Append("G0471").Distinct(), ["XU"]) };
    }

    // The comma-separated table: a quoted notice, a header whose first name spans two lines, then code, units, indicator
    // and rationale.
    private static IEnumerable<MueRow> MueRows(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.Entries.Single(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(entry.Open(), Encoding.Latin1);
        var position = 0;
        foreach (var fields in Csv(reader.ReadToEnd()))
        {
            position++;
            if (fields is [var code, var units, var indicator, _] && code.Length == 5 && units.Length > 0 && units.All(char.IsAsciiDigit) && indicator.Length > 0 && indicator[0] is '1' or '2' or '3')
            {
                yield return new MueRow(position, code, decimal.Parse(units, CultureInfo.InvariantCulture), indicator[0] - '0');
            }
        }
    }

    private static IEnumerable<string[]> Csv(string text)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                fields.Add(field.ToString().Trim());
                field.Clear();
            }
            else if (c == '\n')
            {
                fields.Add(field.ToString().Trim());
                field.Clear();
                yield return [.. fields];
                fields.Clear();
            }
            else if (c != '\r')
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString().Trim());
            yield return [.. fields];
        }
    }

    // Fixed width, per CMS's layout: type, add-on code, its deletion, primary code, its deletion, the edit's effective and
    // deletion dates, all as year and day of the year.
    private static IEnumerable<AddOnRow> AddOnRows(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.Entries.Single(e => e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(entry.Open(), Encoding.Latin1);
        var position = 0;
        while (reader.ReadLine() is { } text)
        {
            position++;
            if (text.Length >= 39 && text[0] is '1' or '2' or '3')
            {
                var primary = text[13..18].Trim();
                DateOnly?[] ends = [Julian(text[6..13]), Julian(text[18..25]), Julian(text[32..39])];
                yield return new AddOnRow(position, text[0] - '0', text[1..6].Trim(), primary is "" or "CCCCC" ? null : primary, Julian(text[25..32])!.Value, ends.OfType<DateOnly>().DefaultIfEmpty(DateOnly.MaxValue).Min());
            }
        }

        static DateOnly? Julian(string value) =>
            value.Trim() is { Length: 7 } day && day.All(char.IsAsciiDigit)
                ? new DateOnly(int.Parse(day[..4], CultureInfo.InvariantCulture), 1, 1).AddDays(int.Parse(day[4..], CultureInfo.InvariantCulture) - 1)
                : null;
    }

    // Tab separated, after title lines: column one, column two, the 1996 marker, effective, deletion ("*": none),
    // modifier indicator and rationale.
    private static IEnumerable<PtpRow> PtpRows(string path)
    {
        var part = path[^5] - '0';
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.Entries.Single(e => e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(entry.Open(), Encoding.Latin1);
        var position = 0;
        while (reader.ReadLine() is { } text)
        {
            position++;
            if (text.Split('\t') is [var one, var two, _, var effective, var deletion, var modifier, _] && effective.Trim().Length == 8 && effective.Trim().All(char.IsAsciiDigit))
            {
                yield return new PtpRow(
                    part,
                    position,
                    one.Trim(),
                    two.Trim(),
                    Date(effective)!.Value,
                    Date(deletion),
                    modifier.Trim()[0]);
            }
        }

        static DateOnly? Date(string value) =>
            value.Trim() is { Length: 8 } day && day.All(char.IsAsciiDigit) ? DateOnly.ParseExact(day, "yyyyMMdd", CultureInfo.InvariantCulture) : null;
    }

    private sealed record MueRow(int Position, string Code, decimal Units, int Indicator);

    private sealed record AddOnRow(int Position, int Type, string AddOn, string? Primary, DateOnly Effective, DateOnly Until);

    private sealed record PtpRow(int Part, int Position, string One, string Two, DateOnly Effective, DateOnly? Deletion, char Modifier);

    /// <summary>Every code at a made-up $10, so what an edit does shows alone.</summary>
    private sealed class EveryCode(EditSetting setting) : PaymentSystem
    {
        public override string Id => "every-code";

        public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs"];

        public override EditSetting? EditSetting => setting;

        public override bool ReadsLevelOneModifiers => true;

        public override bool Applies(LineContext line) => true;

        public override TraceValue? FindRate(LineContext line, Draft draft) =>
            draft.Trace.Add("common.supplied-rate", "Rate", Operation.Take, [new TraceValue("Made-up rate", 10, new StatedByRule("common.supplied-rate"))]);

        public override void Calculate(LineContext line, Draft draft, TraceValue rate) =>
            draft.Found(draft.Trace.Add("common.supplied-rate", "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue]));
    }
}
