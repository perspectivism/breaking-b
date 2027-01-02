namespace BreakingB.Engine;

/// <summary>An encounter to price: one patient's lines (ENG-09).</summary>
public sealed record PricingRequest
{
    public required IReadOnlyList<LineRequest> Lines { get; init; }

    /// <summary>By calendar year. A year that is not listed is unknown (ADJ-07).</summary>
    public IReadOnlyDictionary<int, Deductible> Deductibles { get; init; } = new Dictionary<int, Deductible>();

    /// <summary>The reference dates the caller accepted (ENG-12).</summary>
    public IReadOnlyList<AcceptedDate> ReferenceDates { get; init; } = [];

    /// <summary>
    /// In an uploaded file, the lines of earlier claims for the same patient and billing provider (EDI-14). Only rules
    /// whose recorded scope spans claims use them: the date of service MUE, and the insulin coinsurance limit, which says
    /// when an earlier claim may have drawn on it.
    /// </summary>
    public IReadOnlyList<LinkedLine> Linked { get; init; } = [];

    /// <summary>Whether other claims in the uploaded file could not be matched reliably to this one (EDI-14).</summary>
    public bool Unlinked { get; init; }

    /// <summary>
    /// In an uploaded file, the claim's lines held out of pricing (EDI-07), such as one without a date of service: on the
    /// claim, so a rule that asks only whether the claim has such a line counts them, but never priced.
    /// </summary>
    public IReadOnlyList<HeldLine> HeldOut { get; init; } = [];

    /// <summary>
    /// In an uploaded file, by line, why the job withholds the line's estimates other than the physician fee
    /// schedule's: a hospital outpatient line that waits for its CCN (EDI-02), or whose estimate a line held out of the
    /// claim could change (EDI-07). They are withheld after the rules across lines and before cost sharing, so the
    /// claim's other lines draw the deductible without them (ADJ-07).
    /// </summary>
    public IReadOnlyDictionary<string, Reason> Withheld { get; init; } = new Dictionary<string, Reason>();

    /// <summary>
    /// For payment reconciliation, by line, the deductible and coinsurance a remittance reports (RCN-02): the line's
    /// Medicare payment is recalculated with them in place of the ones the engine works out, and draws on no deductible
    /// balance.
    /// </summary>
    public IReadOnlyDictionary<string, ReportedShare> Reported { get; init; } = new Dictionary<string, ReportedShare>();

    /// <summary>In an uploaded file, whether the claim names Medicare as a later payer: each estimate says it is for Medicare paying first (EDI-07).</summary>
    public bool MedicareSecondary { get; init; }
}

/// <summary>The deductible and coinsurance a remittance reports for a line (RCN-02), as group code PR with reason 1 and 2.</summary>
/// <param name="Allowed">
/// The allowed amount they were worked out from, when reported. Where the estimate allows another amount, the patient's
/// coinsurance of that is another too: the same rate of it.
/// </param>
public sealed record ReportedShare(decimal Deductible, decimal Coinsurance, decimal? Allowed = null);

/// <summary>A line of the claim held out of pricing, as reported (EDI-07).</summary>
/// <param name="DateOfService">Null when the line has none that can be read.</param>
public sealed record HeldLine(string Id, string Code, IReadOnlyList<string> Modifiers, DateOnly? DateOfService = null);

/// <summary>A line of another claim in the same uploaded file, as reported (EDI-14).</summary>
/// <param name="Claim">The claim's number in the file.</param>
/// <param name="Line">The line's number in its claim.</param>
public sealed record LinkedLine(int Claim, int Line, string Code, DateOnly DateOfService, decimal Units)
{
    /// <summary>The days its range of dates covers, 1 for one date.</summary>
    public int Days { get; init; } = 1;

    /// <summary>Its modifiers, which say whether it is an assistant at surgery's line, so another provider's.</summary>
    public IReadOnlyList<string> Modifiers { get; init; } = [];
}

public sealed record LineRequest
{
    public required string Id { get; init; }

    public required string Code { get; init; }

    /// <summary>In the order entered.</summary>
    public IReadOnlyList<string> Modifiers { get; init; } = [];

    public required DateOnly DateOfService { get; init; }

    /// <summary>1 when the caller gives none.</summary>
    public decimal? Units { get; init; }

    /// <summary>For a line of a file that says what it counts: whether the units are minutes. Null when not said.</summary>
    public bool? CountsMinutes { get; init; }

    /// <summary>For a line of a file that says it: the days its range of dates covers, 1 for one date. Null when not said.</summary>
    public int? Days { get; init; }

    /// <summary>Five digits, or nine.</summary>
    public string? Zip { get; init; }

    /// <summary>The state, by its postal abbreviation, for a place without a ZIP code.</summary>
    public string? State { get; init; }

    /// <summary>
    /// For an ambulatory surgical center, the core-based statistical area (CBSA) it is in, or the two-digit state code
    /// for a rural area, as CMS's ASC wage index lists them.
    /// </summary>
    public string? Cbsa { get; init; }

    /// <summary>Whether the surgical center met Medicare's quality reporting requirements; null when unknown, which takes it as met and says so.</summary>
    public bool? MetQualityReporting { get; init; }

    /// <summary>For a hospital outpatient department, the hospital's CMS Certification Number (CCN).</summary>
    public string? Ccn { get; init; }

    /// <summary>The submitted charge, for the whole line.</summary>
    public decimal? Charge { get; init; }

    /// <summary>Which month of renting this is.</summary>
    public int? RentalMonth { get; init; }

    /// <summary>How many patients shared the trip: in the ambulance, or with a specimen collected on a laboratory's trip.</summary>
    public int? Patients { get; init; }

    /// <summary>A label: lines that share one were in the same session.</summary>
    public string? Session { get; init; }

    public string? Setting { get; init; }

    /// <summary>Who provided the service (ADJ-01); null for a physician, which is assumed and labeled.</summary>
    public ProviderType? ProviderType { get; init; }

    /// <summary>Null when not entered: participating is assumed and labeled (ADJ-02).</summary>
    public Participation? Participation { get; init; }

    /// <summary>Whether the clinician is a qualifying APM participant; null when unknown (ADJ-10).</summary>
    public bool? Qualifying { get; init; }

    /// <summary>The MIPS payment adjustment as a signed percentage, such as -2.5, as the user entered it (ADJ-04).</summary>
    public decimal? MipsPercent { get; init; }

    public SuppliedRate? SuppliedRate { get; init; }
}

/// <summary>Who provided a physician fee schedule service (ADJ-01).</summary>
public enum ProviderType
{
    Physician,
    PhysicianAssistant,
    NursePractitioner,
    ClinicalNurseSpecialist,
    CertifiedNurseMidwife,
    ClinicalSocialWorker,
    ClinicalPsychologist,
    MarriageAndFamilyTherapist,
    MentalHealthCounselor,
}

/// <summary>Whether the provider participates in Medicare, and whether a provider who does not accepts assignment (ADJ-02).</summary>
public enum Participation
{
    Participating,
    NonParticipating,
    NonAssigned,
}

public enum DeductibleStatus
{
    Unknown,
    Met,
    NotMet,
    PartlyMet,
}

/// <param name="Remaining">What is left of it, when partly met.</param>
public sealed record Deductible(DeductibleStatus Status, decimal? Remaining = null);

public sealed record AcceptedDate(IReadOnlyList<string> Lines, DateOnly Date);

/// <summary>A rate from outside Breaking B's data, which the caller chose to use (ENG-13).</summary>
public sealed record SuppliedRate
{
    /// <summary>A fee schedule amount for one unit.</summary>
    public const string PerUnit = "fee_schedule_amount_per_unit";

    public required decimal Amount { get; init; }

    /// <summary>The payment system it belongs to.</summary>
    public required string System { get; init; }

    /// <summary>What it is an amount of.</summary>
    public string Represents { get; init; } = PerUnit;

    public string? Setting { get; init; }

    /// <summary>The state it is for; null when it is for any.</summary>
    public string? State { get; init; }

    /// <summary>The web finding it comes from; null when the caller typed it.</summary>
    public string? Finding { get; init; }

    /// <summary>For a web finding, whether the amount can be found in the linked source. The server decides, never the caller.</summary>
    public bool Traceable { get; init; } = true;

    /// <summary>For a web finding, whether Breaking B verified it.</summary>
    public bool Verified { get; init; }

    /// <summary>
    /// For a web finding, which qualifier it was looked up for does not match the line: its code, modifiers, date,
    /// contractor or locality. The server decides from the finding record, never the caller.
    /// </summary>
    public string? Mismatch { get; init; }
}
