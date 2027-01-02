namespace BreakingB.Engine;

/// <summary>One line, and the data to price it with.</summary>
public sealed record LineContext(LineRequest Line, DateBasis Basis, Snapshot Data)
{
    /// <summary>The day whose data applies.</summary>
    public DateOnly Day => Basis.Day;

    public decimal Units => Line.Units ?? 1;

    /// <summary>Every line of the request, as entered, the line among them: a claim's other services (EDI-07).</summary>
    public IReadOnlyList<LineRequest> Claim { get; init; } = [];

    /// <summary>In an uploaded file, the lines of earlier claims for the same patient and billing provider (EDI-14).</summary>
    public IReadOnlyList<LinkedLine> Linked { get; init; } = [];

    /// <summary>In an uploaded file, the claim's lines held out of pricing: on the claim, never priced (EDI-07).</summary>
    public IReadOnlyList<HeldLine> HeldOut { get; init; } = [];

    /// <summary>
    /// Whether it is what a hospital bills of a service the physician fee schedule pays it for (<see cref="PaymentSystem.Parts"/>):
    /// what was entered about the clinician is not in <see cref="Line"/> then.
    /// </summary>
    public bool ForHospital { get; init; }

    /// <summary>The component billed where a facility and a clinician each bill theirs, and the line names neither.</summary>
    public ServiceComponent Component { get; init; }

    /// <summary>The code, as the code set for <see cref="Day"/> has it.</summary>
    public CodeEntry? Code => Data.Codes.On(Day)?.Data.Codes.GetValueOrDefault(Line.Code);

    /// <summary>The units, for a trace.</summary>
    public TraceValue UnitsValue => new("Units", Units, new EntrySource("units"), ValueFormat.Number);
}

/// <summary>What part of a service with a technical and a professional component is billed.</summary>
public enum ServiceComponent
{
    /// <summary>As the line's modifiers say: both, or the one they name.</summary>
    AsEntered,

    /// <summary>The test itself: the equipment, the staff and the supplies.</summary>
    Technical,

    /// <summary>The clinician's reading of the results.</summary>
    Professional,
}

/// <summary>How one Medicare payment system pays (ENG-03).</summary>
public abstract class PaymentSystem
{
    public abstract string Id { get; }

    /// <summary>The datasets of its base amount inputs (ENG-11): without one for a date, it prices nothing on it.</summary>
    public abstract IReadOnlyList<string> BaseDatasets { get; }

    /// <summary>What changes a line's running amount, after the fee: reductions, caps and rules across lines.</summary>
    public virtual IReadOnlyList<Adjustment> Adjustments => [];

    /// <summary>The NCCI edit tables its claims are tested against (ENG-10); null for none.</summary>
    public virtual EditSetting? EditSetting => Engine.EditSetting.Practitioner;

    /// <summary>The NCCI edit tables a line's claim is tested against: its system's, unless the line goes to another contractor.</summary>
    public virtual EditSetting? EditSettingOf(LineContext line) => EditSetting;

    /// <summary>
    /// The setting whose MUEs the line is held to if it is billed to another contractor than the one EditSettingOf takes,
    /// which the request does not say; null when there is none.
    /// </summary>
    public virtual EditSetting? OtherEditSetting(LineContext line) => null;

    /// <summary>
    /// Who is paid for a line at a facility with a claim of its own; null in any other setting, where one claim is priced
    /// (PS-04). A hospital bills its outpatients' laboratory tests, drugs, prosthetics and ambulance trips beside its OPPS
    /// services (chapter 4, 10.1 and 10.1.1, status indicator A). At an ASC, equipment, laboratory tests and ambulance trips
    /// are a supplier's, which the ASC may itself enroll as (chapter 14, 10.3 and 10.4).
    /// </summary>
    public virtual Payee? PayeeOf(LineContext line) => line.Line.Setting switch
    {
        AscSystem.Setting => Payee.Supplier,
        OppsSystem.Setting => Payee.Facility,
        _ => null,
    };

    /// <summary>
    /// The datasets beyond its base amount inputs and edit tables that some of its lines read (ENG-11 tiers 2 and 3),
    /// such as a hospital's wage index or a shortage area's bonus.
    /// </summary>
    protected virtual IReadOnlyList<string> OtherDatasets => [];

    /// <summary>
    /// Every dataset it reads, so that one load brings all of them for a date (ING-23, ADR 0045): the code set, which
    /// every line is checked against first, included.
    /// </summary>
    public IReadOnlyList<string> Datasets =>
        [.. BaseDatasets.Append("hcpcs").Concat(OtherDatasets).Concat(EditDatasets(EditSetting)).Distinct().Order(StringComparer.Ordinal)];

    // CMS publishes PTP and add-on code edits for practitioners, ASCs and hospitals; DME MACs use only their MUEs (CodingEdits).
    private static string[] EditDatasets(EditSetting? setting) => setting switch
    {
        Engine.EditSetting.Practitioner or Engine.EditSetting.AmbulatorySurgicalCenter => ["ncci-add-on", "ncci-mue-practitioner", "ncci-ptp-practitioner"],
        Engine.EditSetting.OutpatientHospital => ["ncci-add-on", "ncci-mue-outpatient-hospital", "ncci-ptp-outpatient-hospital"],
        Engine.EditSetting.Supplier => ["ncci-mue-dme-supplier"],
        _ => [],
    };

    /// <summary>When the method of calculating changed or will change (ENG-12).</summary>
    public virtual IReadOnlyList<MethodChange> MethodChanges => [];

    /// <summary>The days on which its own data changes, beyond the snapshot's.</summary>
    public virtual IEnumerable<DateOnly> Changes => [];

    /// <summary>Whether it pays for the code. Without data for the day, whether it does on any other.</summary>
    public abstract bool Applies(LineContext line);

    /// <summary>
    /// What it pays for of a line it applies to, each part billed on a claim of its own and priced apart (PS-04): the line
    /// itself, unless a facility and a clinician each bill a part of it.
    /// </summary>
    public virtual IReadOnlyList<LineContext> Parts(LineContext line) => [line];

    /// <summary>
    /// Whether it decides on Level I modifiers itself, from its own files and confirmed rules (ADR 0021). Elsewhere a line
    /// with one is unpriced until an Admin confirms its rule.
    /// </summary>
    public virtual bool ReadsLevelOneModifiers => false;

    /// <summary>
    /// The roles whose confirmed modifiers change none of its rates: the one for a distinct service answers a code pair
    /// edit (MLN1783722), and the edits read it.
    /// </summary>
    protected virtual IReadOnlyList<string> NeutralRoles { get; } = [PaymentModifierRoles.DistinctService];

    /// <summary>Whether an Admin confirmed the modifier for a role that changes none of its rates.</summary>
    internal bool IsNeutral(LineContext line, string modifier) => PaymentModifierRoles.Listed(line.Data, modifier, [.. NeutralRoles]);

    /// <summary>Whether only the code pair edits read the modifier: XE, XP, XS or XU, or a confirmed one that changes no rate.</summary>
    protected bool OnlyForEdits(LineContext line, string modifier) => CodingEdits.BypassFromEither.Contains(modifier) || IsNeutral(line, modifier);

    /// <summary>Records the check of the line's modifiers: those no rule here reads, and that are not known to change nothing, are named.</summary>
    /// <param name="rule">The system's rule for modifiers.</param>
    /// <param name="unread">The modifiers the system itself does not read.</param>
    protected void CheckModifiers(string rule, LineContext line, Draft draft, IEnumerable<string> unread)
    {
        if (CoverageModifiers.Expected(this, line.Line) is { } expected)
        {
            draft.Label(expected);
        }

        var unknown = unread.Where(m => !CoverageModifiers.Reads(this, m)).Distinct().ToList();
        if (unknown.Count == 0)
        {
            draft.Check(rule, CheckStatus.Checked);
        }
        else
        {
            draft.Check(rule, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"payment rules for modifier {string.Join(", ", unknown)}")), Draft.AfterFee);
        }
    }

    /// <summary>Whether the modifier names the hospital's off-campus department, which changes nothing this system pays a hospital (chapter 4, 20.6.12).</summary>
    protected static bool NamesDepartment(LineContext line, string modifier) => line.Line.Setting == OppsSystem.Setting && OppsModifiers.NamesDepartment(modifier);

    /// <summary>What a critical access hospital is paid its reasonable cost for, where that is what this system pays others for (chapter 4, 250.2); null when it is paid as others are.</summary>
    public virtual string? PaidAtCost => null;

    /// <summary>Whether the line's units change its amount; when not, no default for them is assumed.</summary>
    public virtual bool UsesUnits(LineContext line) => true;

    /// <summary>Whether a line's units, where they change its amount, are minutes.</summary>
    public virtual bool CountsMinutes => false;

    /// <summary>Whether every claim for the line is paid as assigned, so assignment is no assumption.</summary>
    public virtual bool AssignmentRequired(LineContext line) => false;

    /// <summary>
    /// Whether a claim that is not assigned lets the biller collect more from the patient than Medicare allows: not where
    /// assignment is required, nor from a hospital's or a surgical center's patient.
    /// </summary>
    public virtual bool MayCollectMore(LineContext line) => !AssignmentRequired(line) && !CriticalAccess.At(line);

    /// <summary>Why it cannot say whether it pays for the code, if it cannot.</summary>
    public virtual Reason? NoData(LineContext line) => null;

    /// <summary>
    /// The setting entered, as it names it; none for a system whose rates have no setting, so a rate supplied for it
    /// fits a line in any setting (ENG-13).
    /// </summary>
    public virtual string? EnteredSetting(LineContext line) => Settings(line) is [null] ? null : line.Line.Setting;

    /// <summary>The settings it pays differently for, when none is entered. They exclude each other (PS-04).</summary>
    public virtual IReadOnlyList<string?> Settings(LineContext line) => [null];

    /// <summary>
    /// Whether the clinician is a qualifying APM participant, for each estimate it gives when that changes the amount
    /// and is unknown (ADJ-10); null when it does not matter. They exclude each other like settings.
    /// </summary>
    public virtual IReadOnlyList<bool?> Qualifying(LineContext line) => [null];

    /// <summary>The rate for one unit. Null after telling the draft why there is none, or that Medicare pays nothing.</summary>
    public abstract TraceValue? FindRate(LineContext line, Draft draft);

    /// <summary>Why a facility's service billed in part of a unit has no price: each unit is one time it was performed.</summary>
    protected static Reason? PartOfService(LineContext line) =>
        decimal.IsInteger(line.Units) ? null : new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", "each unit is one service, so it must be a whole number"), ("field", "units"));

    /// <summary>The fee schedule amount from the rate, whoever published or supplied it.</summary>
    public abstract void Calculate(LineContext line, Draft draft, TraceValue rate);

    /// <summary>Reports the checks that apply, run or not (EXP-08). Adjustments and edits report themselves.</summary>
    public virtual void Check(LineContext line, Draft draft)
    {
    }

    /// <summary>The share of the allowed amount the patient pays, and whether the deductible applies (ADJ-06).</summary>
    public virtual CostShare CostShare(LineContext line) =>
        new(true, line.Data.Policy.Find(Policy.Coinsurance, line.Day) is { } standard ? new TraceValue("Coinsurance", standard.Value, new PolicySource(standard), ValueFormat.Percent) : null);

    /// <summary>
    /// Whether Medicare takes the deductible of one claim first from the line with the largest coinsurance share, whatever
    /// its date, and before the lines of every other system (ADJ-07).
    /// </summary>
    public virtual bool DeductibleByShare => false;

    /// <summary>
    /// What changes Medicare's payment alone, after the deductible and coinsurance and before sequestration, in order
    /// (ADJ-04). The patient's share stays as it was.
    /// </summary>
    public virtual IEnumerable<PaymentFactor> PaymentFactors(Draft draft) => [];

    /// <summary>What Medicare pays apart from the claim, as a share of its payment (ADJ-03). Never in a total.</summary>
    public virtual IEnumerable<BonusRule> Bonuses(Draft draft) => [];

    /// <summary>The inputs that matter for the line, beyond those that always do (ENG-06).</summary>
    public virtual IEnumerable<InputNeed> Inputs(LineContext line) => [];

    /// <summary>Why a supplied rate does not fit the line, if it does not (ENG-13).</summary>
    public virtual Reason? Refuses(SuppliedRate rate, LineContext line) =>
        rate.Represents != SuppliedRate.PerUnit ? new Reason(ReasonCodes.RateMismatch, ("what", "type of amount"))
        : rate.Setting != EnteredSetting(line) ? new Reason(ReasonCodes.RateMismatch, ("what", "setting"))
        : rate.State is not null && rate.State != line.Line.State ? new Reason(ReasonCodes.RateMismatch, ("what", "state"))
        : null;
}

/// <param name="Rule">Its ID in the <see cref="RuleCatalog"/>.</param>
/// <param name="Name">What the step gives.</param>
public sealed record PaymentFactor(string Rule, string Name, TraceValue Factor);

/// <param name="Rule">Its ID in the <see cref="RuleCatalog"/>.</param>
/// <param name="Label">What it is, or why its amount is unknown.</param>
/// <param name="Share">Of Medicare's payment; null when the amount is unknown.</param>
/// <param name="Facts">What makes the line earn it, such as the row that lists the place.</param>
public sealed record BonusRule(string Rule, Reason Label, TraceValue? Share, IReadOnlyList<TraceFact>? Facts = null);

/// <param name="Deductible">Whether the deductible applies, or may when <paramref name="Unknown"/>.</param>
/// <param name="Coinsurance">Null when the parameter is missing for the date.</param>
/// <param name="Cap">The most the coinsurance can be.</param>
/// <param name="Unknown">Why the patient's share is unknown, if it is.</param>
/// <param name="Label">What to say about the patient's share, if it is not the standard one.</param>
/// <param name="IfMet">Whether <paramref name="Unknown"/> is only about the deductible, so nothing is unknown once it is met.</param>
/// <param name="Daily">The limit the line's coinsurance shares with the other lines of its date of service.</param>
public sealed record CostShare(bool Deductible, TraceValue? Coinsurance, CoinsuranceCap? Cap = null, Reason? Unknown = null, Reason? Label = null, bool IfMet = false, DailyLimit? Daily = null)
{
    /// <summary>Where the line stands for the deductible of its claim, where CMS ranks the lines (ADJ-07); null where it does not.</summary>
    public DeductibleRank? Rank { get; init; }
}

/// <summary>A line's place in the order Medicare takes one hospital claim's deductible in: the largest share first, then the lowest APC number.</summary>
/// <param name="Share">The national copayment's share of the APC's rate.</param>
public sealed record DeductibleRank(decimal Share, int Apc);

/// <summary>
/// A limit on what the patient's coinsurance for blood adds on a day to that of its most costly procedure or visit.
/// </summary>
/// <param name="Rule">Its ID in the <see cref="RuleCatalog"/>.</param>
/// <param name="Most">For the day, in dollars.</param>
/// <param name="Blood">Whether the line is for blood, whose coinsurance is cut; otherwise it is a procedure or a visit, whose coinsurance counts first.</param>
public sealed record DailyLimit(string Rule, TraceValue Most, bool Blood);

/// <param name="Rule">Its ID in the <see cref="RuleCatalog"/>.</param>
/// <param name="Each">For one of what it limits, such as a month or a service, in dollars.</param>
/// <param name="Count">How many the line is for.</param>
/// <param name="Counted">What it limits, as the trace names how many there are.</param>
/// <param name="Field">The input the count comes from.</param>
/// <param name="Monthly">Whether the lines of a calendar month share the limit, the first processed drawing on it first.</param>
public sealed record CoinsuranceCap(string Rule, TraceValue Each, int Count, string Counted = "Months", string Field = "modifiers", bool Monthly = false);

/// <param name="From">The first date of service it applies to.</param>
/// <param name="Implemented">Whether this version can calculate the new method.</param>
public sealed record MethodChange(DateOnly From, string What, bool Implemented);

/// <summary>Changes the running amount of one line, or of lines it links. Exactly one applies at each position.</summary>
public abstract class Adjustment
{
    /// <summary>Its ID in the <see cref="RuleCatalog"/>.</summary>
    public abstract string Rule { get; }

    /// <summary>Its place in the system's order.</summary>
    public abstract int Position { get; }

    public virtual DateRange Dates => new(DateOnly.MinValue, DateOnly.MaxValue);

    /// <summary>The rules at the same position that it never applies together with.</summary>
    public virtual IReadOnlyList<string> Excludes => [];

    /// <summary>
    /// Which lines it links: those with the same key, by the scope CMS documents. A null key means it
    /// does not apply.
    /// </summary>
    /// <param name="encounter">Every line of the encounter in the same payment system, whatever its setting or status.</param>
    public abstract string? Link(LineContext line, IReadOnlyList<LineContext> encounter);

    /// <summary>What it lacks to apply, if anything.</summary>
    public virtual Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) => null;

    /// <summary>What is not entered and could make it apply, if anything. It is taken not to, and reported as not checked.</summary>
    public virtual Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) => null;

    /// <summary>What it depends on and cannot see, if anything. It is then only partly checked.</summary>
    public virtual Reason? Unseen => null;

    /// <summary>Whether the line's amount is the same whatever the lines it is linked with come to, so it stands where one of them has none.</summary>
    public virtual bool StandsAlone(LineContext line) => false;

    /// <summary>Changes the running amounts, with a step in each trace.</summary>
    public virtual void Apply(IReadOnlyList<Draft> linked)
    {
    }

    /// <summary>The same, for a rule that reads lines it does not link.</summary>
    /// <param name="encounter">As for <see cref="Link"/>.</param>
    public virtual void Apply(IReadOnlyList<Draft> linked, IReadOnlyList<LineContext> encounter) => Apply(linked);
}

/// <summary>The lesser of the charge and the running amount (ADJ-09). A charge of zero caps nothing (CHG-02).</summary>
/// <param name="name">What the step gives, as the rule is named.</param>
/// <param name="otherSide">
/// For a payment system that pays both sides of a bilateral procedure on the lesser of their total charge and its amount,
/// the line for the other side, if any.
/// </param>
public sealed class ChargeCap(string rule, int position, string name = "Lesser of the charge and the fee schedule amount", Func<LineContext, IReadOnlyList<LineContext>, LineContext?>? otherSide = null) : Adjustment
{
    public override string Rule => rule;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => line.Line.Charge > 0
        ? otherSide?.Invoke(line, encounter) is { Line.Charge: > 0 } other ? string.Join("|", new[] { line.Line.Id, other.Line.Id }.Order(StringComparer.Ordinal)) : line.Line.Id
        : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        var before = linked.ToDictionary(d => d, d => d.Running?.Value);
        foreach (var draft in linked)
        {
            draft.BeforeCap = before[draft];
            var charge = new TraceValue("Charge", draft.Line.Line.Charge!.Value, new EntrySource("charge"));
            if (linked.Count == 2 && linked.First(d => d != draft) is var other && before[other] is { } amount)
            {
                // Either side may use the other's charge above its amount, so the two together pay the lesser of the total
                // charge and the total amount.
                var spare = new TraceValue("Other side's charge above its amount", Math.Max(0, other.Line.Line.Charge!.Value - amount), new StatedByRule(rule));
                charge = draft.Trace.Add(rule, "Charge, with the other side's charge above its amount", Operation.Add, [charge, spare]);
            }

            draft.Change(rule, name, Operation.LesserOf, charge);
        }
    }
}
