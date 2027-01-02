using BreakingB.Ingestion.Reading;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// A reference table that mappings can fill. Mappings can come from outside the build (ING-15), so
/// they name only the tables and columns listed here.
/// </summary>
public sealed class LoadTarget
{
    private static readonly Dictionary<string, LoadTarget> Targets = new LoadTarget[]
    {
        new("anesthesia_base_units",
        [
            new("code", ColumnKind.Code, Key: true),
            new("base_units", ColumnKind.Number),
        ]),
        new("anesthesia_conversion",
        [
            new("contractor", ColumnKind.Text, Key: true),
            new("locality", ColumnKind.Text, Key: true),
            new("conversion_factor", ColumnKind.Number),
            new("qp_conversion_factor", ColumnKind.Number),
            new("mp_gpci", ColumnKind.Number),
            new("pe_gpci", ColumnKind.Number),
            new("work_gpci", ColumnKind.Number),
        ],
        new Reference("zip-locality", "zip_locality", ["contractor", "locality"])),
        // The shares the year's anesthesia factors were calculated with; only FormulaChecks reads them.
        new("anesthesia_share",
        [
            new("mp", ColumnKind.Number),
            new("pe", ColumnKind.Number),
            new("work", ColumnKind.Number),
        ], isShortList: true, onlyChecked: true),
        // A new year's file may well list other devices.
        new("asc_code_pair",
        [
            new("device", ColumnKind.Code, Key: true),
            new("procedure", ColumnKind.Code, Key: true),
            new("share", ColumnKind.Number),
            new("effective", ColumnKind.Date, Key: true),
            new("last_day", ColumnKind.Date),
        ], isShortList: true),
        new("asc_county_cbsa",
        [
            new("fips", ColumnKind.Text, Key: true),
            new("mark", ColumnKind.Text),
            new("county", ColumnKind.Text),
            new("state", ColumnKind.Text),
            new("cbsa", ColumnKind.Text),
        ]),
        new("asc_device",
        [
            new("code", ColumnKind.Code, Key: true),
            new("amount", ColumnKind.Amount, Optional: true),
        ]),
        new("asc_wage_index",
        [
            new("cbsa", ColumnKind.Text, Key: true),
            new("name", ColumnKind.Text),
            new("wage_index", ColumnKind.Number),
        ]),
        // The descriptions of dental codes (CPT-11): none without the ADA license, so a release may have none.
        new("dental_description",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("description", ColumnKind.Text, Optional: true),
        ], isShortList: true),
        new("dmepos_area_zip",
        [
            new("state", ColumnKind.Text),
            new("zip", ColumnKind.Text, Key: true),
            new("area", ColumnKind.Text),
            new("area_name", ColumnKind.Text),
        ]),
        new("dmepos_rural_zip",
        [
            new("state", ColumnKind.Text),
            new("zip", ColumnKind.Text, Key: true),
        ]),
        new("drug_not_payable", [new("code", ColumnKind.Code, Key: true)], isShortList: true),
        new("edit_add_on",
        [
            new("type", ColumnKind.Text),
            new("add_on", ColumnKind.Code, Key: true),
            new("add_on_deletion", ColumnKind.Date, Optional: true),
            new("primary_code", ColumnKind.Code, Key: true, Optional: true),
            new("primary_deletion", ColumnKind.Date, Optional: true),
            new("effective", ColumnKind.Date, Key: true),
            new("deletion", ColumnKind.Date, Optional: true),
            new("notes", ColumnKind.Text, Optional: true),
        ]),
        new("edit_mue",
        [
            new("code", ColumnKind.Code, Key: true),
            new("units", ColumnKind.Number),
            new("indicator", ColumnKind.Text),
            new("rationale", ColumnKind.Text),
        ]),
        new("edit_ptp",
        [
            new("column_one", ColumnKind.Code, Key: true),
            new("column_two", ColumnKind.Code, Key: true),
            new("effective", ColumnKind.Date, Key: true),
            new("deletion", ColumnKind.Date, Key: true, Optional: true),
            new("modifier_indicator", ColumnKind.Text, Key: true),
            new("rationale", ColumnKind.Text, Key: true),
        ], isListedOnce: true),
        new("hcpcs_code",
        [
            new("code", ColumnKind.Code, Key: true),
            new("short_description", ColumnKind.Text, Optional: true),
            new("long_description", ColumnKind.Text, Optional: true),
            new("coverage", ColumnKind.Text, Optional: true),
            new("pricing", ColumnKind.Text, Optional: true),
            new("multiple_pricing", ColumnKind.Text, Optional: true),
            new("added", ColumnKind.Date),
            new("last_day", ColumnKind.Date, Optional: true),
        ]),
        new("hcpcs_modifier",
        [
            new("modifier", ColumnKind.Modifier, Key: true),
            new("short_description", ColumnKind.Text, Optional: true),
            new("long_description", ColumnKind.Text, Optional: true),
            new("coverage", ColumnKind.Text, Optional: true),
            new("added", ColumnKind.Date),
            new("last_day", ColumnKind.Date, Optional: true),
        ]),
        new("hpsa_zip",
        [
            new("state", ColumnKind.Text),
            new("zip", ColumnKind.Text, Key: true),
        ]),
        new("hospital_enrollment",
        [
            new("enrollment", ColumnKind.Text, Key: true),
            new("ccn", ColumnKind.Text, Optional: true),
            new("name", ColumnKind.Text),
            new("dba", ColumnKind.Text, Optional: true),
            new("provider_type", ColumnKind.Text),
            new("state", ColumnKind.Text, Optional: true),
        ]),
        new("ioce_addon_software",
        [
            new("add_on", ColumnKind.Code, Key: true),
            new("primary_code", ColumnKind.Code, Key: true),
            new("lo_version", ColumnKind.Number, Key: true, Window: true),
            new("hi_version", ColumnKind.Number),
        ]),
        new("ioce_code",
        [
            new("code", ColumnKind.Code, Key: true),
            new("lo_version", ColumnKind.Number, Key: true, Window: true),
            new("hi_version", ColumnKind.Number),
            new("bilateral_conditional", ColumnKind.Text),
            new("bilateral_independent", ColumnKind.Text),
            new("bilateral_inherent", ColumnKind.Text),
            new("terminated_device", ColumnKind.Text),
            new("ct_scan", ColumnKind.Text),
            new("film_xray", ColumnKind.Text),
            new("section_603_exclusion", ColumnKind.Text),
            new("section_603_override", ColumnKind.Text),
            new("deductible_na", ColumnKind.Text),
            new("deductible_coinsurance_na", ColumnKind.Text),
            new("coinsurance_na", ColumnKind.Text),
            new("addon_software", ColumnKind.Text),
            new("advance_care_planning", ColumnKind.Text),
            new("annual_wellness_visit", ColumnKind.Text),
            new("comprehensive_exclusion", ColumnKind.Text),
            new("critical_care_ancillary", ColumnKind.Text),
            new("radiosurgery_planning", ColumnKind.Text),
            new("separate_procedure", ColumnKind.Text),
            new("stv_packaged", ColumnKind.Text),
            new("therapy_conditional", ColumnKind.Text),
        ]),
        new("ioce_comprehensive",
        [
            new("code", ColumnKind.Code, Key: true),
            new("lo_version", ColumnKind.Number, Key: true, Window: true),
            new("hi_version", ColumnKind.Number),
            new("rank", ColumnKind.Number),
        ]),
        new("ioce_device_offset",
        [
            new("code", ColumnKind.Code, Key: true),
            new("lo_version", ColumnKind.Number, Key: true, Window: true),
            new("hi_version", ColumnKind.Number),
            new("offset_amount", ColumnKind.Number),
        ]),
        new("ioce_modifier",
        [
            new("modifier", ColumnKind.Modifier, Key: true),
            new("lo_version", ColumnKind.Number, Key: true, Window: true),
            new("hi_version", ColumnKind.Number),
            new("non_discount", ColumnKind.Text),
        ]),
        new("ioce_version",
        [
            new("version", ColumnKind.Number, Key: true),
            new("date_started", ColumnKind.Date),
            new("date_ended", ColumnKind.Date),
            new("version_id", ColumnKind.Text),
        ]),
        new("ipps_outmigration",
        [
            new("county", ColumnKind.Text, Key: true),
            new("adjustment", ColumnKind.Number),
        ]),
        new("ipps_wage_index",
        [
            new("cbsa", ColumnKind.Text, Key: true),
            new("state_code", ColumnKind.Text, Key: true),
            new("wage_index", ColumnKind.Number, Optional: true),
            new("reclassified", ColumnKind.Number, Optional: true),
            new("imputed_floor", ColumnKind.Number, Optional: true),
        ]),
        // CMS's descriptions of Level I codes (CPT-02): none without a CPT license, so a release may have none.
        new("level_one_description",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("short_description", ColumnKind.Text, Optional: true),
            new("long_description", ColumnKind.Text, Optional: true, OnlySome: true),
        ], isShortList: true),
        new("opps_apc",
        [
            new("apc", ColumnKind.Text, Key: true),
            new("title", ColumnKind.Text),
            new("indicator", ColumnKind.Text),
            new("rate", ColumnKind.Amount, Optional: true),
            new("copayment", ColumnKind.Amount, Optional: true),
            new("minimum_copayment", ColumnKind.Amount, Optional: true),
            new("adjusted_copayment", ColumnKind.Amount, Optional: true),
        ]),
        new("opps_complexity",
        [
            new("primary_code", ColumnKind.Code, Key: true),
            new("secondary_code", ColumnKind.Code, Key: true),
            new("apc", ColumnKind.Text),
        ]),
        new("opps_composite",
        [
            new("code", ColumnKind.Code, Key: true),
            new("composite", ColumnKind.Text),
        ]),
        // A code of the claims year can have no successor, and one without claims has no mean.
        new("opps_drug_cost",
        [
            new("claims_code", ColumnKind.Code, Key: true),
            new("code", ColumnKind.Code, Optional: true),
            new("mean_unit_cost", ColumnKind.Amount, Optional: true),
        ]),
        new("opps_hospital",
        [
            new("ccn", ColumnKind.Text, Key: true),
            new("name", ColumnKind.Text),
            new("cbsa", ColumnKind.Text),
            new("rural_sch", ColumnKind.Text),
            new("wage_index", ColumnKind.Number),
            new("cmhc", ColumnKind.Text),
            new("cost_of_living", ColumnKind.Number, Optional: true),
        ]),
        new("opps_prior_wage_index",
        [
            new("ccn", ColumnKind.Text, Key: true),
            new("wage_index", ColumnKind.Number),
        ]),
        new("opps_provider",
        [
            new("ccn", ColumnKind.Text, Key: true),
            new("npi", ColumnKind.Text, Optional: true),
            new("effective", ColumnKind.Date),
            new("termination", ColumnKind.Date, Optional: true),
            new("provider_type", ColumnKind.Text, Optional: true),
            new("quality", ColumnKind.Text, Optional: true),
            new("waiver", ColumnKind.Text, Optional: true),
            new("special_payment", ColumnKind.Text, Optional: true),
            new("cbsa_actual", ColumnKind.Text, Optional: true),
            new("cbsa_wage", ColumnKind.Text, Optional: true),
            new("payment_cbsa", ColumnKind.Text, Optional: true),
            new("special_wage_index", ColumnKind.Number, Optional: true),
            new("state_code", ColumnKind.Text, Optional: true),
            new("county_code", ColumnKind.Text, Optional: true),
            new("supplemental_flag", ColumnKind.Text, Optional: true),
            new("supplemental_wage_index", ColumnKind.Number, Optional: true),
        ]),
        new("opps_rank",
        [
            new("code", ColumnKind.Code, Key: true),
            new("rank", ColumnKind.Number),
        ]),
        new("opps_remedy_offset", [new("ccn", ColumnKind.Text, Key: true)]),
        // A handful of hospitals, fewer each year.
        new("opps_special_wage_index",
        [
            new("ccn", ColumnKind.Text, Key: true),
            new("wage_index", ColumnKind.Number),
        ], isShortList: true),
        new("pfs_gpci",
        [
            new("contractor", ColumnKind.Text, Key: true),
            new("locality", ColumnKind.Text, Key: true),
            new("work", ColumnKind.Number),
            new("practice_expense", ColumnKind.Number),
            new("malpractice", ColumnKind.Number),
        ],
        new Reference("zip-locality", "zip_locality", ["contractor", "locality"])),
        new("provider_taxonomy",
        [
            new("specialty", ColumnKind.Text, Key: true, Optional: true),
            new("provider_type", ColumnKind.Text, Key: true, Optional: true),
            new("taxonomy", ColumnKind.Text, Key: true, Optional: true),
        ]),
        new("rate_ambulance",
        [
            new("contractor", ColumnKind.Text, Key: true),
            new("locality", ColumnKind.Text, Key: true),
            new("code", ColumnKind.Code, Key: true),
            new("relative_value", ColumnKind.Number),
            new("practice_cost_index", ColumnKind.Number),
            new("base_rate", ColumnKind.Amount),
            new("urban", ColumnKind.Amount, Optional: true),
            new("rural", ColumnKind.Amount, Optional: true),
            new("super_rural", ColumnKind.Amount, Optional: true),
            new("rural_miles_1_to_17", ColumnKind.Amount, Optional: true),
        ],
        new Reference("zip-locality", "zip_locality", ["contractor", "locality"])),
        new("rate_contractor",
        [
            new("contractor", ColumnKind.Text, Key: true),
            new("locality", ColumnKind.Text, Key: true),
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("note", ColumnKind.Text, Key: true),
            new("par", ColumnKind.Amount),
            new("nonpar", ColumnKind.Amount),
            new("limiting_charge", ColumnKind.Amount),
        ],
        new Reference("zip-locality", "zip_locality", ["contractor", "locality"])),
        new("rate_asc_ancillary",
        [
            new("code", ColumnKind.Code, Key: true),
            new("marks", ColumnKind.Text),
            new("indicator", ColumnKind.Text),
            new("rate", ColumnKind.Amount, Optional: true),
            new("ira_copayment", ColumnKind.Amount, Optional: true),
        ]),
        new("rate_asc_surgical",
        [
            new("code", ColumnKind.Code, Key: true),
            new("marks", ColumnKind.Text),
            new("discounted", ColumnKind.Text),
            new("indicator", ColumnKind.Text),
            new("rate", ColumnKind.Amount, Optional: true),
        ]),
        new("rate_clfs",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("effective", ColumnKind.Date),
            new("indicator", ColumnKind.Text),
            new("rate", ColumnKind.Amount),
        ]),
        new("rate_dme",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("modifier_2", ColumnKind.Modifier, Key: true),
            new("state", ColumnKind.Text, Key: true),
            new("category", ColumnKind.Text),
            new("fee", ColumnKind.Amount, Optional: true),
            new("base_fee", ColumnKind.Amount, Optional: true),
            new("rural", ColumnKind.Text),
            new("gap_fill", ColumnKind.Text),
        ]),
        new("rate_dme_area",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("modifier_2", ColumnKind.Modifier, Key: true),
            new("modifier_3", ColumnKind.Modifier, Key: true),
            new("area", ColumnKind.Text, Key: true),
            new("fee", ColumnKind.Amount),
        ],
        new Reference("dmepos", "dmepos_area_zip", ["area"])),
        new("rate_dme_mail_order",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("modifier_2", ColumnKind.Modifier, Key: true),
            new("modifier_3", ColumnKind.Modifier, Key: true),
            new("fee", ColumnKind.Amount),
        ]),
        new("rate_dme_nutrition",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("modifier_2", ColumnKind.Modifier, Key: true),
            new("state", ColumnKind.Text, Key: true),
            new("fee", ColumnKind.Amount, Optional: true),
            new("base_fee", ColumnKind.Amount, Optional: true),
            new("rural", ColumnKind.Text),
        ], isCarried: true),
        new("rate_opps",
        [
            new("code", ColumnKind.Code, Key: true),
            new("indicator", ColumnKind.Text),
            new("apc", ColumnKind.Text, Optional: true),
            new("rate", ColumnKind.Amount, Optional: true),
            new("copayment", ColumnKind.Amount, Optional: true),
            new("minimum_copayment", ColumnKind.Amount, Optional: true),
            new("adjusted_copayment", ColumnKind.Amount, Optional: true),
        ]),
        new("rate_pfs",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("status", ColumnKind.Text),
            new("work", ColumnKind.Number),
            new("pe_nonfacility", ColumnKind.Number),
            new("nonfacility_na", ColumnKind.Text, Optional: true),
            new("pe_facility", ColumnKind.Number),
            new("facility_na", ColumnKind.Text, Optional: true),
            new("malpractice", ColumnKind.Number),
            new("pctc", ColumnKind.Text),
            new("global_days", ColumnKind.Text),
            new("pre_op", ColumnKind.Number),
            new("intra_op", ColumnKind.Number),
            new("post_op", ColumnKind.Number),
            new("multiple_procedure", ColumnKind.Text),
            new("bilateral", ColumnKind.Text),
            new("assistant", ColumnKind.Text),
            new("co_surgeons", ColumnKind.Text),
            new("team", ColumnKind.Text),
            new("endoscopy_base", ColumnKind.Code, Optional: true),
            new("imaging_family", ColumnKind.Text),
            new("conversion_factor", ColumnKind.Number),
            new("opps_pe_nonfacility", ColumnKind.Number),
            new("opps_pe_facility", ColumnKind.Number),
            new("opps_malpractice", ColumnKind.Number),
        ]),
        new("rate_pfs_qp",
        [
            new("code", ColumnKind.Code, Key: true),
            new("modifier", ColumnKind.Modifier, Key: true),
            new("conversion_factor", ColumnKind.Number),
            new("opps_pe_nonfacility", ColumnKind.Number),
            new("opps_pe_facility", ColumnKind.Number),
            new("opps_malpractice", ColumnKind.Number),
        ]),
        new("rate_drug",
        [
            new("code", ColumnKind.Code, Key: true),
            new("dosage", ColumnKind.Text, Optional: true),
            new("payment_limit", ColumnKind.Amount, Optional: true),
            new("coinsurance_percent", ColumnKind.Number, Optional: true),
            new("clotting_factor", ColumnKind.Text, Optional: true, OnlySome: true),
            new("notes", ColumnKind.Text, Optional: true),
        ]),
        new("rate_vaccine_administration",
        [
            new("contractor", ColumnKind.Text, Key: true),
            new("locality", ColumnKind.Text, Key: true),
            new("code", ColumnKind.Code, Key: true),
            new("gaf", ColumnKind.Number),
            new("rate", ColumnKind.Amount),
        ],
        new Reference("zip-locality", "zip_locality", ["contractor", "locality"])),
        // The group CMS puts each code in, for code search (SRCH-01); no price reads it.
        new("service_group",
        [
            new("code", ColumnKind.Code, Key: true),
            new("category", ColumnKind.Text),
            new("subcategory", ColumnKind.Text),
            new("family", ColumnKind.Text, Optional: true),
        ]),
        // One amount a document sets for its year, under the name data/rules/policy.json gives it, and the parts it is made of.
        new("yearly_value",
        [
            new("name", ColumnKind.Text, Key: true),
            new("amount", ColumnKind.Amount),
            new("mileage", ColumnKind.Amount, Optional: true, OnlySome: true),
            new("personnel", ColumnKind.Amount, Optional: true, OnlySome: true),
        ], isShortList: true),
        new("zcta_county",
        [
            new("zcta", ColumnKind.Text, Key: true, Optional: true),
            new("county", ColumnKind.Text, Key: true),
        ]),
        new("zip_locality",
        [
            new("state", ColumnKind.Text),
            new("zip", ColumnKind.Text, Key: true),
            new("contractor", ColumnKind.Text),
            new("locality", ColumnKind.Text),
            new("area", ColumnKind.Text),
            new("extension", ColumnKind.Text),
        ]),
        new("zip_plus_four",
        [
            new("state", ColumnKind.Text),
            new("zip", ColumnKind.Text, Key: true),
            new("plus_four", ColumnKind.Text, Key: true),
            new("contractor", ColumnKind.Text),
            new("locality", ColumnKind.Text),
            new("area", ColumnKind.Text),
        ]),
    }.ToDictionary(t => t.Table);

    private LoadTarget(string table, IReadOnlyList<TargetColumn> columns, Reference? reference = null, bool isShortList = false, bool onlyChecked = false, bool isCarried = false, bool isListedOnce = false)
    {
        IsCarried = isCarried;
        IsListedOnce = isListedOnce;
        IsOnlyChecked = onlyChecked;
        IsShortList = isShortList;
        Table = table;
        Columns = columns;
        Reference = reference;
    }

    public string Table { get; }

    public IReadOnlyList<TargetColumn> Columns { get; }

    public Reference? Reference { get; }

    /// <summary>Whether a release may well replace every row, or have none.</summary>
    public bool IsShortList { get; }

    /// <summary>Whether a release without the file prices with the rows of the newest one before it that year (PS-DME).</summary>
    public bool IsCarried { get; }

    /// <summary>
    /// Whether the table is a view that shows each release its rows, which are stored once for every release that has them
    /// (ADR 0086): <see cref="PairLists"/> writes and deletes them.
    /// </summary>
    public bool IsListedOnce { get; }

    /// <summary>
    /// Whether only a check reads it, never a price. Any other table's file, unless its rows are carried through the year,
    /// must be there: a release without it would otherwise replace a whole one and take its rows out of use (ING-19).
    /// </summary>
    public bool IsOnlyChecked { get; }

    public IEnumerable<string> Keys => Columns.Where(c => c.Key).Select(c => c.Name);

    public IEnumerable<string> Amounts => Columns.Where(c => c.Kind == ColumnKind.Amount).Select(c => c.Name);

    /// <summary>
    /// Every column that holds a code or a modifier, so removing licensed content (CPT-06, CPT-11, CPT-12) finds a code in
    /// any of them, as loading does, and never a text column that only has a similar name.
    /// </summary>
    internal static IReadOnlyList<(string Table, string Column, ColumnKind Kind)> CodeColumns { get; } =
        [.. Targets.Values
            .SelectMany(t => t.Columns.Where(c => c.Kind is ColumnKind.Code or ColumnKind.Modifier).Select(c => (t.Table, c.Name, c.Kind)))
            .OrderBy(c => c.Table, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal)];

    public static LoadTarget Find(string table) =>
        Targets.GetValueOrDefault(table) ?? throw new InvalidDataException($"There is no table {table} to load.");

    internal void Check(FileMapping mapping)
    {
        if (mapping.Optional && !IsOnlyChecked && !IsCarried)
        {
            throw new InvalidDataException($"The mapping for {Table}: only a table that a check reads, or whose rows are carried through the year, can have an optional file.");
        }

        foreach (var (name, field) in mapping.Fields.Where(f => f.Value.Type is not (FieldType.Year or FieldType.YearQuarter)))
        {
            var column = Columns.FirstOrDefault(c => c.Name == name)
                ?? throw new InvalidDataException($"{Table} has no column {name}.");
            var fits = column.Kind switch
            {
                // Level I rows are recognized by their code, so a code is never read as plain text.
                ColumnKind.Code => field.Type == FieldType.Code,
                ColumnKind.Date => field.Type is FieldType.Date or FieldType.JulianDate,
                ColumnKind.Modifier => field.Type == FieldType.Modifier,
                ColumnKind.Text => field.Type is FieldType.Choice or FieldType.Description or FieldType.Text,
                _ => field.Type is FieldType.Money or FieldType.Number,
            };
            if (!fits)
            {
                throw new InvalidDataException($"{Table}.{name} cannot hold {field.Type}.");
            }

            if (!column.Optional && (field.BlankIsMissing || field.ZeroIsMissing || field.NotApplicable is not null))
            {
                throw new InvalidDataException($"{Table}.{name} cannot be missing.");
            }
        }

        if (mapping.Spread is { } spread && !(Kind(spread.Name) is ColumnKind.Code or ColumnKind.Text && Kind(spread.Value) == ColumnKind.Amount))
        {
            throw new InvalidDataException($"{Table} cannot hold spread columns in {spread.Name} and {spread.Value}.");
        }

        if (Columns.FirstOrDefault(c => !c.OnlySome && !mapping.Fields.ContainsKey(c.Name) && c.Name != mapping.Spread?.Name && c.Name != mapping.Spread?.Value) is { } unmapped)
        {
            throw new InvalidDataException($"{Table}.{unmapped.Name} is not mapped.");
        }

        ColumnKind? Kind(string name) => Columns.FirstOrDefault(c => c.Name == name)?.Kind;
    }
}

public enum ColumnKind
{
    Amount,
    Code,
    Date,
    Modifier,
    Number,
    Text,
}

/// <param name="Key">Whether the column identifies the row, within a release and a date.</param>
/// <param name="Optional">Whether the value may be missing.</param>
/// <param name="Window">Whether every release writes this part of the key anew, as where its range of versions starts, so that it tells nothing about what changed.</param>
/// <param name="OnlySome">Whether only some files have the column: a mapping may leave it out, and its rows then lack the value.</param>
public sealed record TargetColumn(string Name, ColumnKind Kind, bool Key = false, bool Optional = false, bool Window = false, bool OnlySome = false);

/// <summary>Values that must exist in another table, of the same release or another dataset, under the same column names.</summary>
public sealed record Reference(string Dataset, string Table, IReadOnlyList<string> Columns);
