using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>
/// A hospital CMS's OPPS impact file does not list, such as a children's or cancer hospital, priced from its outpatient
/// Provider Specific File record as CMS's OPPS Pricer 2026.2 prices it (PS-06, ADR 0044): its wage index worked out from
/// the inpatient final rule's wage index tables, which the OPPS applies for the calendar year of the fiscal year's number
/// (90 FR 53448, section II.C), and its rural sole community hospital status from its provider type and CBSAs. Until a
/// record for the year of service is out, CMS's yearly list of prior-year and special wage indexes stands in for what it
/// will say (ADR 0090).
/// </summary>
internal sealed record OppsProviderHospital(
    OppsProvider Provider,
    Served<FrozenDictionary<string, OppsProvider>> Providers,
    Served<IppsWageIndexRelease>? Tables,
    Served<OppsWageIndexRelease>? Lists,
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
        var hospital = new OppsProviderHospital(provider, providers, line.Data.IppsWageIndex.On(line.Day), line.Data.OppsWageIndex.On(line.Day), enrollments?.Data.GetValueOrDefault(ccn), enrollments);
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

    private RowSource ListSource(LineContext line, OppsListedWageIndex listed) => line.Data.OppsWageIndex.Source(Lists!, listed.Row, "wage_index", line.Day);

    private bool ForYearOf(LineContext line) => Provider.Effective.Year == line.Day.Year;

    /// <summary>The special wage index to use as it is: the record's for the year of service, else the year's list's; null when there is none.</summary>
    private TraceValue? Special(LineContext line)
    {
        if (ForYearOf(line))
        {
            return Provider.SpecialPayment?.Trim() is "1" or "2" && Provider.SpecialWageIndex is > 0
                ? new TraceValue("Special wage index", Provider.SpecialWageIndex.Value, ProviderSource(line, "special_wage_index"), ValueFormat.Number)
                : null;
        }

        return Lists?.Data.Special.GetValueOrDefault(Provider.Ccn) is { } listed
            ? new TraceValue("Special wage index", listed.WageIndex, ListSource(line, listed), ValueFormat.Number)
            : null;
    }

    /// <summary>The prior year's wage index the cap works from, likewise; null when there is none.</summary>
    private TraceValue? Prior(LineContext line)
    {
        if (ForYearOf(line))
        {
            return Provider.SupplementalFlag == "1" && Provider.SupplementalWageIndex is > 0
                ? new TraceValue("Prior year's wage index", Provider.SupplementalWageIndex.Value, ProviderSource(line, "supplemental_wage_index"), ValueFormat.Number)
                : null;
        }

        return Lists?.Data.Prior.GetValueOrDefault(Provider.Ccn) is { } listed
            ? new TraceValue("Prior year's wage index", listed.WageIndex, ListSource(line, listed), ValueFormat.Number)
            : null;
    }

    // DetermineCbsa: indicator Y or D takes the reclassified CBSA, blank the actual one; 1 or 2 a special wage index
    // when the record is from the year of service. Where the Pricer returns the claim (return codes 50, 51 and 52),
    // Breaking B leaves its wage-adjusted lines unpriced; asked only for those, it prices a rate the wage index does not
    // adjust without it, as it prices drugs at any hospital.
    internal Reason? Unworkable(LineContext line)
    {
        var indicator = Provider.SpecialPayment?.Trim() ?? string.Empty;
        if (Special(line) is not null)
        {
            return null;
        }

        // Only a hospital without an indicator reads the tables: a special wage index is the record's own.
        if (indicator.Length == 0 && Tables is null)
        {
            return line.Data.Missing(line.Data.IppsWageIndex, line.Day);
        }

        string? why = indicator switch
        {
            "" when Area() is null => $"the inpatient wage index table for {line.Day.Year} has no wage index for CBSA {Provider.CbsaActual?.Trim() ?? "(none)"} in state {Provider.StateCode ?? "(none)"}",
            "" => null,
            "1" or "2" => "its special wage index, which neither its Provider Specific File record for the year of service nor CMS's list for the year gives",
            "Y" or "D" => "the wage index of a hospital reclassified to another area, which CMS's OPPS impact file lists only for the hospitals it includes",
            _ => $"the wage index of a hospital with special payment indicator {indicator}",
        };

        // CMS's list names every hospital the cap can apply to, so one it leaves out has none.
        var prior = Prior(line);
        why ??= Provider.SupplementalFlag == "1" && prior is null && (ForYearOf(line) || Lists is null)
            ? "the cap on its wage index decrease, whose prior year's wage index its Provider Specific File record for the year of service, or until there is one CMS's list for the year, must give"
            : null;
        why ??= prior is not null && line.Data.Policy.Find(CapRatio, line.Day) is null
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
        if (Special(line) is { } special)
        {
            return (special, [.. facts, indicator]);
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

        // WageIndexTransitionAdjustment2026: when the record's flag is 1, or the year's list has the hospital, a decrease of more than 5 percent from the prior
        // year's wage index, the change rounded half up to four places, is capped at 95 percent of it, rounded likewise.
        if (Prior(line) is { } prior && line.Data.Policy.Find(CapRatio, line.Day) is { } ratio)
        {
            var change = Math.Round((index.Value - prior.Value) / prior.Value, 4, MidpointRounding.AwayFromZero);
            if (change < ratio.Value - 1)
            {
                var decrease = new TraceFact("Change from the prior year's wage index", $"{(change * 100).ToString("0.##", CultureInfo.InvariantCulture)} percent", prior.Source);
                index = trace.AddRounded(rule, "Wage index capped at a 5 percent decrease", Operation.Multiply, [prior, new TraceValue("Cap", ratio.Value, new PolicySource(ratio), ValueFormat.Number)], 4, [.. pending, decrease]);
                pending = [];
            }
        }

        return (index, pending);
    }
}
