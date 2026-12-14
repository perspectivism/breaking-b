using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>
/// A hospital CMS's OPPS impact file does not list, such as a children's or cancer hospital, priced from its outpatient
/// Provider Specific File record as CMS's OPPS Pricer 2026.2 prices it (PS-06, ADR 0044): its wage index worked out from
/// the inpatient final rule's wage index tables, which the OPPS applies for the calendar year of the fiscal year's number
/// (90 FR 53448, section II.C), and its rural sole community hospital status from its provider type and CBSAs.
/// </summary>
internal sealed record OppsProviderHospital(
    OppsProvider Provider,
    Served<FrozenDictionary<string, OppsProvider>> Providers,
    Served<IppsWageIndexRelease>? Tables,
    HospitalEnrollment? Enrollment,
    Served<FrozenDictionary<string, HospitalEnrollment>>? Enrollments)
{
    /// <summary>The Pricer's cap on a decrease from the prior year's wage index (WageIndexTransitionAdjustment2026).</summary>
    internal const string CapRatio = "opps-wage-index-cap";

    /// <summary>Whether the hospital is a rural sole community hospital, as the Pricer decides it.</summary>
    public bool RuralSch => Provider.RuralSoleCommunity;

    /// <summary>A children's (05) or cancer (13) hospital, which Medicare also pays through its cost report.</summary>
    public static string? CostReportKind(string? type) => type switch
    {
        "05" => "a children's hospital",
        "13" => "a cancer hospital",
        _ => null,
    };

    private static bool Blank(string? value) => value is null || value.Trim().All(c => c == '0');

    /// <summary>The hospital, or why its OPPS payment cannot be worked out; <see cref="Unworkable"/> adds why its wage index cannot.</summary>
    public static (OppsProviderHospital? Hospital, Reason? Problem) Find(LineContext line, Served<FrozenDictionary<string, OppsProvider>> providers, OppsProvider provider)
    {
        var ccn = provider.Ccn;
        if (!provider.InEffect(line.Day))
        {
            return (null, new Reason(ReasonCodes.InputInvalid, ("input", "The CCN"), ("problem", $"the Provider Specific File's record of hospital {ccn} is not in effect on {Reason.Day(line.Day)}"), ("field", "ccn")));
        }

        if (provider.Waiver == "Y")
        {
            return (null, new Reason(ReasonCodes.InputInvalid, ("input", "The CCN"), ("problem", $"the Provider Specific File lists {ccn} as waived from the OPPS"), ("field", "ccn")));
        }

        // Others the OPPS pays, such as community mental health centers, are in the impact file when it pays them.
        if (!provider.PaidUnderOpps)
        {
            return (null, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"a provider of type {provider.Type} in the Provider Specific File that CMS's OPPS impact file for {line.Day.Year} does not list")));
        }

        // The wage index tables are asked for only by a line the wage index adjusts (Unworkable).
        var enrollments = line.Data.HospitalEnrollments.On(line.Day);
        var hospital = new OppsProviderHospital(provider, providers, line.Data.IppsWageIndex.On(line.Day), enrollments?.Data.GetValueOrDefault(ccn), enrollments);
        return (hospital, null);
    }

    /// <summary>The hospital's name, by its enrollment where CMS lists it, else its CCN alone.</summary>
    public TraceFact Named(LineContext line) =>
        Enrollment is { } enrolled
            ? new TraceFact("Hospital", $"{Provider.Ccn} {enrolled.Shown}", line.Data.HospitalEnrollments.Source(Enrollments!, enrolled.Row, enrolled.DoingBusinessAs is null ? "name" : "dba", line.Day))
            : new TraceFact("Hospital", Provider.Ccn, ProviderSource(line, "ccn"));

    /// <summary>What shows the hospital is a rural sole community hospital.</summary>
    public TraceFact RuralFact(LineContext line) =>
        new("Rural sole community hospital", $"provider type {Provider.Type}, CBSA {Provider.RuralCbsa}", ProviderSource(line, "provider_type"));

    private RowSource ProviderSource(LineContext line, string field) => line.Data.OppsProviders.Source(Providers, Provider.Row, field, line.Day);

    private RowSource TableSource(LineContext line, FileRow row, string field) => line.Data.IppsWageIndex.Source(Tables!, row, field, line.Day);

    // DetermineCbsa: indicator Y or D takes the reclassified CBSA, blank the actual one; 1 or 2 a special wage index
    // when the record is from the year of service. Where the Pricer returns the claim (return codes 50, 51 and 52),
    // Breaking B leaves its wage-adjusted lines unpriced; asked only for those, it prices a rate the wage index does not
    // adjust without it, as it prices drugs at any hospital.
    internal Reason? Unworkable(LineContext line)
    {
        var indicator = Provider.SpecialPayment?.Trim() ?? string.Empty;

        // Only a hospital without an indicator reads the tables: a special wage index is the record's own.
        if (indicator.Length == 0 && Tables is null)
        {
            return line.Data.Missing(line.Data.IppsWageIndex, line.Day);
        }

        string? why = indicator switch
        {
            "" when Area() is null => $"the inpatient wage index table for {line.Day.Year} has no wage index for CBSA {Provider.CbsaActual?.Trim() ?? "(none)"} in state {Provider.StateCode ?? "(none)"}",
            "" => null,
            "1" or "2" when Provider.Effective.Year != line.Day.Year || Provider.SpecialWageIndex is not > 0 => "its special wage index, which its Provider Specific File record must give for the year of service",
            "1" or "2" => null,
            "Y" or "D" => "the wage index of a hospital reclassified to another area, which CMS's OPPS impact file lists only for the hospitals it includes",
            _ => $"the wage index of a hospital with special payment indicator {indicator}",
        };
        why ??= Provider.SupplementalFlag == "1" && indicator is not ("1" or "2") && (Provider.SupplementalWageIndex is not > 0 || Provider.Effective.Year != line.Day.Year)
            ? "the cap on its wage index decrease, whose prior year's wage index its Provider Specific File record must give for the year of service"
            : null;
        why ??= Provider.SupplementalFlag == "1" && indicator is not ("1" or "2") && line.Data.Policy.Find(CapRatio, line.Day) is null
            ? $"the cap on a wage index decrease for {line.Day.Year}"
            : null;
        return why is null ? null : new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"a hospital CMS's OPPS impact file for {line.Day.Year} does not list, worked out from its Provider Specific File record: {why}"));
    }

    private IppsWageIndex? Area() =>
        Provider.CbsaActual?.Trim() is { Length: > 0 } cbsa && Provider.StateCode is { } state
        && Tables!.Data.Areas.GetValueOrDefault((cbsa, state)) is { WageIndex: > 0 } row
            ? row
            : null;

    /// <summary>
    /// The hospital's wage index, its steps added to the trace in the Pricer's order (Opps2026RulePricer): the special
    /// wage index alone; or the area's, raised to the state's rural floor and imputed floor, plus the county's
    /// out-migration adjustment for a hospital not reclassified, and capped at a 5 percent decrease from the prior year's.
    /// The facts given, and those no step took, are returned for the next step.
    /// </summary>
    public (TraceValue Index, IReadOnlyList<TraceFact> Facts) WageIndex(LineContext line, Trace trace, string rule, IReadOnlyList<TraceFact> facts)
    {
        var indicator = new TraceFact("Special payment indicator", Provider.SpecialPayment ?? "blank", ProviderSource(line, "special_payment"));
        if (Provider.SpecialPayment?.Trim() is "1" or "2")
        {
            return (new TraceValue("Special wage index", Provider.SpecialWageIndex!.Value, ProviderSource(line, "special_wage_index"), ValueFormat.Number), [.. facts, indicator]);
        }

        // WageIndexLookupAndFloor2023 and WageIndexImputedFloorAdjustment: the greater of the area's wage index and the
        // state's rural floor, the wage index of its rural row, and the state's imputed floor on that row.
        var area = Area()!;
        var state = Provider.StateCode!;
        var located = new[]
        {
            indicator,
            new TraceFact("CBSA", area.Cbsa, ProviderSource(line, "cbsa_actual")),
            new TraceFact("State code", state, ProviderSource(line, "state_code")),
        };
        var index = new TraceValue("Area wage index", area.WageIndex!.Value, TableSource(line, area.Row, "wage_index"), ValueFormat.Number);
        List<TraceValue> floors = [];
        if (Tables!.Data.Areas.GetValueOrDefault((state, state)) is { } rural)
        {
            if (rural.Cbsa != area.Cbsa && rural.WageIndex is { } floor && floor > 0)
            {
                floors.Add(new TraceValue("State's rural floor", floor, TableSource(line, rural.Row, "wage_index"), ValueFormat.Number));
            }

            if (rural.ImputedFloor is { } imputed && imputed > 0)
            {
                floors.Add(new TraceValue("State's imputed floor", imputed, TableSource(line, rural.Row, "imputed_floor"), ValueFormat.Number));
            }
        }

        IReadOnlyList<TraceFact> pending = [.. facts, .. located];
        if (floors.Count > 0)
        {
            index = trace.AddNumber(rule, "Wage index with the state's floors", Operation.GreaterOf, [index, .. floors], pending);
            pending = [];
        }

        // WageIndexOutmigrationAdjustment: for a hospital with neither a wage index nor a payment CBSA nor an indicator.
        if (Blank(Provider.CbsaWage) && Blank(Provider.PaymentCbsa) && Provider.CountyCode is { } county
            && Tables!.Data.Counties.GetValueOrDefault(IppsWageIndexRelease.County(county)) is { } outmigration)
        {
            var place = new TraceFact("County", county, ProviderSource(line, "county_code"));
            index = trace.AddNumber(rule, "Wage index with the county's out-migration adjustment", Operation.Add, [index, new TraceValue("Out-migration adjustment", outmigration.Adjustment, TableSource(line, outmigration.Row, "adjustment"), ValueFormat.Number)], [.. pending, place]);
            pending = [];
        }

        // WageIndexTransitionAdjustment2026: when the record's flag is 1, a decrease of more than 5 percent from the prior
        // year's wage index, the change rounded half up to four places, is capped at 95 percent of it, rounded likewise.
        if (Provider.SupplementalFlag == "1" && line.Data.Policy.Find(CapRatio, line.Day) is { } ratio)
        {
            var prior = Provider.SupplementalWageIndex!.Value;
            var change = Math.Round((index.Value - prior) / prior, 4, MidpointRounding.AwayFromZero);
            if (change < ratio.Value - 1)
            {
                var decrease = new TraceFact("Change from the prior year's wage index", $"{(change * 100).ToString("0.##", CultureInfo.InvariantCulture)} percent", ProviderSource(line, "supplemental_wage_index"));
                index = trace.AddRounded(rule, "Wage index capped at a 5 percent decrease", Operation.Multiply, [new TraceValue("Prior year's wage index", prior, ProviderSource(line, "supplemental_wage_index"), ValueFormat.Number), new TraceValue("Cap", ratio.Value, new PolicySource(ratio), ValueFormat.Number)], 4, [.. pending, decrease]);
                pending = [];
            }
        }

        return (index, pending);
    }
}
