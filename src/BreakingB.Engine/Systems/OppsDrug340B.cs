using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>
/// What the OPPS pays from 2027 for a separately paid drug a hospital acquired under the 340B program, by the modifier
/// that must say so (CY 2027 final rule, 91 FR 70284, section V.C; 42 CFR 419.41(d) and (k); ADR 0053): 28 percent less
/// than the drug's average sales price, instead of 6 percent more.
/// </summary>
internal static class OppsDrug340B
{
    internal const string Rule = "opps.drug-340b";
    internal const string AddOn = "opps-drug-add-on";
    internal const string Share = "opps-drug-340b-share";
    internal const string FurnishingFee = "clotting-factor-furnishing-fee";

    private const string Reduces = "JG";
    private const string Informs = "TB";
    private const string NotAcquired = "ND";

    private static readonly DateOnly Start = new(2027, 1, 1);

    private static readonly FrozenSet<string> Modifiers = FrozenSet.Create(Reduces, Informs, NotAcquired);

    /// <summary>What the line's 340B modifier does to its rate.</summary>
    /// <param name="Reduced">Whether the drug is paid at the 340B rate.</param>
    /// <param name="ClottingFactor">Whether the rate includes the furnishing fee, which is paid in full.</param>
    /// <param name="AtCost">What shows that the rate is hospitals' average cost, which the program does not lower.</param>
    /// <param name="Label">What the estimate took for granted, or why the program changes nothing.</param>
    /// <param name="Problem">Why the line has no estimate.</param>
    /// <param name="Unchecked">What could not be checked without the hospital.</param>
    internal sealed record Decision(bool Reduced = false, bool ClottingFactor = false, TraceFact? AtCost = null, Reason? Label = null, Reason? Problem = null, Reason? Unchecked = null);

    /// <summary>Whether the rule covers the line: a separately paid drug (status indicator G or K) from 2027.</summary>
    internal static bool Covers(LineContext line, string? indicator) => line.Day >= Start && indicator is "G" or "K";

    /// <summary>Whether the modifier is one of the three, on a line whose date they are read for.</summary>
    internal static bool Reads(LineContext line, string modifier) => line.Day >= Start && Modifiers.Contains(modifier);

    internal static Decision Decide(LineContext line, OppsRate row)
    {
        // A drug the claim packages is not paid separately, so no modifier is asked of it and none changes its $0.
        if (!Covers(line, row.Indicator) || OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.Packaged)
        {
            return new Decision();
        }

        // Section V.C.10: each separately paid drug carries exactly one of the three.
        var given = line.Line.Modifiers.Where(Modifiers.Contains).Distinct().ToList();
        if (given.Count > 1)
        {
            return new Decision(Problem: new Reason(ReasonCodes.ModifiersConflict, ("modifiers", string.Join(" and ", given)), ("field", "modifiers")));
        }

        if (given.Count == 0)
        {
            return new Decision(Label: new Reason(ReasonCodes.Drug340BModifierMissing));
        }

        if (given[0] == NotAcquired)
        {
            return new Decision();
        }

        if (row.Indicator == "G")
        {
            return given[0] == Informs ? new Decision() : Wrong("a pass-through drug acquired under the 340B program is reported with modifier TB, not JG");
        }

        var limits = line.Data.Drugs.On(line.Day);
        var limit = limits?.Data.Limits.GetValueOrDefault(line.Line.Code);

        // Section V.C.6: drugs covered as preventive services, which are HIV prevention drugs, are not reduced.
        if (limit?.Notes?.Contains("HIV PrEP", StringComparison.OrdinalIgnoreCase) == true)
        {
            return new Decision();
        }

        var (exempt, unknown) = Exempt(line);
        if (unknown is not null)
        {
            return new Decision(Problem: unknown);
        }

        if (given[0] == Informs)
        {
            return exempt switch
            {
                true => new Decision(),
                false => Wrong("for this drug only a rural sole community, children's or cancer hospital reports modifier TB; any other hospital reports JG, which lowers the rate"),
                null => new Decision(Unchecked: new Reason(ReasonCodes.NeedsClaimInformation, ("what", "whether the hospital is a rural sole community, children's or cancer hospital, the only ones that report modifier TB for this drug"))),
            };
        }

        if (exempt == true)
        {
            return Wrong("a rural sole community, children's or cancer hospital reports modifier TB, not JG, for a drug acquired under the 340B program");
        }

        if (limits is null)
        {
            return new Decision(Problem: line.Data.Missing(line.Data.Drugs, line.Day));
        }

        if (limit?.Limit is null && AtCost(line, row) is { } cost)
        {
            return new Decision(AtCost: cost, Label: new Reason(ReasonCodes.Drug340BPaidAtCost));
        }

        var why = Unknown(line, limit) ?? (limits.Data.ReadsClottingFactors ? null : "CMS's drug price file must be read again to tell whether it is a clotting factor, which the next check for new files does");
        return why is not null
            ? new Decision(Problem: new Reason(ReasonCodes.Drug340BRateUnknown, ("code", line.Line.Code), ("why", why)))
            : new Decision(Reduced: true, ClottingFactor: limit!.ClottingFactor);
    }

    /// <summary>
    /// The 340B rate from the rate addendum B lists. That rate is 106 percent of the average sales price or the wholesale
    /// acquisition cost, or 95 percent of the average wholesale price, and the 340B rate is 72 percent of the first two or
    /// 64.53 percent of the third (section V.C.5): each is the listed rate without its 6 percent, times 72 percent. A clotting
    /// factor's rate also includes the furnishing fee, which is no part of its price and is paid beside it (section V.B.4;
    /// section 1842(o)(5) of the Social Security Act), so the reduction leaves the fee alone.
    /// </summary>
    internal static TraceValue Reduce(LineContext line, Draft draft, TraceValue rate, PolicyParameter addOn, PolicyParameter share, PolicyParameter? fee, IReadOnlyList<TraceFact> facts)
    {
        TraceFact? modifier = new TraceFact("340B modifier", Reduces, new EntrySource("modifiers"));
        var furnishing = fee is null ? null : new TraceValue("Furnishing fee for a clotting factor", fee.Value, new PolicySource(fee));
        if (furnishing is not null)
        {
            rate = draft.Trace.Add(Rule, "Rate without the furnishing fee", Operation.Subtract, [rate, furnishing], facts: [.. facts, modifier]);
            (facts, modifier) = ([], null);
        }

        var price = draft.Trace.Add(Rule, "Rate without the 6 percent added to the drug's price", Operation.Divide, [rate, new TraceValue("Price plus 6 percent", addOn.Value, new PolicySource(addOn), ValueFormat.Number)], facts: modifier is null ? facts : [.. facts, modifier]);
        var reduced = draft.Trace.Add(Rule, "Rate for a drug acquired under the 340B program", Operation.Multiply, [price, new TraceValue("Share of the price paid", share.Value, new PolicySource(share), ValueFormat.Percent)]);
        return furnishing is null ? reduced : draft.Trace.Add(Rule, "Rate with the furnishing fee", Operation.Add, [reduced, furnishing]);
    }

    // Addendum B does not say what a rate was worked out from. CMS's drug price file holds the limits set from a price
    // (Change Request 13958), and its notes the exceptions; a rate set from hospitals' claims or invoices, which is not
    // reduced, is not in it; CMS's cost statistics show the first of the two (AtCost).
    private static string? Unknown(LineContext line, DrugLimit? limit)
    {
        if (limit?.Limit is null)
        {
            return line.Data.OppsDrugCosts.On(line.Day) is null
                ? "CMS's drug price file lists no payment limit for it, and CMS's file of hospitals' average drug costs, which the reduction leaves alone, is not loaded"
                : "CMS's drug price file lists no payment limit for it, and its rate is not hospitals' average cost, so it may come from an invoice, which the reduction leaves alone";
        }

        if (CodeShape.IsLevelOne(line.Line.Code))
        {
            return "no file this version reads says whether it is a vaccine, which the reduction leaves alone";
        }

        if (limit.Notes?.Contains("reference add-on", StringComparison.OrdinalIgnoreCase) == true || Biosimilar(line))
        {
            return "it is a biosimilar, whose rate adds a share of another drug's price that CMS does not state";
        }

        return limit.Notes?.Contains("AMP-based", StringComparison.OrdinalIgnoreCase) == true
            ? "its payment limit comes from the average manufacturer price, for which the rule gives no 340B rate"
            : null;
    }

    /// <summary>
    /// What shows that the listed rate is hospitals' average cost of the drug, from the claims the final rule's rates were set
    /// with: the two are the same. Medicare pays such a drug 100 percent of it, 340B or not, since the claims already hold what
    /// 340B hospitals paid (91 FR 70284, section V.C.5). Asked only of a drug without a payment limit, whose rate comes from
    /// its price.
    /// </summary>
    private static TraceFact? AtCost(LineContext line, OppsRate row) =>
        line.Data.OppsDrugCosts.On(line.Day) is { } costs
        && costs.Data.GetValueOrDefault(line.Line.Code)?.FirstOrDefault(c => c.MeanUnitCost == row.Rate) is { } cost
            ? new TraceFact("Hospitals' average cost for a unit, which the 340B program does not lower", "$" + cost.MeanUnitCost.ToString("0.00##", CultureInfo.InvariantCulture), line.Data.OppsDrugCosts.Source(costs, cost.Row, "mean_unit_cost", line.Day))
            : null;

    // HCPCS names a biosimilar as one, and its reference drug as "excludes biosimilar".
    private static bool Biosimilar(LineContext line) =>
        line.Data.Codes.On(line.Day)?.Data.Codes.GetValueOrDefault(line.Line.Code)?.LongDescription is { } description
        && description.Contains("biosimilar", StringComparison.OrdinalIgnoreCase)
        && !description.Contains("excludes biosimilar", StringComparison.OrdinalIgnoreCase)
        && !description.Contains("excluding biosimilar", StringComparison.OrdinalIgnoreCase)
        && !description.Contains("not biosimilar", StringComparison.OrdinalIgnoreCase);

    // Section V.C.8: rural sole community, children's and cancer hospitals are exempt. Null without a hospital.
    private static (bool? Exempt, Reason? Problem) Exempt(LineContext line)
    {
        if (line.Line.Ccn is not { } ccn)
        {
            return (null, null);
        }

        if (line.Data.OppsHospitals.On(line.Day) is not { } hospitals)
        {
            return (null, line.Data.Missing(line.Data.OppsHospitals, line.Day));
        }

        var listed = hospitals.Data.GetValueOrDefault(ccn);
        var provider = line.Data.OppsProviders.On(line.Day)?.Data.GetValueOrDefault(ccn);
        return listed is null && provider is null
            ? (null, OppsSystem.UnknownHospital(line, ccn))
            : (listed?.RuralSch == true || (listed is null && provider!.RuralSoleCommunity) || OppsProviderHospital.CostReportKind(provider?.ProviderType) is not null, null);
    }

    private static Decision Wrong(string why) =>
        new(Problem: new Reason(ReasonCodes.InputInvalid, ("input", "The 340B modifier"), ("problem", why), ("field", "modifiers")));
}
