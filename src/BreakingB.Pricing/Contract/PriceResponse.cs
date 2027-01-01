using System.ComponentModel;

namespace BreakingB.Pricing.Contract;

/// <summary>A pricing result as the REST API and MCP return it (RES-04, RES-06).</summary>
public sealed record PriceResponse
{
    [Description("Send it back as bundleId to replay this result with the same data. Null for a result priced as published on a date.")]
    public string? BundleId { get; init; }

    public required string EngineVersion { get; init; }

    public DateOnly? PublishedAsOf { get; init; }

    [Description("Every result carries it (RES-05).")]
    public required string Note { get; init; }

    [Description("About the whole result, such as releases left out by publishedAsOf.")]
    public required IReadOnlyList<ReasonBody> Notes { get; init; }

    [Description("The lines priced for their dates of service.")]
    public required IReadOnlyList<LineBodyResult> Lines { get; init; }

    [Description("One for each payment system, payee, setting and qpStatus, and each amount; none covers several payment systems. To add a claim up, take one setting and one qpStatus, and the same payee.")]
    public required IReadOnlyList<TotalBody> Totals { get; init; }

    [Description("About the whole encounter, such as \"For priced lines only\".")]
    public required IReadOnlyList<ReasonBody> Labels { get; init; }

    [Description("The lines priced as of the reference dates the request accepted (ENG-12).")]
    public EncounterBody? Provisional { get; init; }

    [Description("The lines priced with the rates the request supplied (ENG-13), beside the default result.")]
    public EncounterBody? Supplied { get; init; }

    [Description("Why a line's supplied rate was not used.")]
    public required IReadOnlyList<LineReason> RefusedRates { get; init; }

    [Description("The reference dates the caller could accept, one per set of linked lines (ENG-12).")]
    public OfferBody? Offer { get; init; }

    [Description("The lines priced on the dates or range the request asked to compare (EXP-07).")]
    public ComparisonBody? Comparison { get; init; }

    [Description("Always empty here: web lookup findings come from POST /api/v1/lookups (AI-04).")]
    public required IReadOnlyList<object> ExternalFindings { get; init; }
}

public sealed record EncounterBody(IReadOnlyList<LineBodyResult> Lines, IReadOnlyList<TotalBody> Totals, IReadOnlyList<ReasonBody> Labels);

/// <summary>A reason from the catalog: its stable code and its text (RES-04).</summary>
public sealed record ReasonBody(string Reason, string Text);

public sealed record LineReason(string Line, string Reason, string Text);

/// <summary>CMS's coverage indicator for a code on the date (CODE-06).</summary>
public sealed record CoverageBody(
    [property: Description("CMS's label, quoted from the record layout; null when CMS publishes none for the code.")] string? Label,
    [property: Description("What the indicator means here, in plain language.")] string Text,
    [property: Description("Where the label comes from; null when CMS publishes none.")] SourceBody? Source,
    [property: Description("Whether the label says Medicare does not cover the code.")] bool NotCovered);

public sealed record DateRangeBody([property: Description("The first day.")] DateOnly From, [property: Description("The last day.")] DateOnly To);

public sealed record LineBodyResult
{
    public required string Id { get; init; }

    [Description("The line as entered.")]
    public required LineBody Input { get; init; }

    [Description("Why there is no estimate at all; null when there is one.")]
    public ReasonBody? Unavailable { get; init; }

    public required DateBasisBody DateBasis { get; init; }

    [Description("CMS's coverage indicator for the code, as general reference information; it changes no amount. Null when the code was not found.")]
    public CoverageBody? Coverage { get; init; }

    public SourceBody? CodeSource { get; init; }

    [Description("The dates of service this line can be priced on, when it cannot be on the one asked for (ENG-11).")]
    public required IReadOnlyList<DateRangeBody> AvailablePricingDates { get; init; }

    [Description("What to do about a line with no estimate, with next steps.")]
    public required IReadOnlyList<AttentionBody> Attention { get; init; }

    [Description("The state of loading the data the line needs, when it is not loaded (ING-23).")]
    public CatalogStateBody? Data { get; init; }

    [Description("One for each payment system that applies (RES-01). Estimates that differ in setting or qpStatus are alternatives: one of them is true, so never add them. Those that differ in payee are separate claims, and Medicare pays both.")]
    public required IReadOnlyList<EstimateBody> Estimates { get; init; }
}

public sealed record DateBasisBody(
    [property: Description("requestedDate, or referenceDate for an estimate with earlier rates.")] string Kind,
    [property: Description("The day whose data the line is priced with.")] DateOnly Date,
    [property: Description("requested_date or provisional, from the reason-code catalog.")] string Reason,
    string Text);

public sealed record CatalogStateBody(
    [property: Description("load, askAdmin, loading, needsAdminReview, notListed or notPublishedYet.")] string Outcome,
    IReadOnlyList<string> ReleaseIds);

public sealed record EstimateBody
{
    public required string PaymentSystem { get; init; }

    public string? Setting { get; init; }

    [Description("At a hospital outpatient department or an ambulatory surgical center, who Medicare pays this to, each on a claim of its own: clinician, facility, or supplier for equipment, or for other items at a surgical center (PS-04). Null in other settings.")]
    public string? Payee { get; init; }

    [Description("qp or notQp: whether it is for a qualifying Alternative Payment Model (APM) participant (ADJ-10). Omitted when that does not change the amount.")]
    public string? QpStatus { get; init; }

    [Description("feeSchedule, allowed, medicarePayment and patientResponsibility.")]
    public required IReadOnlyDictionary<string, AmountBody> Amounts { get; init; }

    public required FactsBody Facts { get; init; }

    [Description("Only what could change an amount or leave it incomplete, with next steps.")]
    public required IReadOnlyList<AttentionBody> Attention { get; init; }

    [Description("CMS reference amounts; never in a total (PS-10).")]
    public required IReadOnlyList<ReferenceBody> References { get; init; }

    [Description("What Medicare pays apart from the claim, such as the shortage area bonus (ADJ-03); never in a total.")]
    public IReadOnlyList<BonusBody> Bonuses { get; init; } = [];

    [Description("The step-by-step math, when the request includes \"trace\".")]
    public IReadOnlyList<StepBody>? Trace { get; init; }

    public required IReadOnlyList<CheckBody> Checks { get; init; }

    [Description("Where medicarePayment and patientResponsibility are unavailable only because an earlier line's open setting or qpStatus decides how much of the deductible is left (deductible_not_the_same): what they are for each answer. Empty otherwise.")]
    public IReadOnlyList<AnsweredShareBody> IfAnswered { get; init; } = [];
}

public sealed record AnsweredShareBody
{
    [Description("The setting this is for; null when the setting does not matter.")]
    public string? Setting { get; init; }

    [Description("qp or notQp; null when that does not matter.")]
    public string? QpStatus { get; init; }

    public required AmountBody MedicarePayment { get; init; }

    [Description("The reduction already taken from medicarePayment.")]
    public required AmountBody Sequestration { get; init; }

    public required AmountBody PatientResponsibility { get; init; }
}

public sealed record AmountBody
{
    [Description("available, with value; scenarios, with the two deductible cases and no value; or unavailable, with reason.")]
    public required string Status { get; init; }

    [Description("A decimal string; null when status is scenarios or unavailable, never 0 for unknown.")]
    public string? Value { get; init; }

    [Description("One amount if the deductible is met, another if not.")]
    public IReadOnlyList<ScenarioBody>? Scenarios { get; init; }

    public ReasonBody? Reason { get; init; }

    [Description("The coding edits that could change it and were not evaluated (\"Before edits\").")]
    public required IReadOnlyList<string> BeforeEdits { get; init; }
}

public sealed record ScenarioBody([property: Description("met or notMet.")] string Deductible, string Value);

public sealed record FactsBody
{
    public required DateOnly DateOfService { get; init; }

    public required DateBasisBody DateBasis { get; init; }

    [Description("local, national (no place entered) or uniform (the same everywhere).")]
    public required string GeographicBasis { get; init; }

    [Description("Labeled defaults, assumptions and warnings.")]
    public required IReadOnlyList<ReasonBody> Defaults { get; init; }

    public required ChargeReviewBody ChargeReview { get; init; }

    public RateSourceBody? RateSource { get; init; }
}

public sealed record ChargeReviewBody
{
    [Description("chargeBelowFeeSchedule, chargeEqualsFeeSchedule, chargeAboveFeeSchedule, chargeAboveLimitingCharge (on a claim that is not assigned) or notCompared.")]
    public required string Status { get; init; }

    public required ReasonBody Reason { get; init; }

    public string? Charge { get; init; }

    [Description("The fee schedule amount before any cap by the charge.")]
    public string? FeeSchedule { get; init; }

    public string? Allowed { get; init; }

    [Description("The charge less the fee schedule amount.")]
    public string? Difference { get; init; }

    [Description("On a claim that is not assigned, the most the provider may charge (ADJ-02).")]
    public string? LimitingCharge { get; init; }
}

public sealed record RateSourceBody(
    [property: Description("cmsDataset, contractorDataset (a Medicare contractor's fees), user or web_lookup.")] string Kind,
    string? Dataset,
    string? Release,
    [property: Description("Whether the amount was found in official data.")] bool Verified)
{
    [Description("For cmsDataset and contractorDataset: the dataset's name.")]
    public string? Title { get; init; }

    [Description("For cmsDataset and contractorDataset: the dates of service the release is effective for, around the one priced.")]
    public DateRangeBody? Effective { get; init; }
}

public sealed record AttentionBody(string Reason, string Text, IReadOnlyList<string> Affects, IReadOnlyList<NextStepBody> NextSteps)
{
    [Description("The rule IDs of the checks that did not run fully and gave this reason, as in checks; empty when the item is not about a check.")]
    public IReadOnlyList<string> Checks { get; init; } = [];
}

/// <summary>An action the caller can take, in priority order, official data first (RES-04).</summary>
public sealed record NextStepBody
{
    [Description("load, referenceDate, otherDate, enterInput, suppliedRate or webLookup: POST /api/v1/lookups with the line and the fields it fills, or the MCP web_lookup tool.")]
    public required string Action { get; init; }

    [Description("What it fills: rate, code, description or, for webLookup, priceReference.")]
    public required IReadOnlyList<string> Fills { get; init; }

    [Description("The request member to set.")]
    public string? Parameter { get; init; }

    [Description("The value to set: the date, for referenceDate; the payment system the rate is for, for suppliedRate.")]
    public string? Value { get; init; }

    [Description("The request to send, for load.")]
    public RequestBody? Request { get; init; }
}

public sealed record RequestBody(string Method, string Path, LoadBody Body);

public sealed record LoadBody
{
    public IReadOnlyList<Guid> ReleaseIds { get; init; } = [];
}

public sealed record ReferenceBody(ReasonBody Label, string Status, string? Amount, bool Calculated, SourceBody? Source);

/// <param name="Rule">Its ID in the rule catalog.</param>
/// <param name="Label">What it is, or why its amount is unknown.</param>
public sealed record BonusBody(string Rule, ReasonBody Label, AmountBody Amount);

/// <param name="Reasons">Why it is not fully checked; empty when it is.</param>
/// <param name="Findings">What it found, such as a coding edit that matched (ENG-10).</param>
public sealed record CheckBody(string Check, string Status, IReadOnlyList<ReasonBody> Reasons, IReadOnlyList<string> Affects, IReadOnlyList<CheckFindingBody> Findings);

/// <param name="Lines">The IDs of the lines it concerns, this one first.</param>
/// <param name="Source">The published row it comes from; null when nothing matched.</param>
public sealed record CheckFindingBody(string Reason, string Text, IReadOnlyList<string> Lines, SourceBody? Source);

public sealed record StepBody
{
    public required int Step { get; init; }

    public required string Rule { get; init; }

    [Description("take, add, subtract, multiply, divide, lesserOf or greaterOf.")]
    public required string Operation { get; init; }

    [Description("With names, such as \"Fee × Units\".")]
    public required string Formula { get; init; }

    [Description("With numbers, such as \"$10.00 × 2\".")]
    public required string Substituted { get; init; }

    public required IReadOnlyList<ValueBody> Inputs { get; init; }

    public required IReadOnlyList<FactBody> Facts { get; init; }

    public required ValueBody Result { get; init; }

    public required bool RoundedToCents { get; init; }

    [Description("Whether the result was rounded to one decimal, as anesthesia time units are.")]
    public bool RoundedToTenths { get; init; }

    [Description("The decimal places the result was rounded to, half up, when not cents: 1 for anesthesia time units, 4 for a capped wage index.")]
    public int? RoundedToPlaces { get; init; }

    [Description("met or notMet when the step belongs to one deductible case.")]
    public string? Case { get; init; }
}

public sealed record ValueBody(string Name, string Value, [property: Description("dollars, number or percent. A percent's value is a fraction: 0.2 is 20 percent.")] string Format, SourceBody Source);

public sealed record FactBody(string Name, string Value, SourceBody Source);

/// <summary>Tells a line's estimates apart.</summary>
public sealed record EstimateKeyBody(string PaymentSystem, string? Payee, string? Setting, string? QpStatus);

/// <summary>Where a value came from (EXP-03, EXP-09).</summary>
public sealed record SourceBody
{
    [Description("file, input, step, policy, rule or supplied.")]
    public required string Kind { get; init; }

    [Description("For file: the archived file's ID, for GET /api/v1/sources/{id}.")]
    public Guid? SourceId { get; init; }

    public string? Dataset { get; init; }

    public string? Release { get; init; }

    public Guid? ReleaseId { get; init; }

    [Description("The file, or the member of an archive.")]
    public string? File { get; init; }

    [Description("The record's number in the file, from 1.")]
    public int? Row { get; init; }

    [Description("The loaded field.")]
    public string? Field { get; init; }

    [Description("For input: the request member.")]
    public string? Input { get; init; }

    [Description("For step: the step number, and the line and which of its estimates when it is in another one's trace.")]
    public int? Step { get; init; }

    public string? Line { get; init; }

    public EstimateKeyBody? Estimate { get; init; }

    [Description("For policy and rule: the parameter or rule.")]
    public string? Name { get; init; }

    [Description("For file: the dataset's name. For policy: the source document's title.")]
    public string? Title { get; init; }

    [Description("For file: the dates of service the release is effective for, around the one priced.")]
    public DateRangeBody? Effective { get; init; }

    [Description("For file: how CMS sets the published amount, in words, with its source; Breaking B prices from the published amount. For a coding edit, which earlier release the row is from, when it is unchanged since.")]
    public string? Method { get; init; }

    public Uri? Url { get; init; }

    public DateOnly? Retrieved { get; init; }
}

public sealed record TotalBody
{
    public required string PaymentSystem { get; init; }

    public string? Setting { get; init; }

    [Description("At a hospital outpatient department or an ambulatory surgical center, who Medicare pays this to, each on a claim of its own: clinician, facility, or supplier for equipment, or for other items at a surgical center (PS-04). Null in other settings.")]
    public string? Payee { get; init; }

    [Description("qp or notQp: whether it is for a qualifying Alternative Payment Model (APM) participant (ADJ-10). Omitted when that does not change the amount.")]
    public string? QpStatus { get; init; }

    [Description("feeSchedule, allowed, medicarePayment or patientResponsibility.")]
    public required string Amount { get; init; }

    public required AmountBody Value { get; init; }

    public required IReadOnlyList<string> LinesIncluded { get; init; }

    public required int LinesTotal { get; init; }

    public required IReadOnlyList<LineReason> Excluded { get; init; }

    [Description("When the total is unavailable, of the lines that add up.")]
    public required IReadOnlyList<SubtotalBody> Subtotals { get; init; }

    public required IReadOnlyList<ReasonBody> Labels { get; init; }
}

public sealed record SubtotalBody(
    AmountBody Value,
    [property: Description("requestedDate or referenceDate, when the lines share one.")] string? DateBasis,
    DateOnly? BasisDate,
    string GeographicBasis, IReadOnlyList<string> LinesIncluded, IReadOnlyList<ReasonBody> Labels);

public sealed record OfferBody(IReadOnlyList<OfferedSetBody> Sets, IReadOnlyList<LineReason> Refused);

public sealed record OfferedSetBody(
    IReadOnlyList<string> Lines,
    DateOnly Date,
    [property: Description("Whether the Medicare and patient shares would be available, not only the fee schedule amount.")] bool Split,
    ReasonBody Reason);

/// <summary>The inputs lines need (ENG-06).</summary>
public sealed record RequiredInputsResponse(IReadOnlyList<LineInputs> Lines);

public sealed record LineInputs(
    string Line,
    IReadOnlyList<string> PaymentSystems,
    IReadOnlyList<InputBody> Required,
    IReadOnlyList<InputBody> Optional,
    ReasonBody? Unavailable,
    IReadOnlyList<DateRangeBody> AvailablePricingDates)
{
    /// <summary>Whether the line has no rates for its date, for bulk intake.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NoRates { get; init; }

    /// <summary>Whether the line is, or may be, equipment, a brace or a supply that a fee schedule or the contractor prices, for bulk intake.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MayBeEquipment { get; init; }

    /// <summary>For a line whose date has no rates, the payment systems that take its code on the last day before it with data, for bulk intake to locate the line; else empty.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> NearestSystems { get; init; } = [];

    /// <summary>Why that day's data gives the line no amount as entered, for bulk review; null when it gives one or asks for an input.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ReasonBody? NearestRefusal { get; init; }

    /// <summary>Why no payment system has an amount for the line as entered, for bulk review to name before pricing (BULK-01).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Engine.Reason? Lacks { get; init; }

    [Description("CMS's coverage indicator on the date of service, as general reference information; null when the code was not found (CODE-06).")]
    public CoverageBody? Coverage { get; init; }

    [Description("The code's own NCCI edits on the date of service, in each setting that pays for it: CMS reference information that changes no amount (CODE-07).")]
    public required IReadOnlyList<EditFactBody> Edits { get; init; }
}

/// <summary>One of a code's own coding edits (CODE-07).</summary>
public sealed record EditFactBody(
    [property: Description("The edit family's rule, as in the rule coverage list.")] string Rule,
    [property: Description("The table it comes from, which names the setting.")] string Table,
    [property: Description("What the edit says, or why it is not known.")] ReasonBody Text,
    [property: Description("The row it comes from; null when there is none.")] SourceBody? Source)
{
    [Description("An add-on code's primary codes as CMS lists them; empty where the Medicare contractor decides.")]
    public required IReadOnlyList<string> Primaries { get; init; }

    [Description("What may be missing from it.")]
    public required IReadOnlyList<ReasonBody> Notes { get; init; }
}

public sealed record InputBody(
    string Input, string Reason,
    [property: Description("The values to choose from; empty when any will do. For modifiers, one such as \"KF NU\" is two modifiers entered together: \"modifiers\": [\"KF\", \"NU\"].")] IReadOnlyList<string> Choices)
{
    [Description("The rule that asks for it, as GET /api/v1/rule-coverage lists it (WS-02).")]
    public string? Rule { get; init; }

    [Description("The published value that made the rule apply to the code, with its source, when one did.")]
    public FactBody? Indicator { get; init; }

    [Description("The value pricing uses when the input is left empty, such as 1 for units; null when there is none.")]
    public string? Default { get; init; }
}

/// <summary>The checks alone, without amounts or totals.</summary>
public sealed record PolicyEvaluationResponse(string? BundleId, IReadOnlyList<LineChecks> Lines);

public sealed record LineChecks(string Line, ReasonBody? Unavailable, IReadOnlyList<EstimateChecks> Estimates);

public sealed record EstimateChecks(string PaymentSystem, string? Setting, IReadOnlyList<CheckBody> Checks, string? QpStatus = null);

/// <summary>The trace of each estimate.</summary>
/// <param name="Supplied">The trace of each estimate in the scenario with the caller's supplied rates (ENG-13, EXP-01); null without one.</param>
public sealed record ExplanationResponse(string? BundleId, string EngineVersion, IReadOnlyList<LineSteps> Lines, IReadOnlyList<LineSteps>? Supplied = null);

public sealed record LineSteps(string Line, IReadOnlyList<EstimateSteps> Estimates);

public sealed record EstimateSteps(string PaymentSystem, string? Setting, IReadOnlyList<StepBody> Trace, string? QpStatus = null);
