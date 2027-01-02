using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <param name="Dataset">The dataset it is a release of.</param>
/// <param name="Dates">The dates of service it is for.</param>
public sealed record LeftOutRelease(string Dataset, string Name, DateOnly FirstObserved, DateRange Dates)
{
    /// <summary>Why nothing of it is used (ING-19).</summary>
    internal Reason Why(DateOnly cutoff) =>
        new(ReasonCodes.ObservedAfterCutoff, ("release", Name), ("day", Reason.Day(FirstObserved)), ("cutoff", Reason.Day(cutoff)));
}

/// <summary>Everything the engine prices with. It never changes.</summary>
public sealed record Snapshot
{
    /// <summary>The bundle it holds; null when it holds what was published by <see cref="Cutoff"/>.</summary>
    public long? Bundle { get; init; }

    /// <summary>The day by which its releases were published, when the caller set one (ING-19).</summary>
    public DateOnly? Cutoff { get; init; }

    /// <summary>The releases that may have been published by <see cref="Cutoff"/>, though nothing shows it.</summary>
    public IReadOnlyList<LeftOutRelease> LeftOut { get; init; } = [];

    /// <summary>The first day anything in it was published, when <see cref="Cutoff"/> is before that.</summary>
    public DateOnly? FirstPublished { get; init; }

    public Dataset<CodeSet> Codes { get; init; } = new("hcpcs", "HCPCS codes", []);

    public Dataset<Places> Places { get; init; } = new("zip-locality", "ZIP codes", []);

    public Dataset<AmbulanceRates> Ambulance { get; init; } = new("ambulance", "Ambulance fee schedule", []);

    public Dataset<DrugRelease> Drugs { get; init; } = new("part-b-drugs", "Part B drug payment limits", []);

    /// <summary>
    /// Influenza and COVID-19 vaccine limits for a season that starts in August, which <see cref="Drugs"/> has only from
    /// October.
    /// </summary>
    public Dataset<DrugRelease> SeasonalVaccines { get; init; } = new("seasonal-vaccines", "Seasonal vaccine payment limits", []);

    public Dataset<LabRelease> Lab { get; init; } = new("clinical-lab", "Clinical laboratory fee schedule", []);

    public Dataset<EquipmentRelease> Equipment { get; init; } = new("dmepos", "DMEPOS fee schedule", []);

    public Dataset<PhysicianRelease> Physician { get; init; } = new("physician-fee-schedule", "Physician fee schedule", []);

    /// <summary>A Medicare contractor's fees for the services it prices (PS-09), in a part for each locality.</summary>
    public Dataset<ContractorFees> ContractorFees { get; init; } = new("contractor-fees-first-coast", "First Coast contractor-priced fees", []);

    /// <summary>CMS's ASC lists and their national unadjusted rates (PS-ASC).</summary>
    public Dataset<AscRelease> Asc { get; init; } = new("asc", "ASC payment rates", []);

    /// <summary>
    /// Each final rule's own ASC lists and rates, for its calendar year. <see cref="Asc"/> has them too, for January to
    /// March, until CMS posts that quarter's (ADR 0054).
    /// </summary>
    public Dataset<AscRelease> AscRule { get; init; } = new("asc-rule", "ASC final rule payment rates", []);

    /// <summary>The cut in a procedure's payment beside a pass-through device, in a part for each quarter that adds pairs (ADR 0056).</summary>
    public Dataset<AscCodePairs> AscCodePairs { get; init; } = new("asc-code-pairs", "ASC device and procedure pairs", []);

    /// <summary>The ASC wage index by area, and each county's area, for a calendar year.</summary>
    public Dataset<AscWageIndexRelease> AscWageIndex { get; init; } = new("asc-wage-index", "ASC wage index", []);

    /// <summary>The counties each Census ZIP Code Tabulation Area lies in, by its five digits (PS-06).</summary>
    public Dataset<FrozenDictionary<string, IReadOnlyList<ZctaCounty>>> ZipCounties { get; init; } = new("zcta-county", "ZIP code areas by county", []);

    /// <summary>
    /// CMS's Medicare provider taxonomy crosswalk, by taxonomy code as written in a claim, trimmed (EDI-01): what a bulk
    /// job reads an 837P rendering provider's taxonomy as.
    /// </summary>
    public Dataset<FrozenDictionary<string, IReadOnlyList<ProviderTaxonomy>>> ProviderTaxonomies { get; init; } = new("provider-taxonomy", "Medicare provider taxonomy crosswalk", []);

    /// <summary>CMS's OPPS payment by code (addendum B), a release a quarter (PS-OPPS).</summary>
    public Dataset<OppsRelease> Opps { get; init; } = new("opps", "OPPS payment by code", []);

    /// <summary>CMS's OPPS payment groups (addendum A), a release a quarter.</summary>
    public Dataset<FrozenDictionary<string, OppsApc>> OppsApc { get; init; } = new("opps-apc", "OPPS payment by APC", []);

    /// <summary>
    /// The releases of <see cref="Opps"/> and <see cref="OppsApc"/> that are a final rule's own addenda, which price
    /// January to March until CMS posts that quarter's (ADR 0053).
    /// </summary>
    public IReadOnlySet<Guid> OppsFinalRule { get; init; } = FrozenSet<Guid>.Empty;

    /// <summary>Each OPPS final rule's addenda J, M and R, for its calendar year.</summary>
    public Dataset<OppsRule> OppsRule { get; init; } = new("opps-rule", "OPPS final rule addenda", []);

    /// <summary>Each OPPS final rule's hospitals by CCN, with the wage index it applies to each, for its calendar year.</summary>
    public Dataset<FrozenDictionary<string, OppsHospital>> OppsHospitals { get; init; } = new("opps-hospitals", "OPPS hospitals", []);

    /// <summary>
    /// Each year's wage index lists for the OPPS, by CCN: last year's, for the cap on a decrease, and the transitional
    /// exception's special ones (PS-06, ADR 0090).
    /// </summary>
    public Dataset<OppsWageIndexRelease> OppsWageIndex { get; init; } = new("opps-wage-index", "Hospital prior-year and special wage indexes", []);

    /// <summary>Hospitals' average cost of a unit of each drug, by code, from each OPPS final rule (ADR 0053).</summary>
    public Dataset<FrozenDictionary<string, IReadOnlyList<OppsDrugCost>>> OppsDrugCosts { get; init; } = new("opps-drug-costs", "Hospital outpatient drug cost statistics", []);

    /// <summary>The outpatient Provider Specific File's latest record of each provider, by CCN.</summary>
    public Dataset<FrozenDictionary<string, OppsProvider>> OppsProviders { get; init; } = new("opsf", "Outpatient Provider Specific File", []);

    /// <summary>Each inpatient final rule's wage index by CBSA and county, for the OPPS calendar year of its number (PS-06).</summary>
    public Dataset<IppsWageIndexRelease> IppsWageIndex { get; init; } = new("ipps-wage-index", "Inpatient wage index by CBSA", []);

    /// <summary>The hospitals enrolled in Medicare, by CCN, a release a month: what names the hospitals the impact file leaves out.</summary>
    public Dataset<FrozenDictionary<string, HospitalEnrollment>> HospitalEnrollments { get; init; } = new("hospital-enrollments", "Hospital enrollments", []);

    public Dataset<AnesthesiaFactors> Anesthesia { get; init; } = new("anesthesia", "Anesthesia conversion factors", []);

    public Dataset<BaseUnits> BaseUnits { get; init; } = new("anesthesia-base-units", "Anesthesia base units", []);

    /// <summary>What Medicare pays for giving an influenza, pneumococcal or hepatitis B vaccine, by locality, for a calendar year (PS-VAX).</summary>
    public Dataset<VaccineAdministrationRates> VaccineAdministration { get; init; } = new("vaccine-administration", "Vaccine administration rates", []);

    /// <summary>The same for COVID-19 vaccines, whose code is a Level I code, so it is loaded only under a license (CPT-09).</summary>
    public Dataset<VaccineAdministrationRates> CovidVaccineAdministration { get; init; } = new("covid-vaccine-administration", "COVID-19 vaccine administration rates", []);

    /// <summary>ZIP codes that earn a physician the primary care shortage area bonus, and where CMS lists them.</summary>
    public Dataset<FrozenDictionary<string, FileRow>> PrimaryCareShortage { get; init; } = new("hpsa-primary-care", "Primary care shortage area ZIP codes", []);

    /// <summary>ZIP codes that earn a psychiatrist the mental health shortage area bonus, and where CMS lists them.</summary>
    public Dataset<FrozenDictionary<string, FileRow>> MentalHealthShortage { get; init; } = new("hpsa-mental-health", "Mental health shortage area ZIP codes", []);

    /// <summary>The PTP edits for practitioners, in the parts CMS publishes each quarter in (ENG-10).</summary>
    public Dataset<PairEdits> PractitionerPairs { get; init; } = new("ncci-ptp-practitioner", "Procedure-to-procedure edits for practitioners", []);

    public Dataset<UnitLimits> PractitionerUnitLimits { get; init; } = new("ncci-mue-practitioner", "Medically unlikely edits for practitioners", []);

    /// <summary>The PTP edits for hospitals' outpatient claims, in the parts CMS publishes each quarter in (ENG-10).</summary>
    public Dataset<PairEdits> HospitalPairs { get; init; } = new("ncci-ptp-outpatient-hospital", "Procedure-to-procedure edits for outpatient hospitals", []);

    public Dataset<UnitLimits> HospitalUnitLimits { get; init; } = new("ncci-mue-outpatient-hospital", "Medically unlikely edits for outpatient hospitals", []);

    public Dataset<UnitLimits> SupplierUnitLimits { get; init; } = new("ncci-mue-dme-supplier", "Medically unlikely edits for DME suppliers", []);

    public Dataset<AddOnEdits> AddOnEdits { get; init; } = new("ncci-add-on", "Add-on code edits", []);

    /// <summary>The Integrated Outpatient Code Editor's quarterly data files, for the outpatient multiple procedure discount.</summary>
    public Dataset<CodeEditorData> CodeEditor { get; init; } = new("ioce", "Integrated Outpatient Code Editor data files", []);

    /// <summary>The yearly amounts read from the documents that set them (ADR 0078), which <see cref="Policy"/> prices with.</summary>
    public Dataset<IReadOnlyList<PolicyParameter>> LabTravelRate { get; init; } = new("lab-travel-rate", "Laboratory travel allowance rate per mile", []);

    public Dataset<IReadOnlyList<PolicyParameter>> PartBDeductible { get; init; } = new("part-b-deductible", "Medicare Part B deductible", []);

    /// <summary>The releases loaded without their Level I rows (CPT-09): what they leave out says nothing about Level I codes.</summary>
    public IReadOnlySet<Guid> WithoutLevelOne { get; init; } = FrozenSet<Guid>.Empty;

    /// <summary>The datasets whose own terms an Admin has accepted, as last read: a contractor's fees need them (CPT-12, ADR 0050).</summary>
    public IReadOnlySet<string> AcceptedTerms { get; init; } = FrozenSet<string>.Empty;

    /// <summary>The datasets with a release that waits for its license or terms to be accepted (ING-20).</summary>
    public IReadOnlySet<string> AwaitingLicense { get; init; } = FrozenSet<string>.Empty;

    /// <summary>
    /// The datasets whose files are still to be loaded for the first time, or again for the rows a license now lets in: what
    /// they would say is not known yet, so nothing says a code has no price because of them (ENG-14, ADR 0065).
    /// </summary>
    public IReadOnlySet<string> Loading { get; init; } = FrozenSet<string>.Empty;

    /// <summary>Whether this instance uses CPT content (CPT-01).</summary>
    public bool CptContent { get; init; }

    /// <summary>Whether this instance keeps dental codes, under the ADA license an Admin confirmed (CPT-11).</summary>
    public bool DentalContent { get; init; }

    /// <summary>Whether this instance uses the provider taxonomy codes, under the NUCC notice an Admin confirmed (EDI-01).</summary>
    public bool TaxonomyContent { get; init; }

    /// <summary>
    /// The modifiers an Admin confirmed for each payment rule, by role (ADR 0021): CPT content, so empty while it is
    /// not enabled. A role that is missing has not been confirmed.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> PaymentModifiers { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The roles whose modifiers an Admin confirmed otherwise than CMS's manual names them (ADR 0021).</summary>
    public IReadOnlySet<string> PaymentModifiersChanged { get; init; } = FrozenSet<string>.Empty;

    public Policy Policy { get; init; } = Policy.BuiltIn;

    /// <summary>The datasets whose latest update is held, and since when.</summary>
    public IReadOnlyDictionary<string, DateOnly> Held { get; init; } = new Dictionary<string, DateOnly>();

    /// <summary>Every dataset in the bundle, loaded or not, by property name.</summary>
    public IReadOnlyList<LoadedDataset> Datasets =>
    [
        AddOnEdits.Loaded, Ambulance.Loaded, Anesthesia.Loaded, Asc.Loaded, AscCodePairs.Loaded, AscRule.Loaded, AscWageIndex.Loaded, BaseUnits.Loaded, CodeEditor.Loaded, Codes.Loaded, ContractorFees.Loaded, CovidVaccineAdministration.Loaded,
        Drugs.Loaded, Equipment.Loaded, HospitalEnrollments.Loaded, HospitalPairs.Loaded, HospitalUnitLimits.Loaded, IppsWageIndex.Loaded, Lab.Loaded, LabTravelRate.Loaded, MentalHealthShortage.Loaded, Opps.Loaded, OppsApc.Loaded, OppsDrugCosts.Loaded, OppsHospitals.Loaded, OppsProviders.Loaded,
        OppsRule.Loaded, OppsWageIndex.Loaded, PartBDeductible.Loaded, Physician.Loaded, Places.Loaded, PractitionerPairs.Loaded, PractitionerUnitLimits.Loaded, PrimaryCareShortage.Loaded,
        ProviderTaxonomies.Loaded, SeasonalVaccines.Loaded, SupplierUnitLimits.Loaded, VaccineAdministration.Loaded, ZipCounties.Loaded,
    ];

    /// <summary>The dates of service a dataset prices; nothing for an unknown ID.</summary>
    internal IEnumerable<DateRange> Serves(string dataset) =>
        Datasets.Where(d => d.Id == dataset).SelectMany(d => d.Releases).SelectMany(r => r.Serves);

    /// <summary>The days on which something in it changes.</summary>
    internal IEnumerable<DateOnly> Changes =>
    [
        .. Datasets.SelectMany(d => d.Releases).SelectMany(r => r.Serves).SelectMany(s => new[] { s.From, s.Until }),
        .. Policy.Changes,
    ];

    /// <summary>
    /// The days from <paramref name="from"/> to <paramref name="to"/> on which an estimate of these codes and
    /// modifiers could change (EXP-07): the first day, and each day a release starts or stops pricing, a policy
    /// amount changes, one of them starts or ends, or a row for one of the codes takes effect.
    /// </summary>
    public IReadOnlyList<DateOnly> ChangesFor(IEnumerable<string> codes, IEnumerable<string> modifiers, DateOnly from, DateOnly to)
    {
        var entries = Codes.Releases.SelectMany(r => codes.Select(c => r.Data.Codes.GetValueOrDefault(c)).Concat(modifiers.Select(m => r.Data.Modifiers.GetValueOrDefault(m))));
        var own = entries.OfType<CodeEntry>().SelectMany(e => e.LastDay is { } last ? new[] { e.Added, last.AddDays(1) } : [e.Added]);
        return [.. Changes.Concat(own).Concat(RowStarts(codes)).Where(d => d > from && d <= to).Append(from).Distinct().Order()];
    }

    /// <summary>The first days of service of the rows these codes have, where a row starts within its release: a laboratory test's effective date, a seasonal vaccine's, or a pair's of a device and a procedure, with the day after its last.</summary>
    internal IEnumerable<DateOnly> RowStarts(IEnumerable<string> codes)
    {
        var wanted = codes.ToHashSet(StringComparer.Ordinal);
        return Lab.Releases.SelectMany(r => r.Data.Rates.Where(kv => wanted.Contains(kv.Key.Code)).Select(kv => kv.Value.Effective))
            .Concat(SeasonalVaccines.Releases.SelectMany(r => r.Data.Limits.Where(kv => wanted.Contains(kv.Key)).Select(kv => kv.Value.Starts(r.Serves.Min(s => s.From))).OfType<DateOnly>()))
            .Concat(AscCodePairs.Releases.SelectMany(r => r.Data.Pairs.Where(p => wanted.Contains(p.Device) || wanted.Contains(p.Procedure)).SelectMany(p => new[] { p.Effective, p.LastDay.AddDays(1) })));
    }

    /// <summary>The place a five-digit ZIP code decides on a day, or why there is none (GEO-04). Nothing nearby is used instead.</summary>
    public (Place? Place, Reason? Reason) Locate(string zip, DateOnly day) =>
        Places.On(day) is not { } places ? (null, Missing(Places, day))
        : places.Data.FindByFiveDigits(zip) is { } place ? (place, null)
        : (null, UnknownZip(zip, day));

    /// <summary>CMS's file for the day does not list the ZIP code.</summary>
    public static Reason UnknownZip(string zip, DateOnly day) => new(ReasonCodes.ZipUnknown, ("zip", zip), ("date", Reason.Day(day)), ("field", "zip"));

    /// <summary>Why a dataset does not price a day. A release left out by the cutoff is loaded, so it is not said to be missing.</summary>
    internal Reason Missing<T>(Dataset<T> dataset, DateOnly day) =>
        Cutoff is { } cutoff && LeftOut.FirstOrDefault(r => r.Dataset == dataset.Id && r.Dates.Contains(day)) is { } left ? left.Why(cutoff)
        : Loading.Contains(dataset.Id) ? StillLoading(dataset.Title)
        : Held.TryGetValue(dataset.Id, out var since) && dataset.Releases.SelectMany(r => r.Serves).All(s => s.Until <= day)
            ? new Reason(ReasonCodes.SourceHeld, ("source", dataset.Title), ("since", Reason.Day(since)))
            : new Reason(ReasonCodes.NoDataForDate, ("source", dataset.Title), ("date", Reason.Day(day)));

    internal static Reason StillLoading(string source) => new(ReasonCodes.StillLoading, ("source", source));

    /// <summary>
    /// What a person would call each dataset of a list whose files for a day are still to come. Releases load newest first,
    /// so a day already served, with the rows this instance's licenses let in, waits for none of the older ones.
    /// </summary>
    internal IReadOnlyList<string> LoadingOf(IReadOnlySet<string> datasets, DateOnly day) =>
        Loading.Overlaps(datasets)
            ? [.. Datasets.Where(d => datasets.Contains(d.Id) && Loading.Contains(d.Id)
                    && !d.Releases.Any(r => r.Serves.Any(s => s.Contains(day)) && !(CptContent && WithoutLevelOne.Contains(r.Release))))
                .Select(d => d.Title).Distinct().Order(StringComparer.Ordinal)]
            : [];
}
