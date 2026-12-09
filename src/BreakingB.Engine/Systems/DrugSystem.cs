using System.Collections.Frozen;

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
    internal const string UnlikelyEdits = "part-b-drugs.mue";

    // HCPCS pricing indicator.
    private const string PricedAsDrug = "51";

    private const string OneMonth = "JK";
    private const string ThreeMonths = "JL";

    private static readonly DateOnly CoinsurancePublished = new(2023, 4, 1);
    private static readonly DateOnly InsulinCapped = new(2023, 7, 1);

    // Insulin for an insulin pump.
    private static readonly FrozenSet<string> InsulinCodes = new[] { "J1811", "J1813", "J1817" }.ToFrozenSet();

    // JW marks a discarded amount, which pays like the rest, and JZ that nothing was discarded.
    private static readonly FrozenSet<string> KnownModifiers = new[] { OneMonth, ThreeMonths, "JW", "JZ" }.ToFrozenSet();

    public override string Id => "part-b-drugs";

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new ChargeCap(LesserOf, 1)];

    public override bool Applies(LineContext line)
    {
        // A drug CMS does not list, the contractor prices.
        var code = line.Line.Code;
        return line.Code?.Pricing == PricedAsDrug || (line.Data.Drugs.On(line.Day) is { } release ? Lists(release) : line.Data.Drugs.Releases.Any(Lists));

        bool Lists(Served<DrugRelease> r) => r.Data.Limits.ContainsKey(code) || r.Data.NotPayable.Contains(code);
    }

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (line.Data.Drugs.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.Drugs, line.Day));
            return null;
        }

        if (release.Data.NotPayable.Contains(line.Line.Code))
        {
            draft.NotPaid(new Reason(ReasonCodes.DrugNotPayable));
            return null;
        }

        if (release.Data.Limits.GetValueOrDefault(line.Line.Code) is not { Limit: { } limit } drug)
        {
            draft.Unavailable(new Reason(ReasonCodes.ContractorPriced));
            return null;
        }

        draft.Geography = Geography.Uniform;
        draft.RateSource = new RateSource(RateOrigin.CmsDataset, line.Data.Drugs.Id, release.Name, true);
        IReadOnlyList<TraceFact> facts = drug.Dosage is null ? [] : [new TraceFact("One unit", drug.Dosage, Source(line, release, drug, "dosage"))];
        return draft.Trace.Add(Limit, "Amount for one unit", Operation.Take, [new TraceValue("Payment limit", limit, Source(line, release, drug, "payment_limit"))], facts: facts);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        draft.Found(draft.Trace.Add(Limit, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));
        if (Supply(line) is { Missing: { } missing })
        {
            draft.Incomplete(missing);
        }
    }

    public override void Check(LineContext line, Draft draft)
    {
        draft.Check(UnlikelyEdits, CheckStatus.Skipped, new Reason(ReasonCodes.NotImplementedInRelease, ("what", RuleCatalog.All[UnlikelyEdits].Name)), Draft.AfterFee);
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
        var usual = base.CostShare(line);
        if (line.Data.Drugs.On(line.Day) is { } release && release.Data.Limits.GetValueOrDefault(line.Line.Code) is { } drug)
        {
            // Nothing else has no coinsurance than preventive drugs, which have no deductible either.
            usual = drug.Coinsurance is { } share
                ? new CostShare(share > 0, new TraceValue("Coinsurance", share, Source(line, release, drug, "coinsurance_percent"), ValueFormat.Percent))
                : line.Day < CoinsurancePublished ? usual : new CostShare(true, null);
        }

        return Supply(line) is { } supply
            ? usual with { Deductible = false, Cap = new TraceValue(supply.Months == 1 ? "Most for a month of insulin" : "Most for three months of insulin", 35 * supply.Months, new StatedByRule(Insulin)) }
            : usual;
    }

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        if (line.Data.Drugs.On(line.Day)?.Data.Limits.GetValueOrDefault(line.Line.Code)?.Dosage is { } dosage)
        {
            yield return new InputNeed("units", false, $"One unit is {dosage}. Assumed to be 1.", []);
        }

        if (Supply(line) is { Missing: not null })
        {
            yield return new InputNeed("modifiers", true, "Whether the insulin is for one month or three changes what the patient pays.", [OneMonth, ThreeMonths]);
        }
    }

    public override Reason? Refuses(SuppliedRate rate, LineContext line) =>
        base.Refuses(rate, line) ?? (Applies(line) ? null : new Reason(ReasonCodes.RateMismatch, ("what", "payment system")));

    private static RowSource Source(LineContext line, Served<DrugRelease> release, DrugLimit drug, string field) =>
        new(line.Data.Drugs.Id, release.Release, release.Name, drug.Row, field);

    // How many months of insulin a line is for, or what is missing to say; null when it is not insulin.
    private static (int Months, Reason? Missing)? Supply(LineContext line)
    {
        if (line.Day < InsulinCapped || !InsulinCodes.Contains(line.Line.Code))
        {
            return null;
        }

        return (line.Line.Modifiers.Contains(OneMonth), line.Line.Modifiers.Contains(ThreeMonths)) switch
        {
            (true, false) => (1, null),
            (false, true) => (3, null),
            _ => (1, new Reason(ReasonCodes.MissingInput, ("input", $"modifier {OneMonth} for a month of insulin or less, or {ThreeMonths} for three months"), ("field", "modifiers"))),
        };
    }
}
