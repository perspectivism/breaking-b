using System.Collections.Frozen;

namespace BreakingB.Engine;

public sealed record PricingResult
{
    /// <summary>The note every result carries (RES-05).</summary>
    public const string Note = "Original Medicare Part B estimate, not a payment decision. Medicare decides coverage and medical necessity from the claim and the patient's record.";

    public required PricingRequest Request { get; init; }

    public long? Bundle { get; init; }

    public DateOnly? Cutoff { get; init; }

    public string EngineVersion { get; init; } = PricingEngine.Version;

    /// <summary>Why the request cannot be priced at all.</summary>
    public IReadOnlyList<Reason> Problems { get; init; } = [];

    /// <summary>About the whole result.</summary>
    public IReadOnlyList<Reason> Notes { get; init; } = [];

    /// <summary>Calculated for the dates of service; null when there are <see cref="Problems"/>.</summary>
    public Encounter? Requested { get; init; }

    /// <summary>As of the reference dates the caller accepted.</summary>
    public Encounter? Provisional { get; init; }

    /// <summary>With the rates the caller supplied, for those that could be used.</summary>
    public Encounter? Supplied { get; init; }

    /// <summary>Why a line's supplied rate was not used.</summary>
    public IReadOnlyDictionary<string, Reason> RefusedRates { get; init; } = new Dictionary<string, Reason>();

    /// <summary>The reference dates the caller could accept, when data is missing.</summary>
    public ReferenceOffer? Offer { get; init; }
}

/// <summary>One complete way to price the lines.</summary>
public sealed record Encounter(IReadOnlyList<LineResult> Lines, IReadOnlyList<Total> Totals, IReadOnlyList<Reason> Labels);

public sealed record LineResult
{
    public required LineRequest Line { get; init; }

    /// <summary>Why there is no estimate at all.</summary>
    public Reason? Unavailable { get; init; }

    public IReadOnlyList<LineEstimate> Estimates { get; init; } = [];

    /// <summary>Where the code and its description come from.</summary>
    public RowSource? CodeSource { get; init; }

    /// <summary>CMS's coverage indicator; null when the code was not found (CODE-06).</summary>
    public CodeCoverage? Coverage { get; init; }

    public required DateBasis DateBasis { get; init; }

    /// <summary>What could change an amount or leaves it incomplete, when there is no estimate to carry it.</summary>
    public IReadOnlyList<AttentionItem> Attention { get; init; } = [];

    /// <summary>The dates of service Breaking B can price the line on, when it cannot on the one asked for (ENG-11).</summary>
    public IReadOnlyList<DateRange> AvailableDates { get; init; } = [];
}

/// <param name="Day">The day whose data the line is priced with.</param>
/// <param name="Provisional">Whether that is a reference date, not the date of service.</param>
public sealed record DateBasis(DateOnly Day, bool Provisional)
{
    internal DateOnly? ReferenceDate => Provisional ? Day : null;
}

/// <summary>Who Medicare pays for a facility's patient, each on a claim of its own (PS-04).</summary>
public enum Payee
{
    /// <summary>The physician or other practitioner.</summary>
    Clinician,

    /// <summary>The hospital or the ambulatory surgical center.</summary>
    Facility,

    /// <summary>A supplier of equipment, a laboratory or an ambulance: another provider, or the facility enrolled as one.</summary>
    Supplier,
}

/// <summary>One payment system's estimate of a line, in the order it is read (RES-06).</summary>
public sealed record LineEstimate
{
    public required string System { get; init; }

    public string? Setting { get; init; }

    /// <summary>Who is paid it, for a line at a facility with a claim of its own; null for any other line (PS-04).</summary>
    public Payee? Payee { get; init; }

    /// <summary>Whether it is for a qualifying APM participant; null when that does not matter (ADJ-10).</summary>
    public bool? Qualifying { get; init; }

    public required IReadOnlyDictionary<AmountKind, Amount> Amounts { get; init; }

    public required EstimateFacts Facts { get; init; }

    public required IReadOnlyList<AttentionItem> Attention { get; init; }

    public required IReadOnlyList<ReferenceAmount> References { get; init; }

    /// <summary>What Medicare pays apart from the claim (ADJ-03). Never in a total.</summary>
    public IReadOnlyList<BonusAmount> Bonuses { get; init; } = [];

    public required IReadOnlyList<TraceStep> Trace { get; init; }

    public required IReadOnlyList<CheckResult> Checks { get; init; }

    /// <summary>
    /// What Medicare and the patient pay for each answer still open, where it decides how much of the deductible earlier
    /// lines leave to this one (ADJ-07); empty otherwise.
    /// </summary>
    public IReadOnlyList<AnsweredShare> Answers { get; init; } = [];
}

/// <summary>Who pays what of a line once an open answer is given (ADJ-07).</summary>
/// <param name="Setting">Where the patient was seen; null when that does not matter.</param>
/// <param name="Qualifying">Whether the clinician is a qualifying APM participant; null when that does not matter.</param>
/// <param name="Sequestration">The reduction already taken from Medicare's payment.</param>
public sealed record AnsweredShare(string? Setting, bool? Qualifying, Amount MedicarePayment, Amount Sequestration, Amount PatientResponsibility);

public enum AmountKind
{
    FeeSchedule,
    Allowed,
    MedicarePayment,
    PatientResponsibility,
}

public enum AmountStatus
{
    Available,

    /// <summary>One amount if the deductible is met, another if not.</summary>
    Scenarios,
    Unavailable,
}

/// <summary>An amount, or why there is none. An unavailable amount is never zero (RES-04).</summary>
public sealed record Amount
{
    public required AmountStatus Status { get; init; }

    public decimal? Value { get; init; }

    public decimal? IfMet { get; init; }

    public decimal? IfNotMet { get; init; }

    public Reason? Reason { get; init; }

    /// <summary>The edits that could change it and could not be evaluated.</summary>
    public IReadOnlyList<string> BeforeEdits { get; init; } = [];

    public static Amount Of(decimal value) => new() { Status = AmountStatus.Available, Value = value };

    public static Amount Either(decimal ifMet, decimal ifNotMet) => new() { Status = AmountStatus.Scenarios, IfMet = ifMet, IfNotMet = ifNotMet };

    public static Amount None(Reason reason) => new() { Status = AmountStatus.Unavailable, Reason = reason };

    /// <summary>The value in one case.</summary>
    internal decimal? In(DeductibleCase when) => Value ?? (when == DeductibleCase.Met ? IfMet : IfNotMet);
}

/// <summary>Which places' amounts an estimate uses.</summary>
public enum Geography
{
    /// <summary>The place entered.</summary>
    Local,

    /// <summary>A national amount, because no place was entered (WS-01).</summary>
    National,

    /// <summary>The amount is the same everywhere.</summary>
    Uniform,
}

public sealed record EstimateFacts
{
    public required DateOnly DateOfService { get; init; }

    public required DateBasis DateBasis { get; init; }

    public required Geography Geography { get; init; }

    /// <summary>Defaults, assumptions and warnings.</summary>
    public required IReadOnlyList<Reason> Labels { get; init; }

    public required ChargeReview ChargeReview { get; init; }

    public required RateSource? RateSource { get; init; }
}

public enum RateOrigin
{
    CmsDataset,

    /// <summary>A Medicare contractor's published fees (PS-09).</summary>
    ContractorDataset,
    User,
    WebLookup,
}

/// <param name="Release">The CMS release, or the web finding.</param>
/// <param name="Verified">Whether the amount was found in official data; choosing a rate never changes it.</param>
public sealed record RateSource(RateOrigin Origin, string? Dataset, string? Release, bool Verified)
{
    /// <summary>The dataset's name.</summary>
    public string? Title { get; init; }

    /// <summary>The dates of service the release is effective for, around the day priced.</summary>
    public DateRange? Effective { get; init; }
}

public enum ChargeStatus
{
    BelowFeeSchedule,
    EqualToFeeSchedule,
    AboveFeeSchedule,

    /// <summary>On a claim that is not assigned, above what a provider who does not participate may charge (ADJ-02).</summary>
    AboveLimitingCharge,
    NotCompared,
}

/// <param name="FeeSchedule">Before any cap by the charge.</param>
/// <param name="Difference">The charge less the fee schedule amount.</param>
/// <param name="LimitingCharge">On a claim that is not assigned, the most the provider may charge.</param>
public sealed record ChargeReview(ChargeStatus Status, Reason Reason, decimal? Charge, decimal? FeeSchedule = null, decimal? Allowed = null, decimal? Difference = null, decimal? LimitingCharge = null);

public enum CheckStatus
{
    Checked,
    PartiallyChecked,
    Skipped,
}

/// <summary>A check or rule family, and whether it ran (EXP-08).</summary>
/// <param name="Rule">Its ID in the <see cref="RuleCatalog"/>.</param>
/// <param name="Reasons">Why it is not fully checked; none when it is.</param>
/// <param name="Affects">The amounts it could change.</param>
public sealed record CheckResult(string Rule, CheckStatus Status, IReadOnlyList<Reason> Reasons, IReadOnlyList<AmountKind> Affects)
{
    /// <summary>What it found, such as a coding edit that matched (ENG-10).</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];
}

/// <summary>A match a check found: what it is, the lines it concerns and the published row it comes from (ENG-10).</summary>
/// <param name="Lines">The IDs of the lines it concerns, this one first.</param>
public sealed record Finding(Reason Reason, IReadOnlyList<string> Lines, RowSource? Source);

/// <summary>Something the reader should see first.</summary>
public sealed record AttentionItem(Reason Reason, IReadOnlyList<AmountKind> Affects, IReadOnlyList<NextStep> NextSteps)
{
    /// <summary>The rule IDs of the checks that did not run fully and gave this reason, so a reader knows what it is about.</summary>
    public IReadOnlyList<string> Checks { get; init; } = [];
}

public enum NextAction
{
    EnterInput,
    OtherDate,
    ReferenceDate,
    SuppliedRate,
}

/// <param name="Input">The input to enter.</param>
/// <param name="Date">The reference date to accept.</param>
/// <param name="System">The payment system a supplied rate is for.</param>
public sealed record NextStep(NextAction Action, string? Input = null, DateOnly? Date = null, string? System = null);

/// <summary>A payment Medicare makes apart from the claim, such as the shortage area bonus (ADJ-03). Never part of a total.</summary>
/// <param name="Rule">Its ID in the <see cref="RuleCatalog"/>.</param>
/// <param name="Amount">Unavailable, with the reason, when it cannot be worked out.</param>
public sealed record BonusAmount(string Rule, Reason Label, Amount Amount);

/// <summary>An amount CMS publishes for something Medicare does not pay. Never part of a total (PS-10).</summary>
/// <param name="Label">Says so, or why there is no amount.</param>
/// <param name="Status">The payment status it belongs to, as published.</param>
/// <param name="Calculated">Whether a formula CMS documents for the purpose gave it.</param>
public sealed record ReferenceAmount(Reason Label, string Status, decimal? Amount, bool Calculated, ValueSource? Source);

/// <summary>The sum of one amount over an encounter's lines in one payment system, setting and qualifying APM participant status, for one payee.</summary>
/// <param name="Amount">Unavailable when a line is missing or the lines do not add up.</param>
/// <param name="Subtotals">When it is unavailable, of the lines that do.</param>
public sealed record Total(string System, string? Setting, AmountKind Kind, Amount Amount, LinesIncluded Lines, IReadOnlyList<Subtotal> Subtotals, IReadOnlyList<Reason> Labels)
{
    /// <summary>Whether it is for a qualifying APM participant; null when that does not matter (ADJ-10).</summary>
    public bool? Qualifying { get; init; }

    /// <summary>Who is paid it, for lines at a facility with a claim of its own: payments to two payees never add up (PS-04).</summary>
    public Payee? Payee { get; init; }
}

public sealed record Subtotal(Amount Amount, DateBasis? DateBasis, Geography Geography, LinesIncluded Lines, IReadOnlyList<Reason> Labels);

/// <summary>The totals summary (ENG-09).</summary>
/// <param name="Of">How many there are.</param>
public sealed record LinesIncluded(IReadOnlyList<string> Included, int Of, IReadOnlyList<ExcludedLine> Excluded);

public sealed record ExcludedLine(string Line, Reason Reason);

/// <param name="Sets">What each set of linked lines would be priced as of.</param>
/// <param name="Refused">The lines no earlier date can price, and why.</param>
public sealed record ReferenceOffer(IReadOnlyList<OfferedSet> Sets, IReadOnlyDictionary<string, Reason> Refused)
{
    /// <summary>By refused line, the day whose data refuses it, where there is one.</summary>
    internal IReadOnlyDictionary<string, DateOnly> RefusedOn { get; init; } = FrozenDictionary<string, DateOnly>.Empty;
}

/// <param name="Split">Whether the Medicare and patient shares would be available, not only the fee schedule amount.</param>
/// <param name="Reason">Why the date of service cannot be used, or why the shares are unavailable.</param>
public sealed record OfferedSet(IReadOnlyList<string> Lines, DateOnly Date, bool Split, Reason Reason);

/// <param name="Reason">Why it matters.</param>
/// <param name="Choices">The values to choose from; empty when any will do.</param>
/// <summary>CMS's coverage indicator for a code on a day (CODE-06). It decides no amount.</summary>
/// <param name="Label">CMS's label, quoted; null when CMS publishes none for the code.</param>
/// <param name="Source">Where the label comes from; null when there is none.</param>
public sealed record CodeCoverage(string? Label, RowSource? Source)
{
    /// <summary>CMS's labels that mean Medicare does not cover the code.</summary>
    public static readonly FrozenSet<string> NotCoveredLabels =
        new[] { "Not payable by Medicare", "Non-covered by Medicare", "Non-covered by Medicare statute" }.ToFrozenSet();

    /// <summary>Whether the label says Medicare does not cover the code.</summary>
    public bool NotCovered => Label is not null && NotCoveredLabels.Contains(Label);

    /// <summary>The indicator, or null when the code set for the day does not have the code.</summary>
    public static CodeCoverage? Of(Snapshot data, string code, DateOnly day)
    {
        var codes = data.Codes.On(day);
        if (codes?.Data.Codes.GetValueOrDefault(code) is not { Row: { } row } entry)
        {
            return null;
        }

        return new(entry.Coverage, entry.Coverage is null ? null : data.Codes.Source(codes, row, "coverage", day));
    }
}

/// <summary>One of a code's own coding edits on a day (CODE-07): CMS reference information that decides no amount.</summary>
/// <param name="Rule">The edit family's rule.</param>
/// <param name="Table">The table it comes from, for the setting.</param>
/// <param name="Text">What the edit says, or why it is not known.</param>
/// <param name="Source">The row it comes from; null when there is none.</param>
public sealed record EditFact(string Rule, string Table, Reason Text, RowSource? Source)
{
    /// <summary>An add-on code's primary codes as CMS lists them.</summary>
    public IReadOnlyList<string> Primaries { get; init; } = [];

    /// <summary>What may be missing from it.</summary>
    public IReadOnlyList<Reason> Notes { get; init; } = [];
}

public sealed record InputNeed(string Input, bool Required, string Reason, IReadOnlyList<string> Choices)
{
    /// <summary>The rule that asks for it (WS-02).</summary>
    public string? Rule { get; init; }

    /// <summary>The published value that made the rule apply to the code, when one did.</summary>
    public TraceFact? Indicator { get; init; }

    /// <summary>The value pricing uses when the input is left empty, when it has one.</summary>
    public string? Default { get; init; }
}
