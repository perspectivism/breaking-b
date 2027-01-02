using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// The licensed tier (TST-04): the source definitions read the licensed files the maintainer downloaded into
/// <c>data/licensed/</c>, where they are present; skipped elsewhere, as in public CI. Output holds only counts, never
/// codes or descriptions, because test output reaches coding agents.
/// </summary>
public sealed class LicensedSourceTests
{
    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed");

    public static TheoryData<string, string, int> Files => new()
    {
        // File, table, smallest plausible number of rows with an accepted license.
        // RVU26A lists the 2026 work GPCI without and with the 1.0 floor.
        { "rvu26a.zip", "rate_pfs", 15000 },
        { "rvu26a.zip", "rate_pfs_qp", 10000 },
        { "rvu26a.zip", "pfs_gpci", 100 },
        { "rvu26a.zip", "level_one_description", 11000 },
        { "rvu26d-updated-08-26-2026.zip", "rate_pfs", 15000 },
        { "rvu26d-updated-08-26-2026.zip", "rate_pfs_qp", 10000 },
        { "rvu26d-updated-08-26-2026.zip", "pfs_gpci", 100 },
        { "rvu26d-updated-08-26-2026.zip", "level_one_description", 11000 },
        { "rvu27a-updated-12-17-2026.zip", "rate_pfs", 15000 },
        { "rvu27a-updated-12-17-2026.zip", "rate_pfs_qp", 15000 },
        { "rvu27a-updated-12-17-2026.zip", "pfs_gpci", 100 },
        { "rvu27a-updated-12-17-2026.zip", "level_one_description", 11000 },
        // Earlier years under other names; 2013's codes lost their leading zeros.
        { "2010anesbase.zip", "anesthesia_base_units", 200 },
        { "2011anesbasefin.zip", "anesthesia_base_units", 200 },
        { "2012anesbasefin.zip", "anesthesia_base_units", 200 },
        { "2013-anesthesia-baseunits-cpt.zip", "anesthesia_base_units", 200 },
        { "2014-anesthesia-baseunits-cpt.zip", "anesthesia_base_units", 200 },
        { "2018-anesthesia-baseunits-cpt.zip", "anesthesia_base_units", 200 },
        { "2022-anesthesia-base-units-cpt-code.zip", "anesthesia_base_units", 200 },
        { "2026-2027-seasonal-vaccine-price-file.zip", "rate_drug|seasonal-vaccines", 15 },
        // 109 localities, one Level I code; the home payment is in the other file.
        { "2026-covid-vaccine-administration.zip", "rate_vaccine_administration|covid-vaccine-administration", 109 },
        { "2027-covid-vaccine-administration.zip", "rate_vaccine_administration|covid-vaccine-administration", 109 },
        // Public, kept with the licensed ones so their layouts are checked whole too: four codes.
        { "2026-vaccine-administration.zip", "rate_vaccine_administration|vaccine-administration", 436 },
        { "2027-vaccine-administration.zip", "rate_vaccine_administration|vaccine-administration", 436 },
        { "26clabq1.zip", "rate_clfs", 2000 },
        // Until October 2026 the addenda were named like "January 2026 ASC Addenda - Addendum AA.02.05.2026.csv".
        { "january-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_surgical|asc", 4500 },
        { "january-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_ancillary|asc", 2500 },
        { "january-2026-asc-approved-hcpcs-code-payment-rates.zip", "asc_device|asc", 4800 },
        { "april-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_surgical|asc", 4500 },
        { "april-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_ancillary|asc", 2500 },
        { "april-2026-asc-approved-hcpcs-code-payment-rates.zip", "asc_device|asc", 4800 },
        { "july-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_surgical|asc", 4500 },
        { "july-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_ancillary|asc", 2500 },
        { "july-2026-asc-approved-hcpcs-code-payment-rates.zip", "asc_device|asc", 4800 },
        { "october-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_surgical|asc", 4500 },
        { "october-2026-asc-approved-hcpcs-code-payment-rates.zip", "rate_asc_ancillary|asc", 2500 },
        { "october-2026-asc-approved-hcpcs-code-payment-rates.zip", "asc_device|asc", 4800 },
        { "2027-fr-addendum-aa-bb-dd1-dd2-ee-ff-updated-11-10-2026.zip", "rate_asc_surgical|asc-rule", 4500 },
        { "2027-fr-addendum-aa-bb-dd1-dd2-ee-ff-updated-11-10-2026.zip", "rate_asc_ancillary|asc-rule", 2500 },
        { "2027-fr-addendum-aa-bb-dd1-dd2-ee-ff-updated-11-10-2026.zip", "asc_device|asc-rule", 4800 },
        // CMS posted it again under other names inside, with fewer rows in addendum BB.
        { "2027-fr-addendum-aa-bb-dd1-dd2-ee-ff-updated-12-22-2026.zip", "rate_asc_surgical|asc-rule", 4500 },
        { "2027-fr-addendum-aa-bb-dd1-dd2-ee-ff-updated-12-22-2026.zip", "rate_asc_ancillary|asc-rule", 2500 },
        { "2027-fr-addendum-aa-bb-dd1-dd2-ee-ff-updated-12-22-2026.zip", "asc_device|asc-rule", 4800 },
        // January's file has the year's pairs; the later ones only those they add, and October 2026 has none.
        { "january-2026-asc-code-pairs.zip", "asc_code_pair|asc-code-pairs", 126 },
        { "april-2026-asc-code-pairs.zip", "asc_code_pair|asc-code-pairs", 6 },
        { "july-2026-asc-code-pairs.zip", "asc_code_pair|asc-code-pairs", 1 },
        { "mpfsdb-fl03-c-2026.zip", "rate_contractor", 700 },
        { "january-2026-opps-addendum-b.zip", "rate_opps|opps", 18000 },
        { "cy-2026-april-opps-addendum-b.zip", "rate_opps|opps", 18000 },
        { "july-2026-opps-addendum-b.zip", "rate_opps|opps", 18000 },
        { "October-2026-OPPS-Addendum-B.zip", "rate_opps|opps", 18000 },
        { "january-2026-opps-addendum.zip", "opps_apc|opps-apc", 1000 },
        { "cy-2026-april-opps-addendum.zip", "opps_apc|opps-apc", 1000 },
        { "july-2026-opps-addendum.zip", "opps_apc|opps-apc", 1000 },
        { "October-2026-OPPS-Addendum.zip", "opps_apc|opps-apc", 1000 },
        { "2026-nfrm-opps-addenda.zip", "opps_rank|opps-rule", 3000 },
        { "2026-nfrm-opps-addenda.zip", "opps_complexity|opps-rule", 400 },
        { "2026-nfrm-opps-addenda.zip", "opps_composite|opps-rule", 150 },
        { "2026-nfrm-opps-addenda.zip", "opps_remedy_offset|opps-rule", 3800 },
        { "i-oce-quarterly-data-files-v273-r0.zip", "ioce_version|ioce", 25 },
        { "i-oce-quarterly-data-files-v273-r0.zip", "ioce_code|ioce", 30000 },
        { "i-oce-quarterly-data-files-v273-r0.zip", "ioce_modifier|ioce", 400 },
        { "i-oce-quarterly-data-files-v273-r0.zip", "ioce_addon_software|ioce", 50 },
        { "i-oce-quarterly-data-files-v273-r0.zip", "ioce_comprehensive|ioce", 2500 },
        { "i-oce-quarterly-data-files-v273-r0.zip", "ioce_device_offset|ioce", 200 },
        { "2027-fr-opps-addenda-updated-11-10-2026.zip", "opps_rank|opps-rule", 3000 },
        { "2027-fr-opps-addenda-updated-11-10-2026.zip", "opps_complexity|opps-rule", 400 },
        { "2027-fr-opps-addenda-updated-11-10-2026.zip", "opps_composite|opps-rule", 150 },
        { "2027-fr-opps-addenda-updated-11-10-2026.zip", "opps_remedy_offset|opps-rule", 3000 },
        { "2027-fr-opps-cost-statistics-files.zip", "opps_drug_cost|opps-drug-costs", 1290 },
        { "2026-nfrm-opps-addenda.zip", "rate_opps|opps-rule", 17000 },
        { "2026-nfrm-opps-addenda.zip", "opps_apc|opps-rule", 900 },
        { "2027-fr-opps-addenda-updated-11-10-2026.zip", "rate_opps|opps-rule", 17000 },
        { "2027-fr-opps-addenda-updated-11-10-2026.zip", "opps_apc|opps-rule", 900 },

        // Public files in the same layouts, kept with the licensed ones so their layouts are checked whole too.
        { "2026-nfrm-opps-facility-specific-impacts.zip", "opps_hospital|opps-hospitals", 3000 },
        { "2027-fr-opps-facility-specific-impacts.zip", "opps_hospital|opps-hospitals", 3000 },
        { "2026-fr-opps-supplemental-wage-index-transitional-wage-index-file.zip", "opps_prior_wage_index|opps-wage-index", 4100 },
        { "2026-fr-opps-supplemental-wage-index-transitional-wage-index-file.zip", "opps_special_wage_index|opps-wage-index", 65 },
        { "2027-fr-opps-supplemental-wage-index-transitional-wage-index-file.zip", "opps_prior_wage_index|opps-wage-index", 4200 },
        { "2027-fr-opps-supplemental-wage-index-transitional-wage-index-file.zip", "opps_special_wage_index|opps-wage-index", 55 },
        { "january-2027-medicare-part-b-payment-limit-files-12-22-2026-final-file.zip", "rate_drug|part-b-drugs", 800 },
        { "psf-parquet-july-2026.zip", "opps_provider|opsf", 60000 },
        { "mpfsdb-fl04-c-2026.zip", "rate_contractor", 700 },
        { "mpfsdb-fl99-c-2026.zip", "rate_contractor", 700 },
        { "26clabq2.zip", "rate_clfs", 2000 },
        { "26clabq3.zip", "rate_clfs", 2000 },
        { "26clabq4.zip", "rate_clfs", 2000 },
        { "26clabq4.zip", "level_one_description|clinical-lab", 2000 },
        { "medicare-ncci-q1-2027-practitioner-services-mue-table.zip", "edit_mue|ncci-mue-practitioner", 10000 },
        { "medicare-ncci-q1-2027-facility-outpatient-hospital-services-mue-table.zip", "edit_mue|ncci-mue-outpatient-hospital", 10000 },
        { "medicare-ncci-q1-2027-dme-supplier-services-mue-table.zip", "edit_mue|ncci-mue-dme-supplier", 2000 },
        { "medicare-ncci-q1-add-code-edits-120126.zip", "edit_add_on|ncci-add-on", 5000 },
        { "add-code-edits-medicare-effective-10012026.zip", "edit_add_on|ncci-add-on", 5000 },
        { "medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f1.zip", "edit_ptp|ncci-ptp-practitioner", 500000 },
        { "medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f2.zip", "edit_ptp|ncci-ptp-practitioner", 500000 },
        { "medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f3.zip", "edit_ptp|ncci-ptp-practitioner", 500000 },
        { "medicare-ncci-q1-2027-practitioner-ptp-edits-ccipra-v330r0-f4.zip", "edit_ptp|ncci-ptp-practitioner", 500000 },
        { "medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f1.zip", "edit_ptp|ncci-ptp-outpatient-hospital", 400000 },
        { "medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f2.zip", "edit_ptp|ncci-ptp-outpatient-hospital", 400000 },
        { "medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f3.zip", "edit_ptp|ncci-ptp-outpatient-hospital", 400000 },
        { "medicare-ncci-q1-2027-hospital-ptp-edits-ccioph-v330r0-f4.zip", "edit_ptp|ncci-ptp-outpatient-hospital", 400000 },
    };

    [Theory]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ING-11")]
    [MemberData(nameof(Files))]
    public void A_licensed_file_is_read_whole_with_a_license_and_without_Level_I_rows_without_one(string file, string table, int least)
    {
        var path = Path.Combine(Folder, file);
        LicensedFiles.Require(path);
        // A table several datasets fill names its dataset too.
        var named = table.Split('|') is [var t, var d] ? d : null;
        table = named is null ? table : table.Split('|')[0];
        var dataset = named ?? table switch
        {
            "anesthesia_base_units" => "anesthesia-base-units",
            "rate_clfs" => "clinical-lab",
            "rate_contractor" => "contractor-fees-first-coast",
            _ => "physician-fee-schedule",
        };
        var definition = SourceDefinition.Read(Repository.Source(dataset));

        var (licensed, levelOne, keys) = Read(path, definition, table, keepLevelOne: true);
        var (unlicensed, dropped, _) = Read(path, definition, table, keepLevelOne: false);

        Assert.True(licensed >= least, $"{licensed} rows");
        Assert.Equal(levelOne, dropped);
        Assert.Equal(licensed, unlicensed + dropped);
        // Each row has a key of its own, as loading requires (DB-02).
        Assert.True(keys == licensed, $"{licensed - keys} rows repeat a key");
    }

    // Counts only: no code or description is shown.
    [Theory]
    [Trait("Req", "CPT-02")]
    [Trait("Req", "TST-04")]
    [InlineData("rvu26d-updated-08-26-2026.zip", "physician-fee-schedule", "rate_pfs", "short_description")]
    [InlineData("rvu27a-updated-12-17-2026.zip", "physician-fee-schedule", "rate_pfs", "short_description")]
    [InlineData("26clabq4.zip", "clinical-lab", "rate_clfs", "short_description")]
    [InlineData("26clabq4.zip", "clinical-lab", "rate_clfs", "long_description")]
    public void Every_priced_Level_I_code_has_a_description(string file, string dataset, string rates, string description)
    {
        var path = Path.Combine(LicensedFiles.Folder, file);
        LicensedFiles.Require(path);
        var definition = SourceDefinition.Read(Repository.Source(dataset));
        using var archive = new SourceArchive(File.OpenRead(path));
        IEnumerable<SourceRecord> Rows(string table) =>
            new MappedFile(archive, definition.Files.Single(m => m.Table == table && archive.Has(m.Member) && Holds(m, file)), keepLevelOne: true, mayHoldLevelOne: true).Read();

        var described = Rows("level_one_description").Where(r => r.Fields[description].Kind == ValueKind.Present).Select(r => (string)r.Fields["code"].Value!).ToHashSet();
        var priced = Rows(rates).Select(r => (string)r.Fields["code"].Value!).Where(BreakingB.Engine.CodeShape.IsLevelOne).ToHashSet();
        Assert.True(priced.Count > 2000, $"{priced.Count} Level I codes");
        Assert.Equal(0, priced.Count(c => !described.Contains(c)));
    }

    // Whether the mapping is for the quarter a relative value release names, as rvu27a; any other release has one mapping,
    // once a workbook that repeats a plain file is left alone.
    private static bool Holds(FileMapping mapping, string file)
    {
        if (!file.StartsWith("rvu", StringComparison.Ordinal))
        {
            return true;
        }

        var day = new DateOnly(2000 + int.Parse(file.AsSpan(3, 2), System.Globalization.CultureInfo.InvariantCulture), 1 + (3 * (file[5] - 'a')), 1);
        return mapping.Holds(day);
    }

    // Counts only: the rows read, the Level I rows among them (dropped without a license), and the distinct keys.
    private static (int Rows, int Dropped, int Keys) Read(string path, SourceDefinition definition, string table, bool keepLevelOne)
    {
        using var stream = File.OpenRead(path);
        using var archive = new SourceArchive(stream);
        var mapping = definition.Files.Where(m => m.Table == table && archive.Has(m.Member) && Holds(m, Path.GetFileName(path)))
            .OrderBy(m => m.LicensedOnly).ToList() is [var plain, .. var others] && others.TrueForAll(m => m.LicensedOnly) ? plain : throw new InvalidOperationException($"{table} has not one file.");
        // Dental rows kept: what is counted here is the Level I rows a license lets in (CPT-11 is tested apart).
        var file = new MappedFile(archive, mapping, keepLevelOne, definition.Terms.LevelOne != LevelOneContent.Absent, keepDental: true);
        var key = LoadTarget.Find(table).Keys.ToList();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var rows = 0;
        foreach (var record in file.Read())
        {
            rows++;
            keys.Add(string.Join('\u001f', key.Select(k => Convert.ToString(record.Fields[k].Value, System.Globalization.CultureInfo.InvariantCulture))));
        }

        return (rows, file.LevelOneRowsDropped, keys.Count);
    }
}
