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
    internal const string PharmacyFees = "part-b-drugs.pharmacy-fees";
    internal const string SeasonalVaccines = "part-b-drugs.seasonal-vaccines";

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

    // KX says that the documentation a coverage policy asks for is on file (HCPCS file); it changes no amount.
    private static readonly FrozenSet<string> KnownModifiers = new[] { OneMonth, ThreeMonths, Discarded, NoneDiscarded, "KX" }.ToFrozenSet();

    // From this date of service, a claim that does not use JW and JZ as CMS describes may be returned unprocessed (JW and
    // JZ FAQ, answers 5 and 13).
    private static readonly DateOnly ModifiersEnforced = new(2023, 10, 1);

    // The fees CMS sets for a pharmacy that supplies a drug, not for the drug (chapter 17, 80.7): what each is for, the
    // days it covers (none for the one-time fee after a transplant), and whether a claim can have more than one.
    private static readonly FrozenDictionary<string, PharmacyFee> Fees = new Dictionary<string, PharmacyFee>
    {
        ["G0333"] = new("inhalation", 30),
        ["Q0510"] = new("transplant", null),
        ["Q0511"] = new("first prescription", 30),
        ["Q0512"] = new("later prescription", null) { Several = true },
        ["Q0513"] = new("inhalation", 30),
        ["Q0514"] = new("inhalation", 90),
    }.ToFrozenDictionary();

    // The fee for a patient's first inhalation drugs.
    private const string FirstInhalation = "G0333";

    // A refill's fee is paid from 7 days before the last one's days end (chapter 17, 80.7).
    private const int RefillDays = 7;

    private sealed record PharmacyFee(string Kind, int? Days)
    {
        public bool Several { get; init; }
    }

    // A season's vaccine limits start on August 1, in the middle of a quarter whose file has the last season's.
    private const int SeasonMonth = 8;

    public override string Id => "part-b-drugs";

    // Chapter 17, 10, Drug Payment Methodology.
    public override string? PaidAtCost => "the drugs it gives";

    // Payment limits are national, so no location is needed.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs", "part-b-drugs"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new ChargeCap(LesserOf, 1, "Lesser of the charge and the payment limit")];

    // Insulin for a pump is supplied as durable medical equipment and billed to a DME MAC (MLN4443820), which tests claims
    // against the DME supplier MUEs (NCCI Policy Manual, introduction); other drugs, against the practitioner edits.
    protected override IReadOnlyList<string> OtherDatasets { get; } = ["ncci-mue-dme-supplier", "seasonal-vaccines"];

    // A critical access hospital's claim is held to the hospital tables (NCCI policy manual, chapter 1, V).
    public override EditSetting? EditSettingOf(LineContext line) =>
        IsSuppliers(line) ? Engine.EditSetting.Supplier : CriticalAccess.At(line) ? Engine.EditSetting.OutpatientHospital : EditSetting;

    // A supplier can bill other drugs to a DME MAC as well, such as immune globulin given at home (MLN3191598).
    public override EditSetting? OtherEditSetting(LineContext line) => IsSuppliers(line) || CriticalAccess.At(line) ? null : Engine.EditSetting.Supplier;

    // From February 1, 2001, "payment for any drug or biological covered under Part B of Medicare may be made only on an
    // assignment-related basis" (chapter 17, 50). A pharmacy's fee is not for a drug.
    public override bool AssignmentRequired(LineContext line) => !Fees.ContainsKey(line.Line.Code);

    public override bool Applies(LineContext line)
    {
        // In an ASC, a drug on its lists is paid to the ASC with the procedure (chapter 14, 40), not as a Part B drug.
        if (AscSystem.Takes(line))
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
        return Fees.ContainsKey(code) || line.Code?.Pricing == PricedAsDrug || line.Data.SeasonalVaccines.On(line.Day)?.Data.Limits.ContainsKey(code) == true || (line.Data.Drugs.On(line.Day) is { } release ? Lists(release) : line.Data.Drugs.Releases.Any(Lists));

        bool Lists(Served<DrugRelease> r) => r.Data.Limits.ContainsKey(code) || r.Data.NotPayable.ContainsKey(code);
    }

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (Fees.ContainsKey(line.Line.Code))
        {
            return FindFee(line, draft);
        }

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

        var (row, gap) = Find(line);
        if (gap is not null)
        {
            draft.Unavailable(gap);
            return null;
        }

        if (row is not { Drug.Limit: { } limit })
        {
            draft.Unavailable(new Reason(ReasonCodes.ContractorPriced));
            return null;
        }

        draft.Geography = Geography.Uniform;
        draft.RateSource = row.Dataset.Rate(row.Release, line.Day);
        var rule = row.Dataset == line.Data.SeasonalVaccines ? SeasonalVaccines : Limit;
        IReadOnlyList<TraceFact> facts = row.Drug.Dosage is null ? [] : [new TraceFact("One unit", row.Drug.Dosage, row.Source("dosage", line.Day))];
        return draft.Trace.Add(rule, "Amount for one unit", Operation.Take, [new TraceValue("Payment limit", limit, row.Source("payment_limit", line.Day))], facts: facts);
    }

    private static TraceValue? FindFee(LineContext line, Draft draft)
    {
        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return null;
        }

        if (line.Data.Policy.Find($"pharmacy-fee-{line.Line.Code.ToLowerInvariant()}", line.Day) is not { } fee)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "Pharmacy fees"), ("date", Reason.Day(line.Day))));
            return null;
        }

        draft.Geography = Geography.Uniform;
        return draft.Trace.Add(PharmacyFees, "Amount for one unit", Operation.Take, [new TraceValue("Fee", fee.Value, new PolicySource(fee))]);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        // A supplied rate replaces only the rate (ENG-13): a part of a unit is still not priced.
        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return;
        }

        draft.Found(draft.Trace.Add(Fees.ContainsKey(line.Line.Code) ? PharmacyFees : Limit, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));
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

        // Each fee is limited by what was paid before, such as one for a 30-day supply in 30 days, to any pharmacy.
        if (Fees.ContainsKey(line.Line.Code))
        {
            draft.Check(PharmacyFees, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.RequiresClaimHistory), Draft.AfterFee);
        }

        var unknown = line.Line.Modifiers.Where(m => !KnownModifiers.Contains(m) && !OnlyForEdits(line, m)).Distinct().ToList();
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
        if (Fees.ContainsKey(line.Line.Code))
        {
            return share;
        }

        var release = line.Data.Drugs.On(line.Day);
        var row = Find(line).Row;
        if (row?.Drug.Coinsurance is { } published)
        {
            // Nothing else has no coinsurance than preventive drugs, which have no deductible either.
            share = new CostShare(published > 0, new TraceValue("Coinsurance", published, row.Source("coinsurance_percent", line.Day), ValueFormat.Percent));
        }
        else if (line.Day >= CoinsurancePublished && (release is null || row is not null))
        {
            share = share with { Unknown = release is null ? line.Data.Missing(line.Data.Drugs, line.Day) : new Reason(ReasonCodes.NoDataForDate, ("source", "Coinsurance"), ("date", Reason.Day(line.Day))) };
        }

        return Supply(line) is { } supply ? share with { Deductible = false, Cap = new CoinsuranceCap(Insulin, new TraceValue("Most for a month of insulin", supply.Monthly.Value, new PolicySource(supply.Monthly)), supply.Months, Monthly: true) } : share;
    }

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        if (Find(line).Row is { Drug.Dosage: { } dosage } row)
        {
            yield return new InputNeed("units", false, $"One unit is {dosage}.", [])
            {
                Default = "1",
                Rule = Limit,
                Indicator = new TraceFact("One unit", dosage, row.Source("dosage", line.Day)),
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

    // A drug's row, and the release and dataset it is in.
    private sealed record Listed(Dataset<DrugRelease> Dataset, Served<DrugRelease> Release, DrugLimit Drug)
    {
        public DateOnly Starts(DateOnly day) => Release.Serves.First(s => s.Contains(day)).From;

        public RowSource Source(string field, DateOnly day) => Dataset.Source(Release, Drug.Row, field, day);
    }

    private static Listed? On(Dataset<DrugRelease> dataset, LineContext line) =>
        dataset.On(line.Day) is { } release && release.Data.Limits.GetValueOrDefault(line.Line.Code) is { } drug ? new(dataset, release, drug) : null;

    /// <summary>
    /// The drug's row for the day, and why it gives no limit, if it does not. The quarterly file's notes send the reader to
    /// the seasonal file for influenza and COVID-19 vaccines: from August to the end of September, it has the last season's
    /// limits. Influenza's end on July 31; COVID-19's stay until the new ones start.
    /// </summary>
    private static (Listed? Row, Reason? Gap) Find(LineContext line)
    {
        var (quarterly, seasonal) = (On(line.Data.Drugs, line), On(line.Data.SeasonalVaccines, line));
        var influenza = quarterly is null || Mentions(quarterly, "Influenza Vaccines Pricing");
        if (seasonal?.Drug.Starts(seasonal.Starts(line.Day)) is { } start && (quarterly is null || start > quarterly.Starts(line.Day)))
        {
            return start <= line.Day ? (seasonal, null)
                : influenza ? (seasonal, new Reason(ReasonCodes.CodeNotYet, ("code", line.Line.Code), ("day", Reason.Day(start))))
                : (quarterly, null);
        }

        var season = new DateOnly(line.Day.Year, SeasonMonth, 1);
        if (quarterly is null || line.Day < season || quarterly.Starts(line.Day) >= season || !(influenza || Mentions(quarterly, "COVID-19 vaccine pricing")))
        {
            return (quarterly, null);
        }

        // COVID-19 antibodies, which have Level II codes, have the same note and no seasonal limit.
        return line.Data.SeasonalVaccines.On(line.Day) is null && CodeShape.IsLevelOne(line.Line.Code) ? (quarterly, line.Data.Missing(line.Data.SeasonalVaccines, line.Day))
            : influenza ? (quarterly, new Reason(ReasonCodes.NoRateListed, ("source", line.Data.SeasonalVaccines.Title.ToLowerInvariant()), ("code", line.Line.Code), ("date", Reason.Day(line.Day))))
            : (quarterly, null);

        static bool Mentions(Listed row, string page) => row.Drug.Notes?.Contains(page, StringComparison.OrdinalIgnoreCase) == true;
    }

    // Billed to a DME MAC: insulin for a pump, and a pharmacy's fees.
    private static bool IsSuppliers(LineContext line) => InsulinCodes.Contains(line.Line.Code) || Fees.ContainsKey(line.Line.Code);

    private static RowSource Source(LineContext line, Served<DrugRelease> release, FileRow row, string field) => line.Data.Drugs.Source(release, row, field, line.Day);

    // Why a line has no price whatever its rate. Units are multiples of the dosage, rounded up (Claims Processing Manual, chapter 17, 10 and 70).
    private static Reason? NotPriced(LineContext line) =>
        PartOfUnit(line) is { } part ? part
        : OneMonthOnly(line) && line.Line.Modifiers.Contains(ThreeMonths)
            ? new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {ThreeMonths}"), ("problem", $"for May or June 2023, insulin for a pump is billed a month or less at a time, with {OneMonth}; CMS returns a claim with {ThreeMonths} as unprocessable"), ("field", "modifiers"))
        : FeeProblem(line) is { } fee ? fee
        : Waste(line, line.Claim.Where(l => l.Setting == line.Line.Setting || (!IsFacility(l.Setting) && !IsFacility(line.Line.Setting))), l => l.Units is not { } units || decimal.IsInteger(units));

    /// <summary>Why a drug billed in part of a unit has no price: CMS "does not use fractional billing units" (JW and JZ FAQ, answer 11).</summary>
    internal static Reason? PartOfUnit(LineContext line) =>
        decimal.IsInteger(line.Units) ? null : new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", "round it up to a whole unit"), ("field", "units"));

    // A surgical center's or a hospital outpatient department's lines are on its own claim.
    private static bool IsFacility(string? setting) => setting is AscSystem.Setting or OppsSystem.Setting;

    // Why a pharmacy's fee is not paid beside the rest of the claim (chapter 17, 80.7): one fee after a transplant; one first
    // prescription in 30 days; and one fee for inhalation drugs at a time, whether for 30 days or 90.
    private static Reason? FeeProblem(LineContext line)
    {
        if (!Fees.TryGetValue(line.Line.Code, out var fee) || fee.Several)
        {
            return null;
        }

        if (line.Units > 1)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", $"Medicare pays {line.Line.Code} once{(fee.Days is { } days ? $" for each {days} days" : "")}"), ("field", "units"));
        }

        var day = line.Line.DateOfService;
        if (line.Line.Code == FirstInhalation)
        {
            // One fee, for a patient's first 30 days of inhalation drugs, so none after any other fee for them.
            if (Before(line.Line) is { } before)
            {
                return new Reason(ReasonCodes.InputInvalid, ("input", "This line"), ("problem", $"line {before.Id} bills {before.Code}, and {FirstInhalation} is paid once, for a patient's first inhalation drugs"), ("field", "code"));
            }
        }

        var other = line.Claim.TakeWhile(o => o.Id != line.Line.Id).FirstOrDefault(o => Fees.GetValueOrDefault(o.Code) is { } theirs && theirs.Kind == fee.Kind
            && !(o.Code == FirstInhalation && Before(o) is not null)
            && (o.DateOfService <= day ? Covers(theirs, o.DateOfService, day) : Covers(fee, day, o.DateOfService)));
        return other is null ? null
            : new Reason(ReasonCodes.InputInvalid, ("input", "This line"), ("problem", $"line {other.Id} bills {other.Code}, and Medicare does not pay both {(fee.Days is null ? "to one patient" : "for the same days")}{(line.Line.Code == "Q0511" ? "; a later prescription in the 30 days is Q0512" : "")}"), ("field", "code"));

        // A fee for inhalation drugs before this one: on an earlier date, or entered before it on the same date.
        LineRequest? Before(LineRequest first) => line.Claim.TakeWhile(o => o.Id != first.Id).Where(o => o.DateOfService == first.DateOfService)
            .Concat(line.Claim.Where(o => o.DateOfService < first.DateOfService))
            .FirstOrDefault(o => Fees.GetValueOrDefault(o.Code)?.Kind == Fees[FirstInhalation].Kind);

        static bool Covers(PharmacyFee fee, DateOnly from, DateOnly day) => fee.Days is not { } days || day < from.AddDays(days - RefillDays);
    }

    /// <summary>
    /// JW reports a discarded amount and JZ attests that none was discarded, so one line cannot have both; a discarded
    /// amount is billed on its own line beside one for the amount given, with the same code and neither modifier, or from
    /// October 1, 2023 the claim is returned unprocessed (JW and JZ FAQ, answers 1, 2, 5, 15 and 16). Both are of one
    /// container, so of one date. A line refused for its units bills no amount given; a line held out of an uploaded claim
    /// is still on it (EDI-07), and one without a date may be the one.
    /// </summary>
    /// <param name="claim">The lines of the provider's own claim.</param>
    internal static Reason? Waste(LineContext line, IEnumerable<LineRequest> claim, Func<LineRequest, bool> billable)
    {
        var modifiers = line.Line.Modifiers;
        return modifiers.Contains(Discarded) && modifiers.Contains(NoneDiscarded) ? new Reason(ReasonCodes.ModifiersConflict, ("modifiers", $"{Discarded} and {NoneDiscarded}"), ("field", "modifiers"))
            : modifiers.Contains(Discarded) && line.Line.DateOfService >= ModifiersEnforced
                && !claim.Any(l => l.DateOfService == line.Line.DateOfService && Given(l.Code, l.Modifiers) && billable(l))
                && !line.HeldOut.Any(l => (l.DateOfService ?? line.Line.DateOfService) == line.Line.DateOfService && Given(l.Code, l.Modifiers))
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
