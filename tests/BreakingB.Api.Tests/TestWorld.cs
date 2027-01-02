using System.Collections.Frozen;
using System.Globalization;
using BreakingB.Catalog;
using BreakingB.Engine;

namespace BreakingB.Api.Tests;

/// <summary>
/// Synthetic data with real HCPCS Level II codes. Its amounts, dates and policy are made up, so the amounts
/// expected from it are arithmetic and say nothing about what Medicare pays.
/// </summary>
public static class TestWorld
{
    /// <summary>A drug, from July 2026: $10.00 a unit, 20 percent coinsurance (synthetic), with a coverage label from the HCPCS record layout.</summary>
    public const string Drug = "J0739";

    /// <summary>A cane: $100.00 in state XX (synthetic).</summary>
    public const string Cane = "E0100";

    /// <summary>One of the labels the HCPCS record layout lists for the coverage code (CODE-06).</summary>
    public const string DrugCoverage = "Special coverage instructions apply";

    /// <summary>A quad cane, for which the data has no amount, labeled not covered (synthetic assignment).</summary>
    public const string Unpriced = "E0105";

    /// <summary>A label the HCPCS record layout lists for a code Medicare does not cover (CODE-06).</summary>
    public const string NotCoveredLabel = "Not payable by Medicare";

    public const string State = "XX";

    /// <summary>A hospital outpatient clinic visit, which only the OPPS pays: $100.00 under APC 5012 (synthetic), copayment $20.00.</summary>
    public const string Visit = "G0463";

    /// <summary>A synthetic hospital's CCN, in the shape CMS uses, with letters no real CCN has.</summary>
    public const string GeneralCcn = "SYN001";

    /// <summary>A synthetic children's hospital the impact file leaves out, priced from its Provider Specific File record (PS-06).</summary>
    public const string ChildrensCcn = "SYN003";

    /// <summary>A hospital that only the Provider Specific File has, which gives no names.</summary>
    public const string UnnamedCcn = "SYN009";
    public const string UnnamedNpi = "0000000009";

    /// <summary>
    /// The synthetic hospital's NPI, the billing provider's in <see cref="Synthetic837"/>: ten digits whose last is
    /// deliberately not the check digit, so it is no one's (EDI-05).
    /// </summary>
    public static readonly string GeneralNpi = FailingNpi("123456789");

    /// <summary>A made-up ZIP code in state XX.</summary>
    public static readonly string Zip = 10.ToString("D5", CultureInfo.InvariantCulture);

    private static readonly string[] Modifiers = ["GP", "JW", "NU", "RR"];

    public static readonly OfficialSource Source = new("Synthetic", new Uri("https://example.com/synthetic"), new DateOnly(2026, 1, 1));

    public static readonly DateRange Always = Span("2025-01-01", "2028-01-01");

    /// <summary>Drugs priced to September 30, equipment to June 30, 2026.</summary>
    public static readonly Snapshot Snapshot = World(drugsUntil: "2026-10-01");

    /// <summary>A synthetic drug release for October 2026 that CMS lists and nobody has loaded.</summary>
    public static readonly Guid OctoberDrugs = new("00000000-0000-7000-8000-000000000031");

    /// <summary>The catalog beside <see cref="Snapshot"/>: drugs ready to September 30, October's listed and verified to load.</summary>
    public static readonly DataCatalog Catalog = new(
        [
            new CatalogRelease
            {
                Id = OctoberDrugs, Dataset = "part-b-drugs", Title = "Synthetic part-b-drugs data", Name = "Synthetic drugs October 2026",
                Year = 2026, Month = 10, Status = CatalogStatus.AvailableToLoad, TermsVerified = true,
            },
        ],
        [new ReadyDates("part-b-drugs", new DateOnly(2026, 1, 1), new DateOnly(2026, 10, 1))],
        new Dictionary<string, string[]>());

    /// <summary>The data after the drug release for July to September was rolled back.</summary>
    public static readonly Snapshot RolledBack = World(drugsUntil: "2026-07-01") with { Bundle = 2 };

    /// <summary>The data once drug and equipment releases cover all of 2026 and 2027.</summary>
    public static readonly Snapshot Complete = World(drugsUntil: "2028-01-01", equipmentUntil: "2028-01-01") with { Bundle = 3 };

    /// <summary>
    /// <see cref="Snapshot"/> with a second equipment release for the rest of 2026, in which the cane is $110.00 (synthetic).
    /// </summary>
    public static readonly Snapshot Repriced = Snapshot with
    {
        Bundle = 4,
        Equipment = new("dmepos", "Synthetic dmepos data", [
            Snapshot.Equipment.Releases[0] with { Name = "Synthetic equipment January 2026" },
            new(new Guid("00000000-0000-7000-8000-000000000032"), "Synthetic equipment July 2026", [Span("2026-07-01", "2027-01-01")], Equipment(110))]),
    };

    /// <summary><see cref="Complete"/>, in which the cane is $100.00 in 2026 and $110.00 in 2027 (synthetic).</summary>
    public static readonly Snapshot TwoYears = Complete with
    {
        Bundle = 4,
        Equipment = new("dmepos", "Synthetic dmepos data", [
            Complete.Equipment.Releases[0] with { Name = "Synthetic equipment 2026", Serves = [Span("2026-01-01", "2027-01-01")] },
            new(new Guid("00000000-0000-7000-8000-000000000032"), "Synthetic equipment 2027", [Span("2027-01-01", "2028-01-01")], Equipment(110))]),
    };

    /// <summary>Basic life support, non-emergency: a HCPCS Level II ambulance code, $400.00 in every area (synthetic).</summary>
    public const string Ambulance = "A0428";

    /// <summary><see cref="Snapshot"/> with an ambulance fee schedule, for checking where an ambulance line is priced.</summary>
    public static readonly Snapshot WithAmbulance = Snapshot with
    {
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Ambulance)],
            Modifiers.Select(m => Code(m))), Always),
        Ambulance = Dataset("ambulance", new AmbulanceRates([("0", "0", Ambulance, new AmbulanceRate(400, 400, 400, null, Row("rate_ambulance", 1)))]), Always),
    };

    /// <summary>An inpatient-only procedure, status indicator C in the OPPS (synthetic).</summary>
    public const string InpatientOnly = "G0341";

    /// <summary>A drug the OPPS pays separately, status indicator G: $50.00 a unit under APC 9002 (synthetic).</summary>
    public const string OutpatientDrug = "J9035";

    /// <summary>
    /// <see cref="Snapshot"/> with <see cref="InpatientOnly"/> and <see cref="OutpatientDrug"/> in the OPPS, on bundle 4,
    /// which jobs can pin.
    /// </summary>
    public static readonly Snapshot ForInpatientOnly = Snapshot with
    {
        Bundle = 4,
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Visit), Code(InpatientOnly), Code(OutpatientDrug)],
            Modifiers.Select(m => Code(m))), Always),
        Opps = Dataset("opps", new OppsRelease(new Dictionary<string, OppsRate>
        {
            [InpatientOnly] = new("C", null, null, null, null, null, Row("rate_opps", 2)),
            [OutpatientDrug] = new("G", "9002", 50, null, 10, null, Row("rate_opps", 3)),
            [Visit] = new("V", "5012", 100, null, 20, null, Row("rate_opps", 1)),
        }.ToFrozenDictionary()), Always),
    };

    /// <summary><see cref="Snapshot"/> with <see cref="OutpatientDrug"/> at $50.00 a unit and no coinsurance, as CMS lists a preventive drug (synthetic).</summary>
    public static readonly Snapshot ForNoCostSharing = Snapshot with
    {
        Bundle = 4,
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(OutpatientDrug, pricing: "51")],
            Modifiers.Select(m => Code(m))), Always),
        Drugs = Dataset(
            "part-b-drugs",
            new DrugRelease(new Dictionary<string, DrugLimit>
            {
                [Drug] = new(null, 10, 0.2m, Row("rate_drug", 1)),
                [OutpatientDrug] = new(null, 50, 0m, Row("rate_drug", 2)),
            }.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty),
            Span("2026-01-01", "2026-10-01")),
    };

    /// <summary>
    /// <see cref="ForInpatientOnly"/> with made-up coding edits for hospitals: <see cref="Visit"/> is denied beside
    /// <see cref="OutpatientDrug"/> unless a modifier says otherwise, and the drug has a limit of 3 units a day; on bundle 4,
    /// which jobs can pin.
    /// </summary>
    public static readonly Snapshot ForHospitalEdits = ForInpatientOnly with
    {
        Bundle = 4,
        Codes = Dataset("hcpcs", new CodeSet([Code(Visit), Code(OutpatientDrug)], Modifiers.Append("XU").Select(m => Code(m))), Always),
        HospitalPairs = Dataset("ncci-ptp-outpatient-hospital", new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", "edit_ptp.txt"), [(OutpatientDrug, Visit, On("2026-01-01"), null, '1', "Synthetic rationale", 1)], false), Always),
        HospitalUnitLimits = Dataset("ncci-mue-outpatient-hospital", new UnitLimits(new Dictionary<string, UnitLimit> { [OutpatientDrug] = new(3, 3, "Synthetic rationale", Row("edit_mue", 1)) }.ToFrozenDictionary(), false), Always),
    };

    /// <summary>A handgrip with an amount for new, rented and used, and another for each beside KE.</summary>
    public const string Grip = "A4636";

    /// <summary>A stimulator with amounts only for KF beside new, rented or used.</summary>
    public const string Paired = "E0747";

    /// <summary>
    /// <see cref="Snapshot"/> with modifiers that count together, in the sets CMS's October 2026 equipment file has for these
    /// codes; every amount is made up.
    /// </summary>
    public static readonly Snapshot ForModifierSets = Snapshot with
    {
        Codes = Dataset("hcpcs", new CodeSet([Code(Cane, pricing: "32"), Code(Grip, pricing: "32"), Code(Paired, pricing: "32")], Modifiers.Concat(["KE", "KF", "UE"]).Select(m => Code(m))), Always),
        Equipment = Dataset("dmepos", new EquipmentRelease(
            new EquipmentRates(new Dictionary<string, FrozenDictionary<string, EquipmentPrices>>
            {
                [Grip] = Sets(("NU", 10), ("RR", 1), ("UE", 8), ("KE NU", 9), ("KE RR", 0.9m), ("KE UE", 7)),
                [Paired] = Sets(("KF NU", 300), ("KF RR", 30), ("KF UE", 200)),
            }.ToFrozenDictionary()),
            new EquipmentAreas([], [])), Always),
    };

    private static FrozenDictionary<string, EquipmentPrices> Sets(params (string Modifiers, decimal Fee)[] sets) =>
        sets.ToFrozenDictionary(s => s.Modifiers, s => new EquipmentPrices
        {
            Category = "IN",
            States = new Dictionary<string, EquipmentPrice> { [State] = new(State, s.Fee, null, false, Row("rate_dme", 9)) }.ToFrozenDictionary(),
            Areas = FrozenDictionary<string, EquipmentPrice>.Empty,
        });

    /// <summary>A made-up taxonomy code that CMS's crosswalk would list for a nurse practitioner (specialty 50).</summary>
    public const string NurseTaxonomy = "SYN-NP-1";

    /// <summary>A made-up taxonomy code listed for two physician specialties, one written without its leading zero.</summary>
    public const string PhysicianTaxonomy = "SYN-MD-1";

    /// <summary>A made-up taxonomy code listed for a psychologist billing independently (62) and a clinical psychologist (68).</summary>
    public const string PsychologistTaxonomy = "SYN-PSY-1";

    // A made-up CBSA and county, built at run time.
    private static readonly string Area = new('7', 5);
    private static readonly string County = 1001.ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>
    /// <see cref="ForInpatientOnly"/> where <see cref="Visit"/> also has a physician fee schedule row, so an 837I line for it
    /// takes a ZIP code, and where every ZIP code of the synthetic 837 files lies in one made-up CBSA (ADR 0041); on
    /// bundle 4, which jobs can pin.
    /// </summary>
    public static readonly Snapshot ForZipAreas = ForInpatientOnly with
    {
        Bundle = 4,
        Physician = Dataset("physician-fee-schedule", new PhysicianRelease(
            [(Visit, "", new PhysicianRate
            {
                Status = "A", Work = 1, PeNonfacility = 1, NonfacilityNa = false, PeFacility = 1, FacilityNa = false, Malpractice = 0, Pctc = "0",
                GlobalDays = "XXX", MultipleProcedure = "0", Bilateral = "0", Assistant = "0", CoSurgeons = "0", Team = "0", ImagingFamily = "99",
                ConversionFactor = 30, Opps = new OppsValues(0, 0, 0), Row = Row("rate_pfs", 1),
            })],
            [],
            [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]), Always),
        AscWageIndex = Dataset("asc-wage-index", new AscWageIndexRelease(
            new Dictionary<string, AscWageIndex> { [Area] = new(Area, "Synthetic Urban", 1.1m, Row("asc_wage_index", 1)) }.ToFrozenDictionary(),
            new Dictionary<string, CountyArea> { [County] = new(County, "SOMEWHERE", State, Area, Row("asc_county_cbsa", 1)) }.ToFrozenDictionary()), Always),
        ZipCounties = Dataset("zcta-county", new[] { Zip, 21.ToString("D5", CultureInfo.InvariantCulture), 22.ToString("D5", CultureInfo.InvariantCulture) }
            .ToFrozenDictionary(z => z, z => (IReadOnlyList<ZctaCounty>)[new ZctaCounty(County, Row("zcta_county", 1))]), Always),
    };

    /// <summary><see cref="ForZipAreas"/> where a surgery center is paid for <see cref="Visit"/>, half of it by the area's wages (synthetic).</summary>
    public static readonly Snapshot ForSurgeryCenters = ForZipAreas with
    {
        Asc = Dataset("asc", new AscRelease(new Dictionary<string, AscRate> { [Visit] = new(true, "G2", "none", 1000, true, null, Row("rate_asc_surgical", 1)) }.ToFrozenDictionary()), Always),
        Policy = new Policy([.. ForZipAreas.Policy.Parameters, new("asc-conversion-factor", Always.From, Always.Until, null, 50, Source), new("asc-conversion-factor-reduced", Always.From, Always.Until, null, 49, Source), new("asc-labor-share", Always.From, Always.Until, null, 0.5m, Source), new("asc-multiple-procedure", Always.From, Always.Until, null, 0.5m, Source)]),
    };

    /// <summary>The rates of <see cref="ForSurgeryCenters"/>, with <see cref="Packaged"/> packaged, indicator N1 (synthetic).</summary>
    public static Dataset<AscRelease> SurgeryCenterRates() => Dataset("asc", new AscRelease(new Dictionary<string, AscRate>
    {
        [Packaged] = new(false, "N1", "none", null, false, null, Row("rate_asc_ancillary", 1)),
        [Visit] = new(true, "G2", "none", 1000, true, null, Row("rate_asc_surgical", 1)),
    }.ToFrozenDictionary()), Always);

    /// <summary>A therapy service the OPPS leaves to the physician fee schedule, status indicator A (synthetic).</summary>
    public const string Therapy = "G0283";

    /// <summary>A test with both components, which the OPPS leaves to the physician fee schedule, status indicator A (synthetic).</summary>
    public const string Mammogram = "G0279";

    // The row of the professional component has a modifier the CPT license covers, so a made-up one stands for it.
    private const string Reading = "0" + "Y";

    /// <summary>
    /// <see cref="ForInpatientOnly"/> where the hospital and the clinician are each paid (PS-04): <see cref="Visit"/> is
    /// $100.00 to the hospital and $60.00 to the clinician, <see cref="Therapy"/> is $30.00 to the hospital, and of
    /// <see cref="Mammogram"/>'s $150.00 the hospital is paid $90.00 for the test and the clinician $60.00 for reading it.
    /// </summary>
    public static readonly Snapshot ForPayees = ForInpatientOnly with
    {
        Bundle = 4,
        Codes = Dataset("hcpcs", new CodeSet([Code(Visit), Code(OutpatientDrug), Code(Therapy), Code(Mammogram)], Modifiers.Select(m => Code(m))), Always),
        Opps = Dataset("opps", new OppsRelease(new Dictionary<string, OppsRate>
        {
            [OutpatientDrug] = new("G", "9002", 50, null, 10, null, Row("rate_opps", 3)),
            [Mammogram] = new("A", null, null, null, null, null, Row("rate_opps", 4)),
            [Therapy] = new("A", null, null, null, null, null, Row("rate_opps", 2)),
            [Visit] = new("V", "5012", 100, null, 20, null, Row("rate_opps", 1)),
        }.ToFrozenDictionary()), Always),
        Physician = Dataset("physician-fee-schedule", new PhysicianRelease(
            [(Visit, "", Work(2)), (Therapy, "", Work(1)), (Mammogram, "", Work(5, "1")), (Mammogram, "TC", Work(3, "1")), (Mammogram, Reading, Work(2, "1"))],
            [],
            [("0", "0", new Gpci(1, 1, 1, Row("gpci", 1)))]), Always),
    };

    /// <summary><see cref="Snapshot"/> with the modifiers that say Medicare is expected to deny a line, and that the service is not covered.</summary>
    public static readonly Snapshot ForDenialNotices = Snapshot with
    {
        Codes = Dataset("hcpcs", new CodeSet([Code(Cane, pricing: "32")], Modifiers.Concat(["GA", "GY"]).Select(m => Code(m))), Always),
    };

    /// <summary><see cref="ForPayees"/> where the clinician's claim takes one unit of <see cref="Visit"/> a line, and the hospital's any number.</summary>
    public static readonly Snapshot ForPayeesWithLimit = ForPayees with
    {
        PractitionerUnitLimits = Dataset("ncci-mue-practitioner", new UnitLimits(new Dictionary<string, UnitLimit> { [Visit] = new(1, 1, "Synthetic rationale", Row("edit_mue", 1)) }.ToFrozenDictionary(), false), Always),
    };

    /// <summary>
    /// <see cref="ForPayees"/> with the equipment, which its supplier bills on a claim of its own, and <see cref="Packaged"/>.
    /// </summary>
    public static readonly Snapshot ForThreePayees = ForPayees with
    {
        Codes = Dataset("hcpcs", new CodeSet([Code(Visit), Code(Cane), Code(Unpriced), Code(Packaged)], Modifiers.Select(m => Code(m))), Always),
        Opps = Dataset("opps", new OppsRelease(new Dictionary<string, OppsRate>
        {
            [Cane] = new("Y", null, null, null, null, null, Row("rate_opps", 5)),
            [Packaged] = new("N", null, null, null, null, null, Row("rate_opps", 6)),
            [Visit] = new("V", "5012", 100, null, 20, null, Row("rate_opps", 1)),
        }.ToFrozenDictionary()), Always),
    };

    // A made-up service of so many relative value units of work, at $30.00 each.
    private static PhysicianRate Work(decimal units, string components = "0") => new()
    {
        Status = "A",
        Work = units,
        PeNonfacility = 0,
        NonfacilityNa = false,
        PeFacility = 0,
        FacilityNa = false,
        Malpractice = 0,
        Pctc = components,
        GlobalDays = "XXX",
        MultipleProcedure = "0",
        Bilateral = "0",
        Assistant = "0",
        CoSurgeons = "0",
        Team = "0",
        ImagingFamily = "99",
        ConversionFactor = 30,
        Opps = new OppsValues(0, 0, 0),
        Row = Row("rate_pfs", 1),
    };

    /// <summary>A device whose OPPS payment is packaged, status indicator N: a known $0 Medicare payment (synthetic).</summary>
    public const string Packaged = "C1889";

    /// <summary>
    /// <see cref="ForInpatientOnly"/> with <see cref="Packaged"/> in the OPPS, for payment reconciliation's known $0 line
    /// (RCN-02); on bundle 4, which jobs can pin.
    /// </summary>
    public static readonly Snapshot ForReconciliation = ForInpatientOnly with
    {
        Bundle = 4,
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Visit), Code(InpatientOnly), Code(OutpatientDrug), Code(Packaged)],
            Modifiers.Select(m => Code(m))), Always),
        Opps = Dataset("opps", new OppsRelease(new Dictionary<string, OppsRate>
        {
            [InpatientOnly] = new("C", null, null, null, null, null, Row("rate_opps", 2)),
            [OutpatientDrug] = new("G", "9002", 50, null, 10, null, Row("rate_opps", 3)),
            [Packaged] = new("N", null, null, null, null, null, Row("rate_opps", 4)),
            [Visit] = new("V", "5012", 100, null, 20, null, Row("rate_opps", 1)),
        }.ToFrozenDictionary()), Always),
    };

    /// <summary>
    /// A practitioner service under the physician fee schedule: 1 work and 1 practice expense relative value unit outside
    /// a facility, indices of 1 in state XX's locality, so 2 x $30.00 = $60.00, or 2 x $31.00 = $62.00 for a qualifying
    /// APM participant (synthetic).
    /// </summary>
    public const string PhysicianService = "G0245";

    /// <summary><see cref="Snapshot"/> with <see cref="PhysicianService"/> in the physician fee schedule (ADJ-10).</summary>
    public static readonly Snapshot ForQualifyingStatus = Snapshot with
    {
        Bundle = 4,
        Policy = new Policy([.. Snapshot.Policy.Parameters, .. Policy.BuiltIn.Parameters.Where(p => p.Name is Policy.CriticalAccessShare or "pfs-practitioner-npp")]),
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Visit), Code(PhysicianService, pricing: "11")],
            Modifiers.Select(m => Code(m))), Always),
        Physician = Dataset("physician-fee-schedule", new PhysicianRelease(
            [(PhysicianService, string.Empty, new PhysicianRate
            {
                Status = "A", Work = 1, PeNonfacility = 1, NonfacilityNa = false, PeFacility = 0.5m, FacilityNa = false, Malpractice = 0, Pctc = "0", GlobalDays = "XXX",
                MultipleProcedure = "0", Bilateral = "0", Assistant = "9", CoSurgeons = "9", Team = "9", ImagingFamily = "99", ConversionFactor = 30,
                Opps = new OppsValues(0, 0, 0), Row = Row("rate_pfs", 1),
            })],
            [(PhysicianService, string.Empty, new QpRate(31, new OppsValues(0, 0, 0), Row("rate_pfs_qp", 1)))],
            [("0", "0", new Gpci(1, 1, 1, Row("pfs_gpci", 1)))]), Always),
    };

    /// <summary>
    /// <see cref="ForQualifyingStatus"/> with a year before it that has one rate for every clinician: 2 x $29.00 = $58.00 to
    /// the end of 2025, then $60.00, or $62.00 for a qualifying APM participant (synthetic).
    /// </summary>
    public static readonly Snapshot AcrossTheFirstQualifyingYear = ForQualifyingStatus with
    {
        Physician = new("physician-fee-schedule", "Synthetic physician data",
        [
            new(new Guid("00000000-0000-7000-8000-0000000000a1"), "Synthetic 2025", [Span("2025-01-01", "2026-01-01")], new PhysicianRelease(
                [(PhysicianService, string.Empty, new PhysicianRate
                {
                    Status = "A", Work = 1, PeNonfacility = 1, NonfacilityNa = false, PeFacility = 0.5m, FacilityNa = false, Malpractice = 0, Pctc = "0", GlobalDays = "XXX",
                    MultipleProcedure = "0", Bilateral = "0", Assistant = "9", CoSurgeons = "9", Team = "9", ImagingFamily = "99", ConversionFactor = 29,
                    Opps = new OppsValues(0, 0, 0), Row = Row("rate_pfs", 1),
                })],
                [],
                [("0", "0", new Gpci(1, 1, 1, Row("pfs_gpci", 1)))])),
            new(new Guid("00000000-0000-7000-8000-0000000000a2"), "Synthetic 2026", [Span("2026-01-01", "2028-01-01")], ForQualifyingStatus.Physician.Releases[0].Data),
        ]),
    };

    /// <summary><see cref="ForQualifyingStatus"/> where a line of more than 5 units of its service is denied.</summary>
    public static readonly Snapshot ForQualifyingStatusWithLimit = ForQualifyingStatus with
    {
        PractitionerUnitLimits = Dataset("ncci-mue-practitioner", new UnitLimits(new Dictionary<string, UnitLimit> { [PhysicianService] = new(5, 1, "Synthetic rationale", Row("edit_mue", 1)) }.ToFrozenDictionary(), false), Always),
    };

    /// <summary>
    /// A Level II code listed with anesthesia base units (synthetic assignment: every real anesthesia code is Level I):
    /// 5 base units at a conversion factor of $20.00.
    /// </summary>
    public const string Timed = "G0500";

    /// <summary>
    /// The sedation code <see cref="Timed"/> under the physician fee schedule, $60.00 (synthetic), with the share a patient
    /// pays for a screening that became diagnostic (modifier PT), as data/rules/policy.json states it.
    /// </summary>
    public static readonly Snapshot ForScreening = ForQualifyingStatus with
    {
        Policy = new Policy([.. ForQualifyingStatus.Policy.Parameters, .. Policy.BuiltIn.Parameters.Where(p => p.Name == "screening-became-diagnostic")]),
        Codes = Dataset("hcpcs", new CodeSet([Code(Timed, pricing: "11")], [Code("PT")]), Always),
        Physician = Dataset("physician-fee-schedule", new PhysicianRelease([(Timed, string.Empty, Work(2))], [], [("0", "0", new Gpci(1, 1, 1, Row("pfs_gpci", 1)))]), Always),
    };

    /// <summary><see cref="Snapshot"/> with <see cref="Timed"/> as an anesthesia code; on bundle 4, which jobs can pin.</summary>
    public static readonly Snapshot ForAnesthesia = Snapshot with
    {
        Bundle = 4,
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Visit), Code(Timed)],
            Modifiers.Append("AA").Select(m => Code(m))), Always),
        Anesthesia = Dataset("anesthesia", new AnesthesiaFactors([("0", "0", new AnesthesiaFactor(20, null, Row("anesthesia_conversion", 1)))]), Always),
        BaseUnits = Dataset("anesthesia-base-units", new BaseUnits([(Timed, 5m, Row("anesthesia_base_units", 1))]), Always),
        Policy = new Policy([.. Snapshot.Policy.Parameters, .. Policy.BuiltIn.Parameters.Where(p => p.Name.StartsWith("anesthesia-", StringComparison.Ordinal))]),
    };

    /// <summary>A hospital bed, rented under the capped rental rules: $50.00 a month in state XX (synthetic).</summary>
    public const string Bed = "E0260";

    /// <summary>A made-up state where the cane has a rural amount, so its state alone does not price it.</summary>
    public const string RuralState = "YY";

    /// <summary>A made-up ZIP code in <see cref="RuralState"/>.</summary>
    public static readonly string RuralStateZip = 11.ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>A nerve stimulator with a monthly rent, which Medicare pays for two months.</summary>
    public const string Stimulator = "E0720";

    /// <summary>
    /// <see cref="WithAmbulance"/> with what review asks for: a capped rental, a stimulator's rent, the shared-trip and first-month modifiers,
    /// and a cane with a rural amount in <see cref="RuralState"/> (all synthetic).
    /// </summary>
    public static readonly Snapshot ForReview = WithAmbulance with
    {
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Ambulance), Code(Bed, pricing: "36"), Code(Stimulator, pricing: "32")],
            Modifiers.Concat(["GM", "KH", "KI"]).Select(m => Code(m))), Always),
        Equipment = Dataset("dmepos", Equipment(100, rural: true), Span("2026-01-01", "2026-07-01")),
        Places = Dataset(
            "zip-locality",
            new Places([(Zip, new Place(State, "0", "0", string.Empty), false, Row("zip_locality", 1)), (RuralStateZip, new Place(RuralState, "0", "0", string.Empty), false, Row("zip_locality", 2))], []),
            Always),
    };

    /// <summary>A nutrition pump: $100.00 a month in state XX (synthetic).</summary>
    public const string Pump = "B9002";

    /// <summary>The travel allowance by the mile for collecting a laboratory specimen.</summary>
    public const string Travel = "P9603";

    /// <summary><see cref="Snapshot"/> with a nutrition pump's rent and Medicare's rate per mile for a laboratory's trip.</summary>
    public static readonly Snapshot ForNutritionAndTravel = Snapshot with
    {
        Policy = Policy.BuiltIn,
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Pump, pricing: "39"), Code(Travel, pricing: "22")],
            Modifiers.Select(m => Code(m))), Always),
        Equipment = Dataset("dmepos", Equipment(100, nutrition: true), Span("2026-01-01", "2026-07-01")),
        Lab = Dataset("clinical-lab", new LabRelease(FrozenDictionary<(string, string), LabRate>.Empty), Always),
    };

    /// <summary>A made-up ZIP code in <see cref="RuralState"/> that the equipment data lists as rural.</summary>
    public static readonly string RuralZip = 12.ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>A made-up ZIP code in state XX, in payment locality 0 to June 30, 2026 and locality 1 after.</summary>
    public static readonly string PickupZip = 31.ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>
    /// <see cref="ForReview"/> with where 837P claims are located (ADR 0027): a rural ZIP code in <see cref="RuralState"/>,
    /// where the cane costs $110.00 (synthetic), and a ZIP code CMS's ZIP code file moves to another locality on July 1,
    /// 2026, where the ambulance base rate is $500.00 instead of $400.00 (synthetic).
    /// </summary>
    public static readonly Snapshot ForLocations = ForReview with
    {
        Equipment = Dataset("dmepos", Equipment(100, rural: true, ruralZips: [RuralZip]), Span("2026-01-01", "2026-07-01")),
        Ambulance = Dataset("ambulance", new AmbulanceRates([
            ("0", "0", Ambulance, new AmbulanceRate(400, 400, 400, null, Row("rate_ambulance", 1))),
            ("0", "1", Ambulance, new AmbulanceRate(500, 500, 500, null, Row("rate_ambulance", 2)))]), Always),
        Places = new("zip-locality", "Synthetic zip-locality data", [
            new(Guid.Empty, "Synthetic ZIP codes January 2026", [Span("2025-01-01", "2026-07-01")], ZipCodes(pickupLocality: "0")),
            new(new Guid("00000000-0000-7000-8000-000000000033"), "Synthetic ZIP codes July 2026", [Span("2026-07-01", "2028-01-01")], ZipCodes(pickupLocality: "1"))]),
    };

    /// <summary>The cane's medically unlikely edit: at most 10 units on a line (synthetic).</summary>
    public static UnitLimit CaneLimit => new(10, 1, "Synthetic rationale", Row("edit_mue", 1));

    /// <summary>
    /// <see cref="Snapshot"/> with the cane's medically unlikely edit per date of service: at most 3 units a day, MUE
    /// adjudication indicator 2 (synthetic), to link claims (EDI-14).
    /// </summary>
    /// <remarks>Bundle 4, one the job tests' database holds: a job keeps the bundle it is priced with.</remarks>
    public static readonly Snapshot ForLinkedClaims = Snapshot with
    {
        Bundle = 4,
        SupplierUnitLimits = Dataset("ncci-mue-dme-supplier", new UnitLimits(new Dictionary<string, UnitLimit> { [Cane] = new(3, 2, "Synthetic rationale", Row("edit_mue", 1)) }.ToFrozenDictionary(), false), Always),
    };

    /// <summary>
    /// <see cref="Snapshot"/> with every fee schedule that lists Level I codes loaded, none of them listing any, except
    /// the drug file, which also lists <paramref name="code"/> at <paramref name="limit"/> a unit (synthetic).
    /// </summary>
    public static Snapshot WithDrugCode(string code, decimal limit = 5) => Snapshot with
    {
        Physician = Dataset("physician-fee-schedule", new PhysicianRelease([], [], []), Always),
        Lab = Dataset("clinical-lab", new LabRelease(FrozenDictionary<(string, string), LabRate>.Empty), Always),
        BaseUnits = Dataset("anesthesia-base-units", new BaseUnits([]), Always),
        Drugs = Dataset(
            "part-b-drugs",
            new DrugRelease(new Dictionary<string, DrugLimit> { [Drug] = new(null, 10, 0.2m, Row("rate_drug", 1)), [code] = new(null, limit, 0.2m, Row("rate_drug", 2)) }.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty),
            Span("2026-01-01", "2026-10-01")),
    };

    /// <summary>
    /// <see cref="Snapshot"/> with CPT content enabled on the instance, and the drug listed as an add-on code whose
    /// primary codes are the cane and <paramref name="levelOne"/> (synthetic).
    /// </summary>
    public static Snapshot WithAddOnPrimaries(string levelOne) => Snapshot with
    {
        CptContent = true,
        AddOnEdits = Dataset(
            "ncci-add-on",
            new AddOnEdits(new Dictionary<string, AddOnEdit[]>
            {
                [Drug] = [new(1, Cane, On("2026-01-01"), null, Row("edit_add_on", 1)), new(1, levelOne, On("2026-01-01"), null, Row("edit_add_on", 2))],
            }.ToFrozenDictionary(), false),
            Always),
    };

    /// <summary><see cref="Snapshot"/> without the equipment suppliers' medically unlikely edits, which then cannot be evaluated.</summary>
    public static readonly Snapshot WithoutUnitLimits = Snapshot with { Bundle = 5, SupplierUnitLimits = new("ncci-mue-dme-supplier", "Synthetic ncci-mue-dme-supplier data", []) };

    public static DateOnly On(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateRange Span(string from, string until) => new(On(from), On(until));

    private static Snapshot World(string drugsUntil, string equipmentUntil = "2026-07-01") => new()
    {
        Bundle = 1,
        // An Admin confirmed the NUCC notice, so bulk jobs read the crosswalk below (ADR 0047).
        TaxonomyContent = true,
        Codes = Dataset("hcpcs", new CodeSet(
            [Code(Drug, pricing: "51", added: "2026-07-01", coverage: DrugCoverage), Code(Cane, pricing: "32"), Code(Unpriced, pricing: "32", coverage: NotCoveredLabel), Code(Visit)],
            Modifiers.Select(m => Code(m))), Always),
        Places = Dataset("zip-locality", new Places([(Zip, new Place(State, "0", "0", string.Empty), false, Row("zip_locality", 1))], []), Always),
        Drugs = Dataset(
            "part-b-drugs",
            new DrugRelease(new Dictionary<string, DrugLimit> { [Drug] = new(null, 10, 0.2m, Row("rate_drug", 1)) }.ToFrozenDictionary(), FrozenDictionary<string, FileRow>.Empty),
            Span("2026-01-01", drugsUntil)),
        Equipment = Dataset("dmepos", Equipment(100), Span("2026-01-01", equipmentUntil)),
        HospitalPairs = Dataset("ncci-ptp-outpatient-hospital", new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", "edit_ptp.txt"), [], false), Always),
        HospitalUnitLimits = Dataset("ncci-mue-outpatient-hospital", new UnitLimits(FrozenDictionary<string, UnitLimit>.Empty, false), Always),
        PractitionerPairs = Dataset("ncci-ptp-practitioner", new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", "edit_ptp.txt"), [], false), Always),
        PractitionerUnitLimits = Dataset("ncci-mue-practitioner", new UnitLimits(FrozenDictionary<string, UnitLimit>.Empty, false), Always),
        SupplierUnitLimits = Dataset("ncci-mue-dme-supplier", new UnitLimits(new Dictionary<string, UnitLimit> { [Cane] = CaneLimit }.ToFrozenDictionary(), false), Always),
        AddOnEdits = Dataset("ncci-add-on", new AddOnEdits(FrozenDictionary<string, AddOnEdit[]>.Empty, false), Always),
        Opps = Dataset("opps", new OppsRelease(new Dictionary<string, OppsRate> { [Visit] = new("V", "5012", 100, null, 20, null, Row("rate_opps", 1)) }.ToFrozenDictionary()), Always),
        OppsApc = Dataset("opps-apc", new Dictionary<string, OppsApc> { ["5012"] = new("5012", "Synthetic Clinic Visits", "V", 100, null, 20, null, Row("opps_apc", 1)) }.ToFrozenDictionary(), Always),
        OppsRule = Dataset("opps-rule", new OppsRule(FrozenDictionary<string, OppsRank>.Empty, FrozenDictionary<(string, string), OppsComplexity>.Empty, FrozenDictionary<string, OppsComposite>.Empty, FrozenDictionary<string, FileRow>.Empty), Always),
        OppsHospitals = Dataset("opps-hospitals", new OppsHospital[]
        {
            new(GeneralCcn, "SYNTHETIC GENERAL HOSPITAL", new('9', 5), false, 1, false, Row("opps_hospital", 1)),
            new("SYN002", "SYNTHETIC VALLEY MEDICAL CENTER", "99", true, 0.9m, false, Row("opps_hospital", 2)),
        }.ToFrozenDictionary(h => h.Ccn), Always),
        OppsProviders = Dataset("opsf", new OppsProvider[]
        {
            new(GeneralCcn, GeneralNpi, On("2020-01-01"), null, "00", "1", Row("opps_provider", 1)),
            new(ChildrensCcn, null, On("2020-01-01"), null, "05", "1", Row("opps_provider", 2)) { CbsaActual = new('9', 5), StateCode = "01" },
            new(UnnamedCcn, UnnamedNpi, On("2020-01-01"), null, "00", "1", Row("opps_provider", 3)) { CbsaActual = new('9', 5), StateCode = "01" },
        }.ToFrozenDictionary(p => p.Ccn), Always),
        IppsWageIndex = Dataset("ipps-wage-index", new IppsWageIndexRelease(
            new Dictionary<(string, string), IppsWageIndex> { [(new('9', 5), "01")] = new(new('9', 5), "01", 1.2m, 1.2m, null, Row("ipps_wage_index", 1)) }.ToFrozenDictionary(),
            FrozenDictionary<string, IppsOutmigration>.Empty), Always),
        HospitalEnrollments = Dataset("hospital-enrollments", new Dictionary<string, HospitalEnrollment>
        {
            [ChildrensCcn] = new(ChildrensCcn, "MADEUP CHILDRENS HOSPITAL CORPORATION", "MADEUP CHILDRENS HOSPITAL", "00-09", "AL", Row("hospital_enrollment", 1)),
        }.ToFrozenDictionary(), Always),
        // Made-up taxonomy codes, in a shape no real code has, as CMS's crosswalk would list them (EDI-01).
        ProviderTaxonomies = Dataset("provider-taxonomy", new Dictionary<string, IReadOnlyList<ProviderTaxonomy>>
        {
            [NurseTaxonomy] = [new("50", "Nurse Practitioner", Row("provider_taxonomy", 1))],
            [PhysicianTaxonomy] = [new("11", "Physician/Internal Medicine", Row("provider_taxonomy", 2)), new("1", "Physician/Internal Medicine", Row("provider_taxonomy", 3))],
            [PsychologistTaxonomy] = [new("62", "Psychologist, Clinical", Row("provider_taxonomy", 4)), new("68[2]", "Psychologist, Clinical", Row("provider_taxonomy", 5))],
        }.ToFrozenDictionary(), Always),
        Policy = new Policy([.. new[]
            {
                // The share nurse practitioners are paid, as data/rules/policy.json states it from chapter 12 of the
                // Claims Processing Manual.
                ("pfs-practitioner-npp", 0.85m),
                (Policy.Coinsurance, 0.2m), (Policy.Deductible, 100m), (Policy.Sequestration, 0.02m), ("opps-copayment-cap", 1736m), ("opps-labor-share", 0.6m),
                ("opps-multiple-procedure", 0.5m), ("opps-remedy-offset", 0.9951m), ("opps-reporting-ratio", 0.9805m), ("opps-rural-adjustment", 1.071m),
            }
            .Select(p => new PolicyParameter(p.Item1, Always.From, Always.Until, null, p.Item2, Source))]),
    };

    private static Places ZipCodes(string pickupLocality) => new(
        [
            (Zip, new Place(State, "0", "0", string.Empty), false, Row("zip_locality", 1)),
            (RuralStateZip, new Place(RuralState, "0", "0", string.Empty), false, Row("zip_locality", 2)),
            (RuralZip, new Place(RuralState, "0", "0", string.Empty), false, Row("zip_locality", 3)),
            (PickupZip, new Place(State, "0", pickupLocality, string.Empty), false, Row("zip_locality", 4)),
        ],
        []);

    private static EquipmentRelease Equipment(decimal cane, bool rural = false, string[]? ruralZips = null, bool nutrition = false) =>
            new EquipmentRelease(
                new EquipmentRates(new Dictionary<string, FrozenDictionary<string, EquipmentPrices>>
                {
                    [Cane] = new Dictionary<string, EquipmentPrices>
                    {
                        [EquipmentRates.Key(EquipmentRates.Split("NU"))] = new()
                        {
                            Category = "IN",
                            States = new EquipmentPrice[] { new(State, cane, null, false, Row("rate_dme", 1)), new(RuralState, cane, cane + 10, false, Row("rate_dme", 2)) }
                                .Where(p => rural || p.Area == State).ToFrozenDictionary(p => p.Area),
                            Areas = FrozenDictionary<string, EquipmentPrice>.Empty,
                        },
                    }.ToFrozenDictionary(),
                    [Bed] = new Dictionary<string, EquipmentPrices>
                    {
                        [EquipmentRates.Key(EquipmentRates.Split("RR"))] = new()
                        {
                            Category = "CR",
                            States = new Dictionary<string, EquipmentPrice> { [State] = new(State, 50, null, false, Row("rate_dme", 3)) }.ToFrozenDictionary(),
                            Areas = FrozenDictionary<string, EquipmentPrice>.Empty,
                        },
                    }.ToFrozenDictionary(),
                    [Stimulator] = new Dictionary<string, EquipmentPrices>
                    {
                        [EquipmentRates.Key(EquipmentRates.Split("RR"))] = new()
                        {
                            Category = "TE",
                            States = new Dictionary<string, EquipmentPrice> { [State] = new(State, 30, null, false, Row("rate_dme", 4)) }.ToFrozenDictionary(),
                            Areas = FrozenDictionary<string, EquipmentPrice>.Empty,
                        },
                    }.ToFrozenDictionary(),
                    [Pump] = new Dictionary<string, EquipmentPrices>
                    {
                        [EquipmentRates.Key(EquipmentRates.Split("RR"))] = new()
                        {
                            Category = EquipmentPrices.Nutrition,
                            States = new Dictionary<string, EquipmentPrice> { [State] = new(State, 100, null, false, Row("rate_dme_nutrition", 1)) }.ToFrozenDictionary(),
                            Areas = FrozenDictionary<string, EquipmentPrice>.Empty,
                        },
                    }.ToFrozenDictionary(),
                }.Where(i => nutrition || i.Key != Pump).ToFrozenDictionary()),
                new EquipmentAreas([.. (ruralZips ?? []).Select((z, i) => (z, Row("dmepos_rural_zip", i + 1)))], []));

    // The provider number check digit is the Luhn digit of the number with the prefix 80840.
    internal static string FailingNpi(string nine)
    {
        var digits = ("80840" + nine).Select(c => c - '0').Reverse().ToList();
        var sum = digits.Select((n, i) => i % 2 == 0 ? (n * 2 > 9 ? (n * 2) - 9 : n * 2) : n).Sum();
        var check = (10 - (sum % 10)) % 10;
        return nine + ((check + 1) % 10).ToString(CultureInfo.InvariantCulture);
    }

    private static Dataset<T> Dataset<T>(string id, T data, DateRange serves) => new(id, $"Synthetic {id} data", [new(Guid.Empty, "Synthetic release", [serves], data)]);

    private static CodeEntry Code(string code, string? pricing = null, string? added = null, string? coverage = null) => new()
    {
        Code = code,
        Pricing = pricing,
        Coverage = coverage,
        Added = added is null ? DateOnly.MinValue : On(added),
        Row = Row("hcpcs_code", 1),
    };

    private static FileRow Row(string table, int number) => new(new SourceFile(Guid.Empty, table, $"{table}.txt"), number);

    /// <summary>A second physician service, paid with the first only where a modifier bypasses a coding edit.</summary>
    public const string SecondService = "G0109";

    /// <summary>Two physician services of a procedure-to-procedure edit that a modifier bypasses.</summary>
    public static Snapshot WithPair() => WithPair("0");

    /// <summary>The same services with CMS's bilateral surgery indicator: 1 where the amount is for one side, 2 where it is for both.</summary>
    public static Snapshot Sided(string indicator) => WithPair(indicator) with
    {
        Policy = new Policy([.. ForQualifyingStatus.Policy.Parameters, .. Policy.BuiltIn.Parameters.Where(p => p.Name is "pfs-bilateral")]),
    };

    private static Snapshot WithPair(string bilateral)
    {
        var row = new FileRow(new SourceFile(Guid.Empty, "hcpcs_code", "hcpcs_code.txt"), 1);
        CodeEntry Code(string code, string? pricing = null) => new() { Code = code, Pricing = pricing, Added = DateOnly.MinValue, Row = row };
        var rate = new PhysicianRate
        {
            Status = "A",
            Work = 1,
            PeNonfacility = 1,
            NonfacilityNa = false,
            PeFacility = 0.5m,
            FacilityNa = false,
            Malpractice = 0,
            Pctc = "0",
            GlobalDays = "XXX",
            MultipleProcedure = "0",
            Bilateral = bilateral,
            Assistant = "9",
            CoSurgeons = "9",
            Team = "9",
            ImagingFamily = "99",
            ConversionFactor = 30,
            Opps = new OppsValues(0, 0, 0),
            Row = new FileRow(new SourceFile(Guid.Empty, "rate_pfs", "rate_pfs.txt"), 1),
        };
        var always = ForQualifyingStatus.Codes.Releases[0].Serves[0];
        return ForQualifyingStatus with
        {
            Codes = new("hcpcs", "Synthetic hcpcs data", [new(Guid.Empty, "Synthetic release", [always], new CodeSet(
                [Code(PhysicianService, "11"), Code(SecondService, "11")], [Code("XU")]))]),
            Physician = new("physician-fee-schedule", "Synthetic physician data", [new(Guid.Empty, "Synthetic release", [always], new PhysicianRelease(
                [(PhysicianService, string.Empty, rate), (SecondService, string.Empty, rate)],
                [],
                [("0", "0", new Gpci(1, 1, 1, new FileRow(new SourceFile(Guid.Empty, "pfs_gpci", "pfs_gpci.txt"), 1)))]))]),
            PractitionerPairs = new("ncci-ptp-practitioner", "Synthetic ncci-ptp-practitioner data", [new(Guid.Empty, "Synthetic release", [always],
                new PairEdits(new SourceFile(Guid.Empty, "edit_ptp", "edit_ptp.txt"), [(PhysicianService, SecondService, On("2026-01-01"), null, '1', "Synthetic rationale", 1)], false))]),
        };
    }
}
