using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Data;
using System.Globalization;
using BreakingB.Catalog;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Pricing;

/// <summary>Reads what the engine prices with.</summary>
public static class PricingData
{
    /// <summary>The releases of a bundle.</summary>
    public static async Task<Snapshot> ReadAsync(NpgsqlConnection connection, long bundle) =>
        await ReadAsync(connection, await BundledReleases.ReadAsync(connection, bundle)) with { Bundle = bundle };

    /// <summary>What CMS had published by a day, whenever Breaking B loaded it (ING-19).</summary>
    public static async Task<Snapshot> PublishedByAsync(NpgsqlConnection connection, DateOnly cutoff)
    {
        var releases = await BundledReleases.PublishedByAsync(connection, cutoff);
        return (await ResolveAsync(connection, cutoff, releases)).Label(await ReadAsync(connection, releases));
    }

    /// <summary>Which releases a day resolves to, and how it labels their data, without reading the data.</summary>
    public static async Task<PublishedBy> ResolveAsync(NpgsqlConnection connection, DateOnly cutoff) =>
        await ResolveAsync(connection, cutoff, await BundledReleases.PublishedByAsync(connection, cutoff));

    private static async Task<PublishedBy> ResolveAsync(NpgsqlConnection connection, DateOnly cutoff, BundledReleases releases)
    {
        var first = await connection.ExecuteScalarAsync<DateOnly?>(
            "SELECT min(coalesce(publisher_date, (first_observed_at AT TIME ZONE 'UTC')::date)) FROM release.release WHERE status = 'published'");
        var leftOut = await connection.QueryAsync<(string Dataset, string Title, string Name, DateOnly FirstObserved, DateOnly From, DateOnly Until)>(
            """
            SELECT d.id, d.title, r.name, (r.first_observed_at AT TIME ZONE 'UTC')::date, lower(r.service_dates), upper(r.service_dates)
            FROM release.release r JOIN release.dataset d ON d.id = r.dataset_id
            WHERE r.status = 'published' AND r.publisher_date IS NULL AND (r.first_observed_at AT TIME ZONE 'UTC')::date > @cutoff
            ORDER BY d.title, r.id
            """,
            new { cutoff });
        return new PublishedBy(
            cutoff,
            releases.Key,
            first > cutoff ? first : null,
            [.. leftOut.Select(l => new LeftOutRelease(l.Dataset, $"{l.Title}, {l.Name}", l.FirstObserved, new DateRange(l.From, l.Until)))]);
    }

    /// <summary>The payment modifiers and code lists an Admin confirmed, by role, and the roles where they differ from CMS's (ADR 0021).</summary>
    public static async Task<(IReadOnlyDictionary<string, IReadOnlyList<string>> Lists, FrozenSet<string> Changed)> ReadPaymentModifiersAsync(NpgsqlConnection connection)
    {
        var rows = (await connection.QueryAsync<(string Role, string[] Modifiers, bool Changed)>("SELECT role, modifiers, changed FROM release.payment_modifier")).ToList();
        return (
            rows.ToDictionary(m => m.Role, m => (IReadOnlyList<string>)m.Modifiers, StringComparer.Ordinal),
            rows.Where(m => m.Changed).Select(m => m.Role).ToFrozenSet(StringComparer.Ordinal));
    }

    /// <summary>The data of a set of releases.</summary>
    public static async Task<Snapshot> ReadAsync(NpgsqlConnection connection, BundledReleases releases)
    {
        // The edits take as long as everything else, so at a start of Breaking B they are read beside it.
        var hospitalPairs = await releases.StartAsync("ncci-ptp-outpatient-hospital", ReadPairEditsAsync);
        var practitionerPairs = await releases.StartAsync("ncci-ptp-practitioner", ReadPairEditsAsync);
        var reference = await ReferenceData.ReadAsync(releases);
        var areas = reference.Equipment.Releases.ToDictionary(r => r.Release, r => r.Data);
        var nutrition = await ReadNutritionReleasesAsync(connection, reference.Equipment.Loaded.Releases);
        var equipment = await releases.StartAsync("dmepos", async (c, release) => new EquipmentRelease(await ReadEquipmentAsync(c, release, nutrition.GetValueOrDefault(release)), areas[release]));
        var opps = await releases.EachAsync("opps", ReadOppsAsync);
        var oppsApc = await releases.EachAsync("opps-apc", ReadOppsApcAsync);
        var (finalRule, finalRuleApc) = await ReadFinalRuleRatesAsync(releases, opps);
        var asc = await releases.EachAsync("asc", ReadAscAsync);
        var ascRule = await releases.EachAsync("asc-rule", ReadAscAsync);
        var modifiers = await ReadPaymentModifiersAsync(connection);
        var travelRate = await releases.EachAsync("lab-travel-rate", ReadYearlyValuesAsync);
        var deductible = await releases.EachAsync("part-b-deductible", ReadYearlyValuesAsync);
        return new Snapshot
        {
            AddOnEdits = await releases.EachAsync("ncci-add-on", ReadAddOnEditsAsync),
            CodeEditor = await releases.EachAsync("ioce", ReadCodeEditorAsync),
            Ambulance = await releases.EachAsync("ambulance", ReadAmbulanceAsync),
            AcceptedTerms = await ReadAcceptedTermsAsync(connection),
            AwaitingLicense = await ReadAwaitingLicenseAsync(connection),
            Loading = await ReadLoadingAsync(connection),
            Anesthesia = await releases.EachAsync("anesthesia", ReadAnesthesiaAsync),
            Asc = With(asc, [.. FirstQuarters(ascRule, asc).Select(r => new Served<AscRelease>(r.Rule.Release, r.Rule.Name, r.Quarter, r.Rule.Data))]),
            AscCodePairs = await releases.EachAsync("asc-code-pairs", ReadAscCodePairsAsync),
            AscRule = ascRule,
            AscWageIndex = await releases.EachAsync("asc-wage-index", ReadAscWageIndexAsync),
            BaseUnits = await releases.EachAsync("anesthesia-base-units", ReadBaseUnitsAsync),
            Codes = reference.Codes,
            ContractorFees = await releases.EachAsync("contractor-fees-first-coast", ReadContractorFeesAsync),
            CovidVaccineAdministration = await releases.EachAsync("covid-vaccine-administration", ReadVaccineAdministrationAsync),
            CptContent = await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.cpt_content"),
            DentalContent = await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content"),
            TaxonomyContent = await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.taxonomy_content"),
            Drugs = await releases.EachAsync("part-b-drugs", ReadDrugsAsync),
            Equipment = await equipment,
            Held = await ReadHeldAsync(connection),
            HospitalPairs = await hospitalPairs,
            HospitalUnitLimits = await releases.EachAsync("ncci-mue-outpatient-hospital", ReadUnitLimitsAsync),
            HospitalEnrollments = await releases.EachAsync("hospital-enrollments", ReadHospitalEnrollmentsAsync),
            IppsWageIndex = await releases.EachAsync("ipps-wage-index", ReadIppsWageIndexAsync),
            Lab = await releases.EachAsync("clinical-lab", ReadLabAsync),
            LabTravelRate = travelRate,
            Opps = With(opps, finalRule),
            OppsApc = With(oppsApc, finalRuleApc),
            OppsFinalRule = finalRule.Select(r => r.Release).ToFrozenSet(),
            OppsDrugCosts = await releases.EachAsync("opps-drug-costs", ReadOppsDrugCostsAsync),
            OppsHospitals = await releases.EachAsync("opps-hospitals", ReadOppsHospitalsAsync),
            OppsProviders = await releases.EachAsync("opsf", ReadOppsProvidersAsync),
            OppsRule = await releases.EachAsync("opps-rule", ReadOppsRuleAsync),
            OppsWageIndex = await releases.EachAsync("opps-wage-index", ReadOppsWageIndexAsync),
            PartBDeductible = deductible,
            PaymentModifiers = modifiers.Lists,
            PaymentModifiersChanged = modifiers.Changed,
            WithoutLevelOne = (await connection.QueryAsync<Guid>($"SELECT DISTINCT release_id FROM release.artifact WHERE {LevelOneLeftOut}")).ToFrozenSet(),
            MentalHealthShortage = reference.MentalHealthShortage,
            Physician = await releases.EachAsync("physician-fee-schedule", ReadPhysicianAsync),
            Places = reference.Places,
            Policy = Policy.BuiltIn.After([.. travelRate.Releases.Concat(deductible.Releases).SelectMany(r => r.Serves.SelectMany(days => r.Data.Select(v => v with { From = days.From, Until = days.Until })))]),
            PractitionerPairs = await practitionerPairs,
            PractitionerUnitLimits = await releases.EachAsync("ncci-mue-practitioner", ReadUnitLimitsAsync),
            PrimaryCareShortage = reference.PrimaryCareShortage,
            ProviderTaxonomies = await releases.EachAsync("provider-taxonomy", ReadProviderTaxonomiesAsync),
            SeasonalVaccines = await releases.EachAsync("seasonal-vaccines", ReadDrugsAsync),
            SupplierUnitLimits = await releases.EachAsync("ncci-mue-dme-supplier", ReadUnitLimitsAsync),
            VaccineAdministration = await releases.EachAsync("vaccine-administration", ReadVaccineAdministrationAsync),
            ZipCounties = await releases.EachAsync("zcta-county", ReadZipCountiesAsync),
        };
    }

    // The amounts a document sets for its year (ADR 0078), each with the document it was read from as its source.
    private static async Task<IReadOnlyList<PolicyParameter>> ReadYearlyValuesAsync(NpgsqlConnection connection, Guid release) =>
        [.. (await connection.QueryAsync<(string Name, decimal Amount, string Title, string Address, DateOnly Retrieved)>(
            """
            SELECT v.name, v.amount, r.name, coalesce(a.download_url, r.link), (a.retrieved_at AT TIME ZONE 'UTC')::date
            FROM ref.yearly_value v JOIN release.release r ON r.id = v.release_id JOIN release.artifact a ON a.id = v.artifact_id
            WHERE v.release_id = @release ORDER BY v.name
            """,
            new { release }))
            .Select(v => new PolicyParameter(v.Name, default, null, null, v.Amount, new OfficialSource(v.Title, new Uri(v.Address), v.Retrieved)))];

    // The datasets with a release, at least as new as any published, held until its license or terms are accepted (ING-20).
    /// <summary>The datasets whose own terms an Admin has accepted (CPT-12, ADR 0050).</summary>
    public static async Task<IReadOnlySet<string>> ReadAcceptedTermsAsync(NpgsqlConnection connection) =>
        (await connection.QueryAsync<string>("SELECT dataset_id FROM release.accepted_terms")).ToFrozenSet();

    /// <summary>
    /// The datasets still to be loaded (ENG-14): never checked since the start, or checked before a license was accepted and
    /// without what it lets in. One an Admin paused, or whose check failed, is not waited for.
    /// </summary>
    public static async Task<IReadOnlySet<string>> ReadLoadingAsync(NpgsqlConnection connection) =>
        // Before ingestion has listed any, everything is still to come.
        await connection.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT FROM release.dataset)")
            ? (await connection.QueryAsync<string>("SELECT dataset_id FROM release.still_loading")).ToFrozenSet()
            : new Snapshot().Datasets.Select(d => d.Id).ToFrozenSet();

    private static async Task<IReadOnlySet<string>> ReadAwaitingLicenseAsync(NpgsqlConnection connection) =>
        (await connection.QueryAsync<string>(
            $"SELECT DISTINCT r.dataset_id FROM release.release r WHERE r.status = 'held' AND r.held_reason IN ('license', 'terms') AND {Newest}")).ToFrozenSet();

    // A held release is current while it is at least as new as every published release of its dataset.
    private const string Newest = """
        make_date(coalesce(r.stated_year, r.year), coalesce(r.month, 12), 1) >= coalesce(
          (SELECT max(lower(p.service_dates)) FROM release.release p WHERE p.dataset_id = r.dataset_id AND p.status = 'published'), '-infinity')
        """;

    // A file whose Level I rows pricing lacks: read from a copy archived without them (CPT-09), or removed since (CPT-06).
    // The archive keeps such a copy beside a licensed original too, whose Level I rows are loaded.
    private const string LevelOneLeftOut = "filtered_sha256 IS NOT NULL AND NOT level_one_published";

    // Whether the release's rows left out its Level I rows.
    private static Task<bool> FilteredAsync(NpgsqlConnection connection, Guid release) =>
        connection.ExecuteScalarAsync<bool>($"SELECT EXISTS (SELECT FROM release.artifact WHERE release_id = @release AND {LevelOneLeftOut})", new { release });

    private static async Task<UnitLimits> ReadUnitLimitsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("edit_mue");
        var rows = await connection.QueryAsync<(string Code, decimal Units, string Indicator, string Rationale, Guid Artifact, string Member, int Number)>(
            "SELECT code, units, indicator, rationale, artifact_id, source_member, source_row FROM ref.edit_mue WHERE release_id = @release", new { release });
        return new UnitLimits(
            rows.ToFrozenDictionary(r => r.Code, r => new UnitLimit(r.Units, int.Parse(r.Indicator, CultureInfo.InvariantCulture), r.Rationale, files.Row(r.Artifact, r.Member, r.Number))),
            await FilteredAsync(connection, release));
    }

    // The PTP edits held by a bundle in use, by their state: there are millions, so the releases of a series, the next bundle
    // and those kept for replay share them. A series' rows change only when a list is added to it or its licensed rows are
    // removed (CPT-06, CPT-11), which the state says.
    private static readonly ConcurrentDictionary<string, HeldPairTable> HeldPairs = new(StringComparer.Ordinal);

    // The releases of a series are read side by side at a start: the first reads for all, and the others wait for it.
    private sealed class HeldPairTable
    {
        public SemaphoreSlim Turn { get; } = new(1);

        public WeakReference<PairTable>? Table { get; set; }
    }

    private static async Task<PairEdits> ReadPairEditsAsync(NpgsqlConnection connection, Guid release)
    {
        // As of one moment: a list published or licensed rows removed between two of these reads would not fit the others.
        await using var moment = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        var filtered = await FilteredAsync(connection, release);
        var list = await connection.QuerySingleOrDefaultAsync<(short Series, int Number)?>(
            "SELECT series_id, number FROM ref.edit_ptp_list WHERE release_id = @release", new { release });
        if (list is not { } listed)
        {
            return new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", string.Empty), [], filtered);
        }

        var state = await PairStateAsync(connection, listed.Series);
        var held = HeldPairs.GetOrAdd(state, _ => new HeldPairTable());
        await held.Turn.WaitAsync();
        try
        {
            if (held.Table is null || !held.Table.TryGetTarget(out var table))
            {
                table = await ReadPairTableAsync(connection, listed.Series);
                held.Table = new WeakReference<PairTable>(table);
            }

            return new PairEdits(table, listed.Number, filtered);
        }
        finally
        {
            held.Turn.Release();
            if (held.Table is null)
            {
                // The read failed.
                HeldPairs.TryRemove(KeyValuePair.Create(state, held));
            }

            foreach (var gone in HeldPairs.Where(h => h.Value.Table is { } table && !table.TryGetTarget(out _)))
            {
                HeldPairs.TryRemove(gone);
            }
        }
    }

    // Only the edits in effect on some date a list that has them is for: a row deleted on its effective date never is.
    private static async Task<PairTable> ReadPairTableAsync(NpgsqlConnection connection, short series)
    {
        var files = new SourceFiles("edit_ptp");
        var lists = (await connection.QueryAsync<(int Number, Guid Artifact, string Member, string Release)>(
            "SELECT l.number, l.artifact_id, l.source_member, r.name FROM ref.edit_ptp_list l JOIN release.release r ON r.id = l.release_id WHERE l.series_id = @series",
            new { series })).ToDictionary(l => l.Number, l => (files.Row(l.Artifact, l.Member, 0).File, l.Release));
        var terms = (await connection.QueryAsync<(int Id, DateOnly Effective, DateOnly? Deletion, string Modifier, string Rationale)>(
            "SELECT id, effective, deletion, modifier_indicator, rationale FROM ref.edit_ptp_terms")).ToDictionary(t => t.Id);
        var rows = new PairTable.Builder();
        var known = new Dictionary<(int Terms, int From, int? Until), int>();
        await using var command = new NpgsqlCommand(
            """
            SELECT p.column_one, p.column_two, p.terms_id, p.listed_from, p.listed_until, p.source_row
            FROM ref.edit_ptp_pair p JOIN ref.edit_ptp_terms t ON t.id = p.terms_id
            WHERE p.series_id = $1 AND EXISTS (SELECT FROM ref.edit_ptp_list l
              WHERE l.series_id = p.series_id AND l.number >= p.listed_from AND (p.listed_until IS NULL OR l.number < p.listed_until)
                AND t.effective < upper(l.service_dates) AND (t.deletion IS NULL OR t.deletion > greatest(t.effective, lower(l.service_dates))))
            """,
            connection);
        command.Parameters.AddWithValue(series);
        command.CommandTimeout = 0;

        // Read by hand: a mapper would make an object of every number of millions of rows.
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var key = (reader.GetInt32(2), reader.GetInt32(3), reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4));
            if (!known.TryGetValue(key, out var index))
            {
                var shared = terms[key.Item1];
                known[key] = index = rows.Terms(new PairTerms(shared.Effective, shared.Deletion, shared.Modifier[0], shared.Rationale, key.Item2, key.Item3));
            }

            rows.Add(reader.GetString(0), reader.GetString(1), index, reader.GetInt32(5));
        }

        return new PairTable(lists, rows);
    }

    // What decides the rows of a series: its lists, and the copy of each one's file, whose Level I and dental rows are loaded or not.
    private static async Task<string> PairStateAsync(NpgsqlConnection connection, short series) =>
        (await connection.ExecuteScalarAsync<string>(
            $"""
            SELECT string_agg(concat_ws('|', l.release_id, l.number, l.service_dates,
              (SELECT string_agg(concat_ws(' ', a.id, {LevelOneLeftOut}, a.level_one_published, a.dental_published), ',' ORDER BY a.id) FROM release.artifact a WHERE a.release_id = l.release_id)), ';' ORDER BY l.number)
            FROM ref.edit_ptp_list l WHERE l.series_id = @series
            """,
            new { series }))!;

    private static async Task<AscCodePairs> ReadAscCodePairsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("asc_code_pair");
        var rows = await connection.QueryAsync<(string Device, string Procedure, decimal Share, DateOnly Effective, DateOnly LastDay, Guid Artifact, string Member, int Number)>(
            """
            SELECT device, procedure, share, effective, last_day, artifact_id, source_member, source_row
            FROM ref.asc_code_pair WHERE release_id = @release ORDER BY source_row
            """,
            new { release });
        return new AscCodePairs([.. rows.Select(r => new AscCodePair(r.Device, r.Procedure, r.Share, r.Effective, r.LastDay, files.Row(r.Artifact, r.Member, r.Number)))]);
    }

    private static async Task<AddOnEdits> ReadAddOnEditsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("edit_add_on");
        var rows = await connection.QueryAsync<(string Type, string AddOn, string? Primary, DateOnly Effective, DateOnly? Deletion, Guid Artifact, string Member, int Number)>(
            """
            SELECT type, add_on, primary_code, effective, (SELECT min(d) FROM unnest(ARRAY[deletion, add_on_deletion, primary_deletion]) d), artifact_id, source_member, source_row
            FROM ref.edit_add_on
            WHERE release_id = @release AND effective < upper(service_dates)
            """,
            new { release });
        return new AddOnEdits(
            rows.GroupBy(r => r.AddOn).ToFrozenDictionary(
                g => g.Key,
                g => g.Select(r => new AddOnEdit(int.Parse(r.Type, CultureInfo.InvariantCulture), r.Primary, r.Effective, r.Deletion, files.Row(r.Artifact, r.Member, r.Number))).ToArray()),
            await FilteredAsync(connection, release));
    }

    private sealed record EditorCodeRow(
        string Code, int Lo, int Hi, bool Conditional, bool Independent, bool Inherent, bool Device, bool CtScan, bool XRay, bool InFull, bool OtherApc,
        bool NoCostSharing, bool Outside, bool Planning, bool Ancillary, bool Stv, bool Separate, bool Therapy, bool AdvanceCare, bool Wellness, bool Software,
        Guid Artifact, string Member, int Number);

    // Only codes with a flag pricing reads, and only modifiers that exclude a line from the discount: the rest says nothing.
    private static async Task<CodeEditorData> ReadCodeEditorAsync(NpgsqlConnection connection, Guid release)
    {
        var versions = await connection.QueryAsync<(decimal Version, DateOnly From, DateOnly To, string Name)>(
            "SELECT version, date_started, date_ended, version_id FROM ref.ioce_version WHERE release_id = @release ORDER BY version",
            new { release });
        var codeFiles = new SourceFiles("ioce_code");
        var codes = await connection.QueryAsync<EditorCodeRow>(
            """
            SELECT code AS Code, lo_version::int AS Lo, hi_version::int AS Hi, bilateral_conditional = '1' AS Conditional, bilateral_independent = '1' AS Independent,
              bilateral_inherent = '1' AS Inherent, terminated_device = '1' AS Device, coalesce(ct_scan = '1', false) AS CtScan, coalesce(film_xray = '1', false) AS XRay,
              coalesce('1' IN (section_603_exclusion, deductible_na, deductible_coinsurance_na, coinsurance_na), false) AS InFull, coalesce(section_603_override = '1', false) AS OtherApc,
              coalesce(deductible_coinsurance_na = '1', false) AS NoCostSharing,
              coalesce(comprehensive_exclusion = '1', false) AS Outside, coalesce(radiosurgery_planning = '1', false) AS Planning, coalesce(critical_care_ancillary = '1', false) AS Ancillary,
              coalesce(stv_packaged = '1', false) AS Stv, coalesce(separate_procedure = '1', false) AS Separate, coalesce(therapy_conditional = '1', false) AS Therapy,
              coalesce(advance_care_planning = '1', false) AS AdvanceCare, coalesce(annual_wellness_visit = '1', false) AS Wellness, coalesce(addon_software = '1', false) AS Software,
              artifact_id AS Artifact, source_member AS Member, source_row AS Number
            FROM ref.ioce_code
            WHERE release_id = @release AND '1' IN (bilateral_conditional, bilateral_independent, bilateral_inherent, terminated_device, ct_scan, film_xray, section_603_exclusion, section_603_override, deductible_na, deductible_coinsurance_na, coinsurance_na,
              comprehensive_exclusion, radiosurgery_planning, critical_care_ancillary, stv_packaged, separate_procedure, therapy_conditional, advance_care_planning, annual_wellness_visit, addon_software)
            """,
            new { release });
        var before = await connection.QuerySingleAsync<(bool Modifiers, bool Packaging)>(
            "SELECT coalesce(bool_or(ct_scan IS NULL), false), coalesce(bool_or(comprehensive_exclusion IS NULL), false) FROM ref.ioce_code WHERE release_id = @release",
            new { release });
        var modifierFiles = new SourceFiles("ioce_modifier");
        var addOns = new SourceFiles("ioce_addon_software");
        var modifiers = await connection.QueryAsync<(string Modifier, decimal From, decimal To, Guid Artifact, string Member, int Number)>(
            "SELECT modifier, lo_version, hi_version, artifact_id, source_member, source_row FROM ref.ioce_modifier WHERE release_id = @release AND non_discount = '1'",
            new { release });
        return new CodeEditorData(
            [.. versions.Select(v => new EditorVersion((int)v.Version, v.From, v.To, v.Name))],
            codes.GroupBy(c => c.Code).ToFrozenDictionary(
                g => g.Key,
                g => g.Select(c => new EditorCode(
                    c.Lo,
                    c.Hi,
                    c.Conditional ? BilateralKind.Conditional : c.Independent ? BilateralKind.Independent : c.Inherent ? BilateralKind.Inherent : BilateralKind.None,
                    c.Device,
                    codeFiles.Row(c.Artifact, c.Member, c.Number))
                {
                    CtScan = c.CtScan,
                    XRay = c.XRay,
                    OffCampusInFull = c.InFull,
                    OtherOffCampusApc = c.OtherApc,
                    NoCostSharing = c.NoCostSharing,
                    OutsideComprehensive = c.Outside,
                    RadiosurgeryPlanning = c.Planning,
                    CriticalCareAncillary = c.Ancillary,
                    StvPackaged = c.Stv,
                    SeparateProcedure = c.Separate,
                    TherapyConditional = c.Therapy,
                    AdvanceCarePlanning = c.AdvanceCare,
                    AnnualWellnessVisit = c.Wellness,
                    SoftwareAddOn = c.Software,
                }).ToArray(),
                StringComparer.Ordinal),
            modifiers.GroupBy(m => m.Modifier).ToFrozenDictionary(
                g => g.Key,
                g => g.Select(m => new EditorModifier((int)m.From, (int)m.To, true, modifierFiles.Row(m.Artifact, m.Member, m.Number))).ToArray(),
                StringComparer.Ordinal),
            await FilteredAsync(connection, release))
        {
            ReadsModifierLists = !before.Modifiers,
            ReadsPackagingLists = !before.Packaging,
            Ranks = await EditorValuesAsync(connection, release, "ioce_comprehensive", "rank"),
            DeviceOffsets = await EditorValuesAsync(connection, release, "ioce_device_offset", "offset_amount / 100"),
            SoftwareAddOns = (await EditorRowsAsync<(string AddOn, string Primary, int From, int To, Guid Artifact, string Member, int Number)>(connection, release, "ioce_addon_software", "add_on, primary_code"))
                .GroupBy(r => r.AddOn).ToFrozenDictionary(g => g.Key, g => g.Select(r => new EditorAddOn(r.From, r.To, r.Primary, addOns.Row(r.Artifact, r.Member, r.Number))).ToArray(), StringComparer.Ordinal),
        };
    }

    private static async Task<FrozenDictionary<string, EditorValue[]>> EditorValuesAsync(NpgsqlConnection connection, Guid release, string table, string value)
    {
        var files = new SourceFiles(table);
        var rows = await EditorRowsAsync<(string Code, decimal Value, int From, int To, Guid Artifact, string Member, int Number)>(connection, release, table, $"code, {value}");
        return rows.GroupBy(r => r.Code).ToFrozenDictionary(g => g.Key, g => g.Select(r => new EditorValue(r.From, r.To, r.Value, files.Row(r.Artifact, r.Member, r.Number))).ToArray(), StringComparer.Ordinal);
    }

    // A release lists about seven years of versions and prices dates from its own quarter on, so only the versions of those
    // are kept.
    private static Task<IEnumerable<T>> EditorRowsAsync<T>(NpgsqlConnection connection, Guid release, string table, string columns) =>
        connection.QueryAsync<T>(
            $"""
            SELECT {columns}, lo_version::int, hi_version::int, artifact_id, source_member, source_row FROM ref.{table}
            WHERE release_id = @release AND hi_version >= (SELECT min(version) FROM ref.ioce_version WHERE release_id = @release AND date_ended >= lower(service_dates))
            """,
            new { release });

    private static async Task<PhysicianRelease> ReadPhysicianAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("rate_pfs");
        var rates = await connection.QueryAsync<PhysicianRow>(
            """
            SELECT code AS Code, modifier AS Modifier, status AS Status, work AS Work, pe_nonfacility AS PeNonfacility, nonfacility_na IS NOT NULL AS NonfacilityNa,
              pe_facility AS PeFacility, facility_na IS NOT NULL AS FacilityNa, malpractice AS Malpractice, pctc AS Pctc, global_days AS GlobalDays,
              pre_op AS PreOp, intra_op AS IntraOp, post_op AS PostOp,
              multiple_procedure AS MultipleProcedure, bilateral AS Bilateral, assistant AS Assistant, co_surgeons AS CoSurgeons, team AS Team,
              endoscopy_base AS EndoscopyBase, imaging_family AS ImagingFamily, conversion_factor AS ConversionFactor,
              opps_pe_nonfacility AS OppsPeNonfacility, opps_pe_facility AS OppsPeFacility, opps_malpractice AS OppsMalpractice,
              artifact_id AS Artifact, source_member AS Member, source_row AS Number
            FROM ref.rate_pfs WHERE release_id = @release
            """,
            new { release });
        var qpFiles = new SourceFiles("rate_pfs_qp");
        var qualifying = await connection.QueryAsync<(string Code, string Modifier, decimal Factor, decimal PeNonfacility, decimal PeFacility, decimal Malpractice, Guid Artifact, string Member, int Number)>(
            """
            SELECT code, modifier, conversion_factor, opps_pe_nonfacility, opps_pe_facility, opps_malpractice, artifact_id, source_member, source_row
            FROM ref.rate_pfs_qp WHERE release_id = @release
            """,
            new { release });
        var gpciFiles = new SourceFiles("pfs_gpci");
        var indices = await connection.QueryAsync<(string Contractor, string Locality, decimal Work, decimal PracticeExpense, decimal Malpractice, Guid Artifact, string Member, int Number)>(
            "SELECT contractor, locality, work, practice_expense, malpractice, artifact_id, source_member, source_row FROM ref.pfs_gpci WHERE release_id = @release",
            new { release });
        return new PhysicianRelease(
            rates.Select(r => (r.Code, r.Modifier, new PhysicianRate
            {
                Status = r.Status,
                Work = r.Work,
                PeNonfacility = r.PeNonfacility,
                NonfacilityNa = r.NonfacilityNa,
                PeFacility = r.PeFacility,
                FacilityNa = r.FacilityNa,
                Malpractice = r.Malpractice,
                Pctc = r.Pctc,
                GlobalDays = r.GlobalDays,
                Shares = r.PreOp is { } pre && r.IntraOp is { } intra && r.PostOp is { } post ? new GlobalShares(pre, intra, post) : null,
                MultipleProcedure = r.MultipleProcedure,
                Bilateral = r.Bilateral,
                Assistant = r.Assistant,
                CoSurgeons = r.CoSurgeons,
                Team = r.Team,
                EndoscopyBase = r.EndoscopyBase,
                ImagingFamily = r.ImagingFamily,
                ConversionFactor = r.ConversionFactor,
                Opps = new OppsValues(r.OppsPeNonfacility, r.OppsPeFacility, r.OppsMalpractice),
                Row = files.Row(r.Artifact, r.Member, r.Number),
            })),
            qualifying.Select(q => (q.Code, q.Modifier, new QpRate(q.Factor, new OppsValues(q.PeNonfacility, q.PeFacility, q.Malpractice), qpFiles.Row(q.Artifact, q.Member, q.Number)))),
            indices.Select(g => (g.Contractor, g.Locality, new Gpci(g.Work, g.PracticeExpense, g.Malpractice, gpciFiles.Row(g.Artifact, g.Member, g.Number)))));
    }

    private static async Task<AnesthesiaFactors> ReadAnesthesiaAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("anesthesia_conversion");
        var rows = await connection.QueryAsync<(string Contractor, string Locality, decimal Standard, decimal Qualifying, Guid Artifact, string Member, int Number)>(
            """
            SELECT contractor, locality, conversion_factor, qp_conversion_factor, artifact_id, source_member, source_row
            FROM ref.anesthesia_conversion WHERE release_id = @release
            """,
            new { release });
        return new AnesthesiaFactors(rows.Select(r => (r.Contractor, r.Locality, new AnesthesiaFactor(r.Standard, r.Qualifying, files.Row(r.Artifact, r.Member, r.Number)))));
    }

    private static async Task<VaccineAdministrationRates> ReadVaccineAdministrationAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("rate_vaccine_administration");
        var rows = await connection.QueryAsync<(string Contractor, string Locality, string Code, decimal Rate, decimal Factor, Guid Artifact, string Member, int Number)>(
            """
            SELECT contractor, locality, code, rate, gaf, artifact_id, source_member, source_row
            FROM ref.rate_vaccine_administration WHERE release_id = @release
            """,
            new { release });
        return new VaccineAdministrationRates([.. rows.Select(r => (r.Contractor, r.Locality, r.Code, new VaccineAdministrationRate(r.Rate, r.Factor, files.Row(r.Artifact, r.Member, r.Number))))]);
    }

    private static async Task<BaseUnits> ReadBaseUnitsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("anesthesia_base_units");
        var rows = await connection.QueryAsync<(string Code, decimal Units, Guid Artifact, string Member, int Number)>(
            "SELECT code, base_units, artifact_id, source_member, source_row FROM ref.anesthesia_base_units WHERE release_id = @release", new { release });
        return new BaseUnits(rows.Select(r => (r.Code, r.Units, files.Row(r.Artifact, r.Member, r.Number))));
    }

    // The datasets with a held release at least as new as any published, and since when.
    private static async Task<IReadOnlyDictionary<string, DateOnly>> ReadHeldAsync(NpgsqlConnection connection)
    {
        var held = await connection.QueryAsync<(string Dataset, DateOnly Since)>(
            $"""
            SELECT r.dataset_id, min((e.at AT TIME ZONE 'UTC')::date)
            FROM release.release r
            CROSS JOIN LATERAL (SELECT max(at) AS at FROM release.release_event WHERE release_id = r.id AND to_status = 'held') e
            WHERE r.status = 'held' AND {Newest}
            GROUP BY r.dataset_id
            """);
        return held.ToDictionary(h => h.Dataset, h => h.Since);
    }

    private static async Task<AmbulanceRates> ReadAmbulanceAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("rate_ambulance");
        var rows = await connection.QueryAsync<AmbulanceRow>(
            """
            SELECT contractor AS Contractor, locality AS Locality, code AS Code, urban AS Urban, rural AS Rural, super_rural AS SuperRural, rural_miles_1_to_17 AS FirstMiles,
              artifact_id AS Artifact, source_member AS Member, source_row AS Number
            FROM ref.rate_ambulance WHERE release_id = @release
            """,
            new { release });
        return new AmbulanceRates(rows.Select(r => (r.Contractor, r.Locality, r.Code, new AmbulanceRate(r.Urban, r.Rural, r.SuperRural, r.FirstMiles, files.Row(r.Artifact, r.Member, r.Number)))));
    }

    private static async Task<DrugRelease> ReadDrugsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("rate_drug");
        var limits = await connection.QueryAsync<(string Code, string? Dosage, decimal? Limit, decimal? Percent, string? ClottingFactor, string? Notes, Guid Artifact, string Member, int Number)>(
            "SELECT code, dosage, payment_limit, coinsurance_percent, clotting_factor, notes, artifact_id, source_member, source_row FROM ref.rate_drug WHERE release_id = @release",
            new { release });
        var listFiles = new SourceFiles("drug_not_payable");
        var notPayable = await connection.QueryAsync<(string Code, Guid Artifact, string Member, int Number)>(
            "SELECT code, artifact_id, source_member, source_row FROM ref.drug_not_payable WHERE release_id = @release", new { release });
        return new DrugRelease(
            limits.ToFrozenDictionary(l => l.Code, l => new DrugLimit(l.Dosage, l.Limit, l.Percent / 100, files.Row(l.Artifact, l.Member, l.Number)) { ClottingFactor = l.ClottingFactor is not null, Notes = l.Notes }),
            notPayable.ToFrozenDictionary(d => d.Code, d => listFiles.Row(d.Artifact, d.Member, d.Number)))
        {
            // Every quarter's file has clotting factors, so one without any was loaded before they were read.
            ReadsClottingFactors = limits.Any(l => l.ClottingFactor is not null),
        };
    }

    private static async Task<AscRelease> ReadAscAsync(NpgsqlConnection connection, Guid release)
    {
        var (surgicalFiles, ancillaryFiles) = (new SourceFiles("rate_asc_surgical"), new SourceFiles("rate_asc_ancillary"));
        var surgical = await connection.QueryAsync<(string Code, string Marks, string Discounted, string Indicator, decimal? Rate, Guid Artifact, string Member, int Number)>(
            "SELECT code, marks, discounted, indicator, rate, artifact_id, source_member, source_row FROM ref.rate_asc_surgical WHERE release_id = @release",
            new { release });
        var ancillary = await connection.QueryAsync<(string Code, string Marks, string Indicator, decimal? Rate, decimal? Copayment, Guid Artifact, string Member, int Number)>(
            "SELECT code, marks, indicator, rate, ira_copayment, artifact_id, source_member, source_row FROM ref.rate_asc_ancillary WHERE release_id = @release",
            new { release });
        var deviceFiles = new SourceFiles("asc_device");
        var devices = (await connection.QueryAsync<(string Code, decimal? Amount, Guid Artifact, string Member, int Number)>(
            "SELECT code, amount, artifact_id, source_member, source_row FROM ref.asc_device WHERE release_id = @release", new { release })).ToDictionary(d => d.Code);
        AscDevicePart? DevicePart(string code) => devices.TryGetValue(code, out var d) && d.Amount is { } amount ? new AscDevicePart(amount, deviceFiles.Row(d.Artifact, d.Member, d.Number)) : null;
        return new AscRelease(surgical
            .Select(r => (r.Code, Rate: new AscRate(true, r.Indicator, r.Marks, r.Rate, r.Discounted == "Y", null, surgicalFiles.Row(r.Artifact, r.Member, r.Number)) { Device = DevicePart(r.Code) }))
            .Concat(ancillary.Select(r => (r.Code, Rate: new AscRate(false, r.Indicator, r.Marks, r.Rate, false, r.Copayment, ancillaryFiles.Row(r.Artifact, r.Member, r.Number)))))
            // No code is on both lists in the files read; were one, its surgical row would price it.
            .GroupBy(r => r.Code)
            .ToFrozenDictionary(g => g.Key, g => g.First().Rate))
        {
            ReadsDevices = devices.Count > 0,
        };
    }

    private static async Task<AscWageIndexRelease> ReadAscWageIndexAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("asc_wage_index");
        var rows = await connection.QueryAsync<(string Cbsa, string Name, decimal WageIndex, Guid Artifact, string Member, int Number)>(
            "SELECT cbsa, name, wage_index, artifact_id, source_member, source_row FROM ref.asc_wage_index WHERE release_id = @release", new { release });
        var countyFiles = new SourceFiles("asc_county_cbsa");
        var counties = await connection.QueryAsync<(string Fips, string County, string State, string Cbsa, Guid Artifact, string Member, int Number)>(
            "SELECT fips, county, state, cbsa, artifact_id, source_member, source_row FROM ref.asc_county_cbsa WHERE release_id = @release", new { release });
        return new(
            rows.ToFrozenDictionary(r => r.Cbsa, r => new AscWageIndex(r.Cbsa, r.Name, r.WageIndex, files.Row(r.Artifact, r.Member, r.Number))),
            counties.ToFrozenDictionary(r => r.Fips, r => new CountyArea(r.Fips, r.County, r.State, r.Cbsa, countyFiles.Row(r.Artifact, r.Member, r.Number))));
    }

    // A row without a taxonomy or a specialty says nothing about either; the codes are keyed as a claim writes them.
    private static async Task<FrozenDictionary<string, IReadOnlyList<ProviderTaxonomy>>> ReadProviderTaxonomiesAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("provider_taxonomy");
        var rows = await connection.QueryAsync<(string Taxonomy, string Specialty, string? Type, Guid Artifact, string Member, int Number)>(
            "SELECT taxonomy, specialty, provider_type, artifact_id, source_member, source_row FROM ref.provider_taxonomy WHERE release_id = @release AND taxonomy IS NOT NULL AND specialty IS NOT NULL",
            new { release });
        return rows.GroupBy(r => r.Taxonomy.Trim().ToUpperInvariant(), StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<ProviderTaxonomy>)[.. g.Select(r => new ProviderTaxonomy(r.Specialty, r.Type, files.Row(r.Artifact, r.Member, r.Number)))], StringComparer.Ordinal);
    }

    // A part of a county in no ZCTA has no ZCTA, and places no ZIP code.
    private static async Task<FrozenDictionary<string, IReadOnlyList<ZctaCounty>>> ReadZipCountiesAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("zcta_county");
        var rows = await connection.QueryAsync<(string Zcta, string County, Guid Artifact, string Member, int Number)>(
            "SELECT zcta, county, artifact_id, source_member, source_row FROM ref.zcta_county WHERE release_id = @release AND zcta IS NOT NULL", new { release });
        return rows.GroupBy(r => r.Zcta).ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<ZctaCounty>)[.. g.Select(r => new ZctaCounty(r.County, files.Row(r.Artifact, r.Member, r.Number)))]);
    }

    /// <summary>
    /// Each final rule's own addenda A and B for January to March of its year, while no quarterly addendum B serves those
    /// dates (ADR 0053): CMS posts January's around the turn of the year, and the rule's come out in November.
    /// </summary>
    private static async Task<(IReadOnlyList<Served<OppsRelease>> Codes, IReadOnlyList<Served<FrozenDictionary<string, OppsApc>>> Apcs)> ReadFinalRuleRatesAsync(BundledReleases releases, Dataset<OppsRelease> quarterly)
    {
        List<Served<OppsRelease>> codes = [];
        List<Served<FrozenDictionary<string, OppsApc>>> apcs = [];
        foreach (var (rule, quarter) in FirstQuarters(await releases.EachAsync("opps-rule", (_, release) => Task.FromResult(release)), quarterly))
        {
            if (await releases.ReadAsync(rule.Release, ReadOppsAsync) is { Codes.Count: > 0 } rates)
            {
                codes.Add(new(rule.Release, rule.Name, quarter, rates));
                apcs.Add(new(rule.Release, rule.Name, quarter, await releases.ReadAsync(rule.Release, ReadOppsApcAsync)));
            }
        }

        return (codes, apcs);
    }

    // A final rule's releases, each with January to March of its year, where no quarterly release serves January 1.
    private static IEnumerable<(Served<TRule> Rule, IReadOnlyList<DateRange> Quarter)> FirstQuarters<TRule, T>(Dataset<TRule> rules, Dataset<T> quarterly) =>
        from rule in rules.Releases
        from first in rule.Serves.Select(s => s.From)
        where first is { Month: 1, Day: 1 } && quarterly.On(first) is null
        select (rule, (IReadOnlyList<DateRange>)[new DateRange(first, first.AddMonths(3))]);

    // In order of date, with CMS's own quarterly release first for a date both serve.
    private static Dataset<T> With<T>(Dataset<T> quarterly, IReadOnlyList<Served<T>> finalRule) =>
        quarterly with { Releases = [.. quarterly.Releases.Concat(finalRule).OrderBy(r => r.Serves.Min(s => s.From))] };

    private static async Task<OppsRelease> ReadOppsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("rate_opps");
        var rows = await connection.QueryAsync<(string Code, string Indicator, string? Apc, decimal? Rate, decimal? Copayment, decimal? Minimum, decimal? Adjusted, Guid Artifact, string Member, int Number)>(
            "SELECT code, indicator, apc, rate, copayment, minimum_copayment, adjusted_copayment, artifact_id, source_member, source_row FROM ref.rate_opps WHERE release_id = @release",
            new { release });
        return new OppsRelease(rows.ToFrozenDictionary(r => r.Code, r => new OppsRate(r.Indicator, r.Apc, r.Rate, r.Copayment, r.Minimum, r.Adjusted, files.Row(r.Artifact, r.Member, r.Number))));
    }

    private static async Task<FrozenDictionary<string, OppsApc>> ReadOppsApcAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("opps_apc");
        var rows = await connection.QueryAsync<(string Apc, string Title, string Indicator, decimal? Rate, decimal? Copayment, decimal? Minimum, decimal? Adjusted, Guid Artifact, string Member, int Number)>(
            "SELECT apc, title, indicator, rate, copayment, minimum_copayment, adjusted_copayment, artifact_id, source_member, source_row FROM ref.opps_apc WHERE release_id = @release",
            new { release });
        return rows.ToFrozenDictionary(r => r.Apc, r => new OppsApc(r.Apc, r.Title, r.Indicator, r.Rate, r.Copayment, r.Minimum, r.Adjusted, files.Row(r.Artifact, r.Member, r.Number)));
    }

    private static async Task<OppsRule> ReadOppsRuleAsync(NpgsqlConnection connection, Guid release)
    {
        var (rankFiles, complexityFiles, compositeFiles, offsetFiles) = (new SourceFiles("opps_rank"), new SourceFiles("opps_complexity"), new SourceFiles("opps_composite"), new SourceFiles("opps_remedy_offset"));
        var ranks = await connection.QueryAsync<(string Code, decimal Rank, Guid Artifact, string Member, int Number)>(
            "SELECT code, rank, artifact_id, source_member, source_row FROM ref.opps_rank WHERE release_id = @release", new { release });
        var complexity = await connection.QueryAsync<(string Primary, string Secondary, string Apc, Guid Artifact, string Member, int Number)>(
            "SELECT primary_code, secondary_code, apc, artifact_id, source_member, source_row FROM ref.opps_complexity WHERE release_id = @release", new { release });
        var composites = await connection.QueryAsync<(string Code, string Composite, Guid Artifact, string Member, int Number)>(
            "SELECT code, composite, artifact_id, source_member, source_row FROM ref.opps_composite WHERE release_id = @release", new { release });
        var offset = await connection.QueryAsync<(string Ccn, Guid Artifact, string Member, int Number)>(
            "SELECT ccn, artifact_id, source_member, source_row FROM ref.opps_remedy_offset WHERE release_id = @release", new { release });
        return new OppsRule(
            ranks.ToFrozenDictionary(r => r.Code, r => new OppsRank(r.Rank, rankFiles.Row(r.Artifact, r.Member, r.Number))),
            complexity.ToFrozenDictionary(r => (r.Primary, r.Secondary), r => new OppsComplexity(r.Apc, complexityFiles.Row(r.Artifact, r.Member, r.Number))),
            composites.ToFrozenDictionary(r => r.Code, r => new OppsComposite(r.Composite, compositeFiles.Row(r.Artifact, r.Member, r.Number))),
            offset.ToFrozenDictionary(r => r.Ccn, r => offsetFiles.Row(r.Artifact, r.Member, r.Number)));
    }

    private static async Task<FrozenDictionary<string, OppsHospital>> ReadOppsHospitalsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("opps_hospital");
        var rows = await connection.QueryAsync<(string Ccn, string Name, string Cbsa, string RuralSch, decimal WageIndex, string Cmhc, decimal? CostOfLiving, Guid Artifact, string Member, int Number)>(
            "SELECT ccn, name, cbsa, rural_sch, wage_index, cmhc, cost_of_living, artifact_id, source_member, source_row FROM ref.opps_hospital WHERE release_id = @release", new { release });
        return rows.ToFrozenDictionary(r => r.Ccn, r => new OppsHospital(r.Ccn, r.Name, r.Cbsa, r.RuralSch == "Y", r.WageIndex, r.Cmhc == "Y", files.Row(r.Artifact, r.Member, r.Number)) { CostOfLiving = r.CostOfLiving });
    }

    private static async Task<FrozenDictionary<string, OppsProvider>> ReadOppsProvidersAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("opps_provider");
        var rows = await connection.QueryAsync<ProviderRow>(
            """
            SELECT ccn, npi, effective, termination, provider_type AS type, quality, waiver, special_payment AS specialpayment, cbsa_actual AS cbsaactual,
              cbsa_wage AS cbsawage, payment_cbsa AS paymentcbsa, special_wage_index AS specialwageindex, state_code AS statecode, county_code AS countycode,
              supplemental_flag AS supplementalflag, supplemental_wage_index AS supplementalwageindex, artifact_id AS artifact, source_member AS member,
              source_row AS number
            FROM ref.opps_provider WHERE release_id = @release
            """,
            new { release });
        return rows.ToFrozenDictionary(r => r.Ccn, r => new OppsProvider(r.Ccn, r.Npi, r.Effective, r.Termination, r.Type, r.Quality, files.Row(r.Artifact, r.Member, r.Number))
        {
            Waiver = r.Waiver,
            SpecialPayment = r.SpecialPayment,
            CbsaActual = r.CbsaActual,
            CbsaWage = r.CbsaWage,
            PaymentCbsa = r.PaymentCbsa,
            SpecialWageIndex = r.SpecialWageIndex,
            StateCode = r.StateCode,
            CountyCode = r.CountyCode,
            SupplementalFlag = r.SupplementalFlag,
            SupplementalWageIndex = r.SupplementalWageIndex,
        });
    }

    // Dapper sets these by column name.
    private sealed class ProviderRow
    {
        public string Ccn { get; init; } = string.Empty;

        public string? Npi { get; init; }

        public DateOnly Effective { get; init; }

        public DateOnly? Termination { get; init; }

        public string? Type { get; init; }

        public string? Quality { get; init; }

        public string? Waiver { get; init; }

        public string? SpecialPayment { get; init; }

        public string? CbsaActual { get; init; }

        public string? CbsaWage { get; init; }

        public string? PaymentCbsa { get; init; }

        public decimal? SpecialWageIndex { get; init; }

        public string? StateCode { get; init; }

        public string? CountyCode { get; init; }

        public string? SupplementalFlag { get; init; }

        public decimal? SupplementalWageIndex { get; init; }

        public Guid Artifact { get; init; }

        public string Member { get; init; } = string.Empty;

        public int Number { get; init; }
    }

    private static async Task<OppsWageIndexRelease> ReadOppsWageIndexAsync(NpgsqlConnection connection, Guid release)
    {
        return new(await ReadAsync("opps_prior_wage_index"), await ReadAsync("opps_special_wage_index"));

        async Task<FrozenDictionary<string, OppsListedWageIndex>> ReadAsync(string table)
        {
            var files = new SourceFiles(table);
            var rows = await connection.QueryAsync<(string Ccn, decimal WageIndex, Guid Artifact, string Member, int Number)>(
                $"SELECT ccn, wage_index, artifact_id, source_member, source_row FROM ref.{table} WHERE release_id = @release", new { release });
            return rows.ToFrozenDictionary(r => r.Ccn.Trim(), r => new OppsListedWageIndex(r.WageIndex, files.Row(r.Artifact, r.Member, r.Number)));
        }
    }

    // Two codes of the claims year can have become one.
    private static async Task<FrozenDictionary<string, IReadOnlyList<OppsDrugCost>>> ReadOppsDrugCostsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("opps_drug_cost");
        var rows = await connection.QueryAsync<(string Code, decimal Cost, Guid Artifact, string Member, int Number)>(
            "SELECT code, mean_unit_cost, artifact_id, source_member, source_row FROM ref.opps_drug_cost WHERE release_id = @release AND code IS NOT NULL AND mean_unit_cost IS NOT NULL ORDER BY source_row", new { release });
        return rows.GroupBy(r => r.Code).ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<OppsDrugCost>)[.. g.Select(r => new OppsDrugCost(r.Cost, files.Row(r.Artifact, r.Member, r.Number)))]);
    }

    private static async Task<IppsWageIndexRelease> ReadIppsWageIndexAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("ipps_wage_index");
        var rows = await connection.QueryAsync<(string Cbsa, string State, decimal? WageIndex, decimal? Reclassified, decimal? ImputedFloor, Guid Artifact, string Member, int Number)>(
            "SELECT cbsa, state_code, wage_index, reclassified, imputed_floor, artifact_id, source_member, source_row FROM ref.ipps_wage_index WHERE release_id = @release", new { release });
        var countyFiles = new SourceFiles("ipps_outmigration");
        var counties = await connection.QueryAsync<(string County, decimal Adjustment, Guid Artifact, string Member, int Number)>(
            "SELECT county, adjustment, artifact_id, source_member, source_row FROM ref.ipps_outmigration WHERE release_id = @release", new { release });
        return new(
            rows.ToFrozenDictionary(r => (r.Cbsa.Trim(), r.State.Trim()), r => new IppsWageIndex(r.Cbsa.Trim(), r.State.Trim(), r.WageIndex, r.Reclassified, r.ImputedFloor, files.Row(r.Artifact, r.Member, r.Number))),
            counties.ToFrozenDictionary(r => IppsWageIndexRelease.County(r.County), r => new IppsOutmigration(r.County, r.Adjustment, countyFiles.Row(r.Artifact, r.Member, r.Number)), StringComparer.Ordinal));
    }

    // An enrollment without a CCN cannot be matched to a hospital; CMS lists each CCN once, and the first row stands.
    private static async Task<FrozenDictionary<string, HospitalEnrollment>> ReadHospitalEnrollmentsAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("hospital_enrollment");
        var rows = await connection.QueryAsync<(string Ccn, string Name, string? Dba, string Type, string? State, Guid Artifact, string Member, int Number)>(
            "SELECT ccn, name, dba, provider_type, state, artifact_id, source_member, source_row FROM ref.hospital_enrollment WHERE release_id = @release AND ccn IS NOT NULL ORDER BY source_row",
            new { release });
        return rows.GroupBy(r => r.Ccn.Trim(), StringComparer.Ordinal).ToFrozenDictionary(
            g => g.Key,
            g => new HospitalEnrollment(g.Key, g.First().Name, g.First().Dba, g.First().Type, g.First().State, files.Row(g.First().Artifact, g.First().Member, g.First().Number)),
            StringComparer.Ordinal);
    }

    private static async Task<LabRelease> ReadLabAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("rate_clfs");
        var rates = await connection.QueryAsync<(string Code, string Modifier, DateOnly Effective, string Indicator, decimal Rate, Guid Artifact, string Member, int Number)>(
            "SELECT code, modifier, effective, indicator, rate, artifact_id, source_member, source_row FROM ref.rate_clfs WHERE release_id = @release",
            new { release });
        return new LabRelease(rates.ToFrozenDictionary(
            r => (r.Code, r.Modifier),
            r => new LabRate(r.Effective, r.Indicator, r.Rate, files.Row(r.Artifact, r.Member, r.Number))));
    }

    private static async Task<ContractorFees> ReadContractorFeesAsync(NpgsqlConnection connection, Guid release)
    {
        var files = new SourceFiles("rate_contractor");
        var rows = await connection.QueryAsync<(string Contractor, string Locality, string Code, string Modifier, string Note, decimal Par, decimal Nonpar, decimal LimitingCharge, Guid Artifact, string Member, int Number)>(
            """
            SELECT contractor, locality, code, modifier, note, par, nonpar, limiting_charge, artifact_id, source_member, source_row
            FROM ref.rate_contractor WHERE release_id = @release
            """,
            new { release });
        return new ContractorFees(rows.Select(r => (r.Contractor, r.Locality, r.Code, r.Modifier, r.Note, r.Par, r.Nonpar, r.LimitingCharge, files.Row(r.Artifact, r.Member, r.Number))));
    }

    // The release each one's fees for parenteral and enteral nutrition are in: its own, or the newest before it that year,
    // since CMS sets them each January and publishes them again only to correct them (42 CFR 414.102).
    private static async Task<IReadOnlyDictionary<Guid, Engine.LoadedRelease>> ReadNutritionReleasesAsync(NpgsqlConnection connection, IReadOnlyList<Engine.LoadedRelease> releases)
    {
        var with = (await connection.QueryAsync<Guid>("SELECT DISTINCT release_id FROM ref.rate_dme_nutrition")).ToHashSet();
        var published = releases.Where(r => with.Contains(r.Release)).ToList();
        return releases
            .Select(r => (r.Release, From: published.Where(p => First(p).Year == First(r).Year && First(p) <= First(r)).MaxBy(First)))
            .Where(r => r.From is not null)
            .ToDictionary(r => r.Release, r => r.From!);

        static DateOnly First(Engine.LoadedRelease release) => release.Serves.Min(s => s.From);
    }

    private static async Task<EquipmentRates> ReadEquipmentAsync(NpgsqlConnection connection, Guid release, Engine.LoadedRelease? nutrition)
    {
        var items = new Dictionary<(string Code, string Modifiers), Amounts>();
        var files = new SourceFiles("rate_dme");
        foreach (var r in await ReadAsync("modifier_2 AS Modifier2, state AS Place, category AS Category, CASE WHEN rural = 'yes' THEN base_fee END AS RuralFee, gap_fill = 'yes' AS GapFill", "rate_dme"))
        {
            var found = Item(r);
            found.Category = r.Category;
            found.States.Add(r.Place, Price(r, files));
        }

        if (nutrition is not null)
        {
            files = new SourceFiles("rate_dme_nutrition");
            var publishedIn = nutrition.Release == release ? null : nutrition;
            foreach (var r in await ReadAsync("modifier_2 AS Modifier2, state AS Place, CASE WHEN rural = 'yes' THEN base_fee END AS RuralFee", "rate_dme_nutrition", nutrition.Release))
            {
                var found = Item(r);
                found.Category = EquipmentPrices.Nutrition;
                found.States[r.Place] = Price(r, files) with { PublishedIn = publishedIn };
            }
        }

        files = new SourceFiles("rate_dme_area");
        foreach (var r in await ReadAsync("modifier_2 AS Modifier2, modifier_3 AS Modifier3, area AS Place", "rate_dme_area"))
        {
            Item(r).Areas.Add(r.Place, Price(r, files));
        }

        files = new SourceFiles("rate_dme_mail_order");
        foreach (var r in await ReadAsync("modifier_2 AS Modifier2, modifier_3 AS Modifier3, 'mail order' AS Place", "rate_dme_mail_order"))
        {
            Item(r).MailOrder = Price(r, files);
        }

        return new EquipmentRates(items.GroupBy(i => i.Key.Code).ToFrozenDictionary(
            code => code.Key,
            code => code.ToFrozenDictionary(i => i.Key.Modifiers, i => i.Value.Done(code.Select(o => o.Value.Category).FirstOrDefault(c => c is not null)))));

        Amounts Item(Row r)
        {
            var key = (r.Code, EquipmentRates.Key([r.Modifier, r.Modifier2, r.Modifier3]));
            return items.TryGetValue(key, out var found) ? found : items[key] = new Amounts();
        }

        static EquipmentPrice Price(Row r, SourceFiles files) => new(r.Place, r.Fee, r.RuralFee, r.GapFill, files.Row(r.Artifact, r.Member, r.Number));

        Task<IEnumerable<Row>> ReadAsync(string columns, string table, Guid? from = null) => connection.QueryAsync<Row>(
            $"SELECT code AS Code, modifier AS Modifier, {columns}, fee AS Fee, artifact_id AS Artifact, source_member AS Member, source_row AS Number FROM ref.{table} WHERE release_id = @release",
            new { release = from ?? release });
    }

    private sealed class Amounts
    {
        public string? Category { get; set; }

        public Dictionary<string, EquipmentPrice> States { get; } = [];

        public Dictionary<string, EquipmentPrice> Areas { get; } = [];

        public EquipmentPrice? MailOrder { get; set; }

        public EquipmentPrices Done(string? category) => new()
        {
            Category = Category ?? category ?? string.Empty,
            States = States.ToFrozenDictionary(),
            Areas = Areas.ToFrozenDictionary(),
            MailOrder = MailOrder,
        };
    }

    private sealed class PhysicianRow
    {
        public string Code { get; init; } = string.Empty;

        public string Modifier { get; init; } = string.Empty;

        public string Status { get; init; } = string.Empty;

        public decimal Work { get; init; }

        public decimal PeNonfacility { get; init; }

        public bool NonfacilityNa { get; init; }

        public decimal PeFacility { get; init; }

        public bool FacilityNa { get; init; }

        public decimal Malpractice { get; init; }

        public string Pctc { get; init; } = string.Empty;

        public string GlobalDays { get; init; } = string.Empty;

        public decimal? PreOp { get; init; }

        public decimal? IntraOp { get; init; }

        public decimal? PostOp { get; init; }

        public string MultipleProcedure { get; init; } = string.Empty;

        public string Bilateral { get; init; } = string.Empty;

        public string Assistant { get; init; } = string.Empty;

        public string CoSurgeons { get; init; } = string.Empty;

        public string Team { get; init; } = string.Empty;

        public string? EndoscopyBase { get; init; }

        public string ImagingFamily { get; init; } = string.Empty;

        public decimal ConversionFactor { get; init; }

        public decimal OppsPeNonfacility { get; init; }

        public decimal OppsPeFacility { get; init; }

        public decimal OppsMalpractice { get; init; }

        public Guid Artifact { get; init; }

        public string Member { get; init; } = string.Empty;

        public int Number { get; init; }
    }

    private sealed class AmbulanceRow
    {
        public string Contractor { get; init; } = string.Empty;

        public string Locality { get; init; } = string.Empty;

        public string Code { get; init; } = string.Empty;

        public decimal? Urban { get; init; }

        public decimal? Rural { get; init; }

        public decimal? SuperRural { get; init; }

        public decimal? FirstMiles { get; init; }

        public Guid Artifact { get; init; }

        public string Member { get; init; } = string.Empty;

        public int Number { get; init; }
    }

    private sealed class Row
    {
        public string Code { get; init; } = string.Empty;

        public string Modifier { get; init; } = string.Empty;

        public string Modifier2 { get; init; } = string.Empty;

        public string Modifier3 { get; init; } = string.Empty;

        public string Place { get; init; } = string.Empty;

        public string? Category { get; init; }

        public decimal? Fee { get; init; }

        public decimal? RuralFee { get; init; }

        public bool GapFill { get; init; }

        public Guid Artifact { get; init; }

        public string Member { get; init; } = string.Empty;

        public int Number { get; init; }
    }
}

/// <summary>What a cutoff day resolves to (ING-19): its releases, named by their key, and the labels its estimates carry.</summary>
public sealed record PublishedBy(DateOnly Cutoff, string Releases, DateOnly? FirstPublished, IReadOnlyList<LeftOutRelease> LeftOut)
{
    /// <summary>The data of those releases, labeled as published by the day.</summary>
    public Snapshot Label(Snapshot data) => data with
    {
        Bundle = null,
        Cutoff = Cutoff,
        FirstPublished = FirstPublished,
        LeftOut = LeftOut,
        // The loaded amounts are of releases published by then already.
        Policy = data.Policy.PublishedBy(Cutoff),
    };
}
