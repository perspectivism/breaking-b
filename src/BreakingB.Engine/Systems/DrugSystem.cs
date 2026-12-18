using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>Part B drugs (PS-ASP). See docs/payment-systems/part-b-drugs.md.</summary>
public sealed class DrugSystem : PaymentSystem
{
    internal const string Coinsurance = "part-b-drugs.coinsurance";
    internal const string Insulin = "part-b-drugs.insulin";
    internal const string LesserOf = "part-b-drugs.lesser-of";
    internal const string Limit = "part-b-drugs.limit";
    internal const string Modifiers = "part-b-drugs.modifiers";
    internal const string NotPayable = "part-b-drugs.not-payable";

    // HCPCS pricing indicator.
    private const string PricedAsDrug = "51";

    private const string OneMonth = "JK";
    private const string ThreeMonths = "JL";

    private static readonly DateOnly CoinsurancePublished = new(2023, 4, 1);

    // For a from date of service in May or June 2023, before the monthly limit began, suppliers billed a month of
    // insulin or less, with JK; CMS returned a claim with JL, or with neither, as unprocessable (CR 13014).
    private static readonly DateOnly OneMonthOnlyFrom = new(2023, 5, 1);
    private static readonly DateOnly OneMonthOnlyUntil = new(2023, 7, 1);

    // Insulin for an insulin pump.
    private static readonly FrozenSet<string> InsulinCodes = new[] { "J1811", "J1813", "J1817" }.ToFrozenSet();

    // JW marks a discarded amount, which pays like the rest, and JZ that nothing was discarded.
    private const string Discarded = "JW";
    private const string NoneDiscarded = "JZ";

    private static readonly FrozenSet<string> KnownModifiers = new[] { OneMonth, ThreeMonths, Discarded, NoneDiscarded }.ToFrozenSet();

    // From this date of service, a claim that does not use JW and JZ as CMS describes may be returned unprocessed (JW and
    // JZ FAQ, answers 5 and 13).
    private static readonly DateOnly ModifiersEnforced = new(2023, 10, 1);

    public override string Id => "part-b-drugs";

    // Payment limits are national, so no location is needed.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs", "part-b-drugs"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new ChargeCap(LesserOf, 1, "Lesser of the charge and the payment limit")];

    // Insulin for a pump is supplied as durable medical equipment and billed to a DME MAC (MLN4443820), which tests claims
    // against the DME supplier MUEs (NCCI Policy Manual, introduction); other drugs, against the practitioner edits.
    protected override IReadOnlyList<string> OtherDatasets { get; } = ["ncci-mue-dme-supplier"];

    public override EditSetting? EditSettingOf(LineContext line) => InsulinCodes.Contains(line.Line.Code) ? Engine.EditSetting.Supplier : EditSetting;

    // A supplier can bill other drugs to a DME MAC as well, such as immune globulin given at home (MLN3191598).
    public override EditSetting? OtherEditSetting(LineContext line) => InsulinCodes.Contains(line.Line.Code) ? null : Engine.EditSetting.Supplier;

    // From February 1, 2001, "payment for any drug or biological covered under Part B of Medicare may be made only on an
    // assignment-related basis" (chapter 17, 50).
    public override bool AssignmentRequired => true;

    public override bool Applies(LineContext line)
    {
        // In an ASC, a drug on its lists is paid to the ASC with the procedure (chapter 14, 40), not as a Part B drug.
        if (line.Line.Setting == AscSystem.Setting && AscSystem.Lists(line))
        {
            return false;
        }

        // In a hospital outpatient department, a drug the OPPS pays is the hospital's (status indicators G and K).
        if (OppsSystem.Pays(line))
        {
            return false;
        }

        // A drug CMS does not list, the contractor prices.
        var code = line.Line.Code;
        return line.Code?.Pricing == PricedAsDrug || (line.Data.Drugs.On(line.Day) is { } release ? Lists(release) : line.Data.Drugs.Releases.Any(Lists));

        bool Lists(Served<DrugRelease> r) => r.Data.Limits.ContainsKey(code) || r.Data.NotPayable.ContainsKey(code);
    }

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (line.Data.Drugs.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.Drugs, line.Day));
            return null;
        }

        if (release.Data.NotPayable.TryGetValue(line.Line.Code, out var listed))
        {
            draft.Trace.Add(NotPayable, "Estimated Medicare payment", Operation.Take, [new TraceValue("On CMS's list of drugs not payable", 0, Source(line, release, listed, "code"))]);
            draft.NotPaid(new Reason(ReasonCodes.DrugNotPayable));
            return null;
        }

        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return null;
        }

        if (release.Data.Limits.GetValueOrDefault(line.Line.Code) is not { Limit: { } limit } drug)
        {
            draft.Unavailable(new Reason(ReasonCodes.ContractorPriced));
            return null;
        }

        draft.Geography = Geography.Uniform;
        draft.RateSource = line.Data.Drugs.Rate(release, line.Day);
        IReadOnlyList<TraceFact> facts = drug.Dosage is null ? [] : [new TraceFact("One unit", drug.Dosage, Source(line, release, drug.Row, "dosage"))];
        return draft.Trace.Add(Limit, "Amount for one unit", Operation.Take, [new TraceValue("Payment limit", limit, Source(line, release, drug.Row, "payment_limit"))], facts: facts);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        // A supplied rate replaces only the rate (ENG-13): a part of a unit is still not priced.
        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return;
        }

        draft.Found(draft.Trace.Add(Limit, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));
        if (Unsaid(line) is { } missing)
        {
            draft.Incomplete(missing);
        }
    }

    public override void Check(LineContext line, Draft draft)
    {
        // The monthly insulin limit is the patient's, across every claim of the month (ADJ-06): the lines entered share it,
        // but what earlier claims drew is not seen, and an uploaded file's earlier claims carry no amounts (EDI-14).
        // A three-month supply is for its month and the two after it (CR 13014.5), on this line and on the others.
        if (Supply(line) is { } supply)
        {
            var day = line.Line.DateOfService;
            var months = Months(day, supply.Months);
            var claims = line.Linked
                .Where(l => InsulinCodes.Contains(l.Code) && Months(l.DateOfService, l.Modifiers.Contains(ThreeMonths) ? 3 : 1).Overlaps(months))
                .Select(l => l.Claim).Distinct().Order().ToList();
            var named = supply.Months == 1 ? Month(day) : $"{Month(day)} to {Month(day.AddMonths(supply.Months - 1))}";
            Reason[] reasons = claims.Count == 0
                ? [new Reason(ReasonCodes.RequiresClaimHistory)]
                : [new Reason(ReasonCodes.InsulinLimitShared, ("claims", claims.Count == 1 ? $"Claim {claims[0]}" : $"Claims {string.Join(", ", claims)}"), ("month", named)), new Reason(ReasonCodes.RequiresClaimHistory)];
            draft.Check(new CheckResult(Insulin, CheckStatus.PartiallyChecked, reasons, [AmountKind.MedicarePayment, AmountKind.PatientResponsibility]));
        }

        var unknown = line.Line.Modifiers.Where(m => !KnownModifiers.Contains(m)).Distinct().ToList();
        if (unknown.Count == 0)
        {
            draft.Check(Modifiers, CheckStatus.Checked);
        }
        else
        {
            draft.Check(Modifiers, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"payment rules for modifier {string.Join(", ", unknown)}")), Draft.AfterFee);
        }
    }

    public override CostShare CostShare(LineContext line)
    {
        var share = base.CostShare(line);
        var release = line.Data.Drugs.On(line.Day);
        var drug = release?.Data.Limits.GetValueOrDefault(line.Line.Code);
        if (drug?.Coinsurance is { } published)
        {
            // Nothing else has no coinsurance than preventive drugs, which have no deductible either.
            share = new CostShare(published > 0, new TraceValue("Coinsurance", published, Source(line, release!, drug.Row, "coinsurance_percent"), ValueFormat.Percent));
        }
        else if (line.Day >= CoinsurancePublished && (release is null || drug is not null))
        {
            share = share with { Unknown = release is null ? line.Data.Missing(line.Data.Drugs, line.Day) : new Reason(ReasonCodes.NoDataForDate, ("source", "Coinsurance"), ("date", Reason.Day(line.Day))) };
        }

        return Supply(line) is { } supply ? share with { Deductible = false, Cap = new CoinsuranceCap(Insulin, new TraceValue("Most for a month of insulin", supply.Monthly.Value, new PolicySource(supply.Monthly)), supply.Months, Monthly: true) } : share;
    }

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        if (line.Data.Drugs.On(line.Day) is { } release && release.Data.Limits.GetValueOrDefault(line.Line.Code) is { Dosage: { } dosage } drug)
        {
            yield return new InputNeed("units", false, $"One unit is {dosage}. Assumed to be 1.", [])
            {
                Rule = Limit,
                Indicator = new TraceFact("One unit", dosage, Source(line, release, drug.Row, "dosage")),
            };
        }

        if (Unsaid(line) is not null)
        {
            yield return OneMonthOnly(line)
                ? new InputNeed("modifiers", true, "For May or June 2023, CMS accepted insulin for a pump only as a month or less, with this modifier.", [OneMonth]) { Rule = Insulin }
                : new InputNeed("modifiers", true, "Whether the insulin is for one month or three changes what the patient pays.", [OneMonth, ThreeMonths]) { Rule = Insulin };
        }
    }

    public override Reason? Refuses(SuppliedRate rate, LineContext line) =>
        base.Refuses(rate, line) ?? (Applies(line) ? null : new Reason(ReasonCodes.RateMismatch, ("what", "payment system")));

    private static RowSource Source(LineContext line, Served<DrugRelease> release, FileRow row, string field) => line.Data.Drugs.Source(release, row, field, line.Day);

    // Why a line has no price whatever its rate. Units are multiples of the dosage, rounded up (Claims Processing Manual, chapter 17, 10 and 70).
    private static Reason? NotPriced(LineContext line) =>
        !decimal.IsInteger(line.Units) ? new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", "round it up to a whole unit"), ("field", "units"))
        : OneMonthOnly(line) && line.Line.Modifiers.Contains(ThreeMonths)
            ? new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {ThreeMonths}"), ("problem", $"for May or June 2023, insulin for a pump is billed a month or less at a time, with {OneMonth}; CMS returns a claim with {ThreeMonths} as unprocessable"), ("field", "modifiers"))
        : Waste(line, line.Claim, l => l.Units is not { } units || decimal.IsInteger(units));

    /// <summary>
    /// JW reports a discarded amount and JZ attests that none was discarded, so one line cannot have both; a discarded
    /// amount is billed on its own line beside one for the amount given, with the same code and neither modifier, or from
    /// October 1, 2023 the claim is returned unprocessed (JW and JZ FAQ, answers 1, 2, 5, 15 and 16). A line refused for
    /// its units bills no amount given; a line held out of an uploaded claim is still on it (EDI-07).
    /// </summary>
    internal static Reason? Waste(LineContext line, IEnumerable<LineRequest> claim, Func<LineRequest, bool> billable)
    {
        var modifiers = line.Line.Modifiers;
        return modifiers.Contains(Discarded) && modifiers.Contains(NoneDiscarded) ? new Reason(ReasonCodes.ModifiersConflict, ("modifiers", $"{Discarded} and {NoneDiscarded}"), ("field", "modifiers"))
            : modifiers.Contains(Discarded) && line.Line.DateOfService >= ModifiersEnforced
                && !claim.Any(l => Given(l.Code, l.Modifiers) && billable(l)) && !line.HeldOut.Any(l => Given(l.Code, l.Modifiers))
                ? new Reason(ReasonCodes.DiscardedDrugUnpaired, ("code", line.Line.Code), ("field", "modifiers"))
            : null;

        bool Given(string code, IReadOnlyList<string> others) => code == line.Line.Code && !others.Contains(Discarded) && !others.Contains(NoneDiscarded);
    }

    /// <summary>The modifiers that report a discarded amount of a drug, or attest that none was discarded.</summary>
    internal static bool IsWaste(string modifier) => modifier is Discarded or NoneDiscarded;

    private static HashSet<(int Year, int Month)> Months(DateOnly day, int count) =>
        [.. Enumerable.Range(0, count).Select(day.AddMonths).Select(d => (d.Year, d.Month))];

    private static string Month(DateOnly day) => day.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static bool OneMonthOnly(LineContext line) =>
        InsulinCodes.Contains(line.Line.Code) && line.Line.DateOfService >= OneMonthOnlyFrom && line.Line.DateOfService < OneMonthOnlyUntil;

    // What a pump's insulin line is missing to say how long it is for, where CMS requires it (CR 13014); null otherwise.
    private static Reason? Unsaid(LineContext line) =>
        OneMonthOnly(line)
            ? line.Line.Modifiers.Contains(OneMonth) ? null : new Reason(ReasonCodes.MissingInput, ("input", $"modifier {OneMonth} for a month of insulin or less"), ("field", "modifiers"))
            : Supply(line)?.Missing;

    // How many months of insulin a line is for, or what is missing to say; null when its coinsurance has no limit.
    private static (int Months, PolicyParameter Monthly, Reason? Missing)? Supply(LineContext line)
    {
        if (!InsulinCodes.Contains(line.Line.Code) || line.Data.Policy.Find(Policy.InsulinCoinsurance, line.Day) is not { } monthly)
        {
            return null;
        }

        return (line.Line.Modifiers.Contains(OneMonth), line.Line.Modifiers.Contains(ThreeMonths)) switch
        {
            (true, false) => (1, monthly, null),
            (false, true) => (3, monthly, null),
            _ => (1, monthly, new Reason(ReasonCodes.MissingInput, ("input", $"modifier {OneMonth} for a month of insulin or less, or {ThreeMonths} for three months"), ("field", "modifiers"))),
        };
    }
}
