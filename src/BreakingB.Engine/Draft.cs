namespace BreakingB.Engine;

/// <summary>An estimate while it is being worked out.</summary>
public sealed class Draft(PaymentSystem system, string? setting, LineContext line, bool? qualifying = null)
{
    internal static readonly AmountKind[] AfterFee = [AmountKind.Allowed, AmountKind.MedicarePayment, AmountKind.PatientResponsibility];

    private readonly List<Reason> _labels = [];
    private readonly List<CheckResult> _checks = [];
    private readonly List<ReferenceAmount> _references = [];

    public PaymentSystem System => system;

    public string? Setting => setting;

    /// <summary>Whether it is for a qualifying APM participant; null when that does not matter (ADJ-10).</summary>
    public bool? Qualifying => qualifying;

    public LineContext Line => line;

    public Trace Trace { get; private init; } = new();

    /// <summary>The amount so far; null when unavailable.</summary>
    public TraceValue? Running { get; private set; }

    public Geography Geography { get; set; }

    public RateSource? RateSource { get; set; }

    internal TraceValue? Fee { get; private set; }

    internal Reason? FeeGap { get; private set; }

    internal Reason? AllowedGap { get; private set; }

    /// <summary>Why Medicare's payment is known to be zero.</summary>
    internal Reason? PaysNothing { get; private set; }

    /// <summary>Whether the line is paid nothing because a facility's payment for other services covers it.</summary>
    internal bool Packaged { get; private set; }

    /// <summary>The coding edit that denies the line (ENG-10): nothing is allowed, and the patient cannot be billed.</summary>
    internal Reason? Denied { get; private set; }

    /// <summary>Who owes the charge of a line its own modifier denies; null when a coding edit does, or nothing.</summary>
    internal Owes? Owes { get; private set; }

    /// <summary>Whether the charge was below what Medicare would have paid on.</summary>
    /// <summary>The amount a charge cap compared with the charge (CHG-01); null until one has.</summary>
    internal decimal? BeforeCap { get; set; }

    /// <summary>
    /// At an ASC, the amount of one procedure of a line whose units include one cut for a separately paid device; null
    /// otherwise. The multiple procedure discount ranks each unit.
    /// </summary>
    internal TraceValue? Whole { get; set; }

    /// <summary>
    /// The rate of one unit before rounding and the units, where CMS multiplies them by a discount before it rounds the
    /// amount (OPPS Pricer); null otherwise.
    /// </summary>
    internal (TraceValue Rate, TraceValue? Units)? Unrounded { get; set; }

    /// <summary>What CMS multiplies that rounded amount by, and the fact that it applies; null for nothing.</summary>
    internal (TraceValue Factor, TraceFact Why)? AfterRounding { get; set; }

    internal Amount? Medicare { get; set; }

    /// <summary>
    /// The share of its units' rate a line is paid after a multiple procedure discount, which a coinsurance cap scales
    /// with (CMS OPPS Pricer); null otherwise.
    /// </summary>
    internal TraceValue? Discount { get; set; }

    /// <summary>
    /// What the diagnostic multiple procedure reduction took from each unit of the line, the unit it leaves whole first;
    /// null when it reduced nothing. The OPPS imaging cap compares each unit with its cap (CR 7848).
    /// </summary>
    internal decimal[]? UnitReductions { get; set; }

    /// <summary>On a claim that is not assigned, the most the patient can owe in all (ADJ-02, ADJ-08); null otherwise.</summary>
    public TraceValue? Ceiling { get; set; }

    /// <summary>On a claim that is not assigned, the most a provider who does not participate may charge (ADJ-02).</summary>
    public decimal? LimitingCharge { get; set; }

    internal Dictionary<string, BonusAmount> BonusAmounts { get; } = [];

    internal Amount? Patient { get; set; }

    /// <summary>The coinsurance in each deductible case, where a day's blood may add to it only up to a limit.</summary>
    internal Dictionary<DeductibleCase, TraceValue> Coinsured { get; } = [];

    /// <summary>The shares by the answer that decides them, where one still open does; empty otherwise.</summary>
    internal IReadOnlyList<AnsweredShare> Answers { get; set; } = [];

    internal IReadOnlyList<Reason> Labels => _labels;

    internal IReadOnlyList<CheckResult> Checks => _checks;

    internal IReadOnlyList<ReferenceAmount> References => _references;

    internal List<string> BeforeEdits { get; } = [];

    /// <summary>Whether the rate's part is settled: an amount, or a known zero.</summary>
    internal bool HasBase => Fee is not null || PaysNothing is not null;

    /// <summary>The reasons for whatever is unavailable.</summary>
    internal IEnumerable<Reason> Gaps => new[] { PaysNothing is null ? FeeGap : null, AllowedGap, Medicare?.Reason, Patient?.Reason }.OfType<Reason>();

    /// <summary>
    /// A copy as it stands, for the rules of another combination of setting and status to work out: the estimate
    /// itself keeps only what its own combination does to it.
    /// </summary>
    internal Draft Shadow() => new(system, setting, line, qualifying)
    {
        Trace = Trace.Copy(),
        Running = Running,
        Geography = Geography,
        RateSource = RateSource,
        Fee = Fee,
        FeeGap = FeeGap,
        AllowedGap = AllowedGap,
        Packaged = Packaged,
        PaysNothing = PaysNothing,
        Denied = Denied,
        Owes = Owes,
        BeforeCap = BeforeCap,
        Whole = Whole,
        Unrounded = Unrounded,
        AfterRounding = AfterRounding,
    };

    /// <summary>The fee schedule amount for the line, units included.</summary>
    public void Found(TraceValue fee) => Fee = Running = fee;

    /// <summary>There is no fee schedule amount, or it does not stand.</summary>
    public void Unavailable(Reason reason)
    {
        FeeGap ??= reason;
        Fee = Running = null;
        Trace.Clear();
    }

    /// <summary>The fee schedule amount stands, but nothing after it can be worked out.</summary>
    public void Incomplete(Reason reason)
    {
        AllowedGap ??= reason;
        Running = null;
    }

    /// <summary>
    /// The amount differs between combinations of setting and status: nothing worked out from it in one stands, such as
    /// the limiting charge or the amount the charge is compared with.
    /// </summary>
    internal void Depends(Reason reason)
    {
        Incomplete(reason);
        Unsettle(reason);
        Ceiling = null;
    }

    /// <summary>Why the charge is not compared, when the amount stands but what it is compared with does not.</summary>
    internal Reason? Unsettled { get; private set; }

    /// <summary>
    /// The amount is the same in every combination of setting and status, but the amount before the charge cap or the
    /// limiting charge is not: the charge review and the limiting charge do not stand.
    /// </summary>
    internal void Unsettle(Reason reason)
    {
        Unsettled = reason;
        (BeforeCap, LimitingCharge) = (null, null);
        _labels.RemoveAll(l => l.Code == ReasonCodes.LimitingCharge);
    }

    /// <summary>A verified rule says Medicare pays nothing for the line (PS-08). That is a known $0, not a missing amount.</summary>
    /// <param name="packaged">
    /// Whether a facility's payment for other services covers the line: the patient's share of that payment is then the
    /// whole of it, and the line adds nothing (42 CFR 419.2(b) and 416.164(a)).
    /// </param>
    public void NotPaid(Reason reason, bool packaged = false)
    {
        Packaged = packaged;
        PaysNothing = reason;
        Running = null;
    }

    public void Label(Reason reason)
    {
        if (!_labels.Contains(reason))
        {
            _labels.Add(reason);
        }
    }

    public void Check(string rule, CheckStatus status, Reason? reason = null, params AmountKind[] affects) =>
        _checks.Add(new CheckResult(rule, status, reason is null ? [] : [reason], affects));

    internal void Check(CheckResult check) => _checks.Add(check);

    /// <summary>
    /// What a line never says and nothing on the worksheet answers, taken as usual: listed with the estimate's assumptions
    /// rather than as something to look at, which it would be on every line (RES-06). The check still says it was skipped.
    /// </summary>
    public void Assume(string rule, string what)
    {
        var reason = new Reason(ReasonCodes.Assumes, ("what", what));
        Label(reason);
        Check(rule, CheckStatus.Skipped, reason);
    }

    private Dictionary<string, (Reason Reason, CheckStatus Status)>? _unseen;

    /// <summary>
    /// What an adjustment could not see or do for this line, such as a line of another claim it could not rank: its check
    /// then has this reason and status, partially checked unless said, instead of checked.
    /// </summary>
    internal void Unseen(string rule, Reason reason, CheckStatus status = CheckStatus.PartiallyChecked) => (_unseen ??= [])[rule] = (reason, status);

    internal (Reason Reason, CheckStatus Status)? UnseenBy(string rule) => _unseen?.TryGetValue(rule, out var unseen) == true ? unseen : null;

    /// <summary>
    /// A coding edit denies the line (ENG-10): Medicare allows nothing for it, and the patient cannot be billed for it
    /// (Medicare NCCI Policy Manual, introduction). The fee schedule amount stands.
    /// </summary>
    /// <param name="edit">The published value that decides it, for the trace.</param>
    internal void Deny(string rule, Reason reason, TraceValue edit)
    {
        Denied = reason;
        AllowedGap = null;
        var share = new TraceValue("Share allowed after a denial", 0, new StatedByRule(rule), ValueFormat.Percent);
        Running = Trace.Add(rule, "Allowed amount after the edit", Operation.Multiply, [Running ?? Fee!, share], facts: [new TraceFact(edit.Name, edit.ToString(), edit.Source)]);
        Label(reason);
    }

    /// <summary>
    /// A modifier on the line denies it (<see cref="CoverageModifiers"/>): Medicare allows nothing for it, whether or not it
    /// has a rate.
    /// </summary>
    internal void Deny(Reason reason, Owes owes)
    {
        (Denied, Owes, PaysNothing, AllowedGap) = (reason, owes, null, null);
        const string rule = CommonRules.CoverageModifiers;
        Running = Fee is { } fee
            ? Trace.Add(rule, "Allowed amount after the denial", Operation.Multiply, [Running ?? fee, new TraceValue("Share allowed after a denial", 0, new StatedByRule(rule), ValueFormat.Percent)])
            : Trace.Add(rule, "Allowed amount after the denial", Operation.Take, [new TraceValue("Allowed on a denied line", 0, new StatedByRule(rule))]);
        if (Fee is null)
        {
            FeeGap = reason;
        }

        Label(reason);
        Check(rule, CheckStatus.Checked);
    }

    public void Reference(ReferenceAmount amount) => _references.Add(amount);

    /// <summary>Replaces the running amount with another one, such as the rate of an APC that pays the line instead.</summary>
    public void Replace(string rule, string name, TraceValue by, IReadOnlyList<TraceFact>? facts = null)
    {
        if (Running is not null)
        {
            Running = Trace.Add(rule, name, Operation.Take, [by], facts: facts);
        }
    }

    /// <summary>The running amount worked out again, by steps already in the trace.</summary>
    internal void Becomes(TraceValue value) => Running = Running is null ? null : value;

    /// <summary>Applies an operation to the running amount.</summary>
    public void Change(string rule, string name, Operation operation, TraceValue by, bool round = false, IReadOnlyList<TraceFact>? facts = null)
    {
        if (Running is not null)
        {
            Running = Trace.Add(rule, name, operation, [Running, by], round, facts);
        }
    }
}
