namespace BreakingB.Engine;

/// <summary>An estimate while it is being worked out.</summary>
public sealed class Draft(PaymentSystem system, string? setting, LineContext line)
{
    internal static readonly AmountKind[] AfterFee = [AmountKind.Allowed, AmountKind.MedicarePayment, AmountKind.PatientResponsibility];

    private readonly List<Reason> _labels = [];
    private readonly List<CheckResult> _checks = [];
    private readonly List<ReferenceAmount> _references = [];

    public PaymentSystem System => system;

    public string? Setting => setting;

    public LineContext Line => line;

    public Trace Trace { get; } = new();

    /// <summary>The amount so far; null when unavailable.</summary>
    public TraceValue? Running { get; private set; }

    public Geography Geography { get; set; }

    public RateSource? RateSource { get; set; }

    internal TraceValue? Fee { get; private set; }

    internal Reason? FeeGap { get; private set; }

    internal Reason? AllowedGap { get; private set; }

    /// <summary>Why Medicare's payment is known to be zero.</summary>
    internal Reason? PaysNothing { get; private set; }

    /// <summary>Whether the charge was below what Medicare would have paid on.</summary>
    /// <summary>The amount a charge cap compared with the charge (CHG-01); null until one has.</summary>
    internal decimal? BeforeCap { get; set; }

    internal Amount? Medicare { get; set; }

    internal Amount? Patient { get; set; }

    internal IReadOnlyList<Reason> Labels => _labels;

    internal IReadOnlyList<CheckResult> Checks => _checks;

    internal IReadOnlyList<ReferenceAmount> References => _references;

    internal List<string> BeforeEdits { get; } = [];

    /// <summary>Whether the rate's part is settled: an amount, or a known zero.</summary>
    internal bool HasBase => Fee is not null || PaysNothing is not null;

    /// <summary>The reasons for whatever is unavailable.</summary>
    internal IEnumerable<Reason> Gaps => new[] { PaysNothing is null ? FeeGap : null, AllowedGap, Medicare?.Reason, Patient?.Reason }.OfType<Reason>();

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

    /// <summary>A verified rule says Medicare pays nothing for the line (PS-08). That is a known $0, not a missing amount.</summary>
    public void NotPaid(Reason reason)
    {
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

    public void Reference(ReferenceAmount amount) => _references.Add(amount);

    /// <summary>Applies an operation to the running amount.</summary>
    public void Change(string rule, string name, Operation operation, TraceValue by, bool round = false, IReadOnlyList<TraceFact>? facts = null)
    {
        if (Running is not null)
        {
            Running = Trace.Add(rule, name, operation, [Running, by], round, facts);
        }
    }
}
