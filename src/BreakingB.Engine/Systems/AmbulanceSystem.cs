using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>Ambulance services (PS-AMB). See docs/payment-systems/ambulance.md.</summary>
public sealed class AmbulanceSystem : PaymentSystem
{
    internal const string AirDestination = "ambulance.air-destination";
    internal const string DataReporting = "ambulance.data-reporting";
    internal const string Death = "ambulance.death";
    internal const string Dialysis = "ambulance.dialysis";
    internal const string InterceptMileage = "ambulance.intercept-mileage";
    internal const string LesserOf = "ambulance.lesser-of";
    internal const string Location = "ambulance.location";
    internal const string Mileage = "ambulance.mileage";
    internal const string Modifiers = "ambulance.modifiers";
    internal const string SharedTrip = "ambulance.shared-trip";

    internal const string GroundMileage = "A0425";
    internal const string Shared = "GM";

    // Basic life support, not an emergency and an emergency.
    internal const string BasicNonEmergency = "A0428";
    private const string BasicEmergency = "A0429";

    internal const string PronouncedDead = "QL";
    internal const string ParamedicIntercept = "A0432";
    private const int FirstMiles = 17;

    private static readonly FrozenSet<string> AirMileageCodes = new[] { "A0435", "A0436" }.ToFrozenSet();
    private static readonly FrozenSet<string> MileageCodes = AirMileageCodes.Append(GroundMileage).ToFrozenSet();
    private static readonly FrozenSet<string> AirCodes = new[] { "A0430", "A0431" }.ToFrozenSet();

    // Those with no effect on the amount say who provided the service.
    private static readonly FrozenSet<string> KnownModifiers = new[] { Shared, PronouncedDead, "QM", "QN" }.ToFrozenSet();

    public override string Id => "ambulance";

    // The fee schedule, and the ZIP code's locality and rural status.
    public override IReadOnlyList<string> BaseDatasets { get; } = ["ambulance", "hcpcs", "zip-locality"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new InterceptMileageRule(1), new AirDestinationRule(2), new DeathRule(3), new SharedTripRule(4), new DialysisTripRule(5), new ChargeCap(LesserOf, 6)];

    /// <summary>
    /// Whether a modifier says where an ambulance went from and to. The code set does not list these, and
    /// with an ambulance code they mean nothing else (Claims Processing Manual, chapter 15, 30 A).
    /// </summary>
    internal static bool IsTrip(string code, string modifier) =>
        IsAmbulance(code)
        && modifier.Length == 2 && "DEGHIJNPRS".Contains(modifier[0], StringComparison.Ordinal) && "DEGHIJNPRSX".Contains(modifier[1], StringComparison.Ordinal);

    // Chapter 15, 30.
    private static bool IsAmbulance(string code) => code.Length == 5 && string.CompareOrdinal("A0425", code) <= 0 && string.CompareOrdinal(code, "A0436") <= 0;

    // "Payment for ambulance services may be made only on an assignment related basis" (chapter 15, 10.4).
    public override bool AssignmentRequired(LineContext line) => true;

    /// <summary>Whether the code is ground or air ambulance mileage.</summary>
    public static bool IsMileage(string code) => MileageCodes.Contains(code);

    /// <summary>
    /// Whether the code can have an amount of its own in a super rural area: ground base rates alone, since the increase
    /// is of "the base rate portion of the FS payment for all ground transports" (chapter 15, 20.1.4 A.7).
    /// </summary>
    public static bool HasSuperRuralRate(string code) => IsAmbulance(code) && !IsMileage(code) && !AirCodes.Contains(code);

    internal static bool Died(LineContext line) => line.Line.Modifiers.Contains(PronouncedDead);

    /// <summary>Where the ambulance went from and to; null when the line does not say.</summary>
    internal static string? TripOf(LineContext line) => Trips(line) is [var trip] ? trip : null;

    /// <summary>Whether two lines are for one trip, as far as they say.</summary>
    internal static bool MayShareTrip(LineContext line, LineContext other) =>
        line.Line.DateOfService == other.Line.DateOfService && IsAir(line) == IsAir(other)
        && (TripOf(line) is not { } trip || TripOf(other) is not { } otherTrip || trip == otherTrip);

    public override bool Applies(LineContext line) => line.Data.Ambulance.On(line.Day) is { } release
        ? release.Data.Codes.Contains(line.Line.Code)
        : line.Data.Ambulance.Releases.Any(r => r.Data.Codes.Contains(line.Line.Code));

    public override Reason? NoData(LineContext line) => IsAmbulance(line.Line.Code) && line.Data.Ambulance.On(line.Day) is null ? line.Data.Missing(line.Data.Ambulance, line.Day) : null;

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (line.Data.Ambulance.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(line.Data.Ambulance, line.Day));
            return null;
        }

        if (Died(line) && IsMileage(line.Line.Code))
        {
            draft.NotPaid(new Reason(ReasonCodes.NoMileageAfterDeath));
            return null;
        }

        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return null;
        }

        var (found, missing) = Find(line);
        if (found is null)
        {
            draft.Unavailable(missing!);
            return null;
        }

        var (place, facts) = found.Value;
        if (release.Data.Find(place, line.Line.Code) is not { } rate)
        {
            draft.Unavailable(new Reason(ReasonCodes.LocationNotPublished, ("location", $"contractor {place.Contractor}, locality {place.Locality}")));
            return null;
        }

        var (amount, field) = Died(line) || place.Area == "urban" ? (rate.Urban, "urban")
            : IsRuralGroundMileage(line, place) && line.Units <= FirstMiles ? (rate.FirstMiles, "rural_miles_1_to_17")
            : place.Area == "super_rural" && HasSuperRuralRate(line.Line.Code) && rate.SuperRural is not null ? (rate.SuperRural, "super_rural")
            : (rate.Rural, "rural");
        if (amount is null || (IsRuralGroundMileage(line, place) && rate.FirstMiles is null))
        {
            draft.Unavailable(new Reason(ReasonCodes.NoAmountPublished, ("location", $"contractor {place.Contractor}, locality {place.Locality}")));
            return null;
        }

        draft.Geography = Geography.Local;
        draft.Label(new Reason(ReasonCodes.InformationalAmounts));
        draft.RateSource = line.Data.Ambulance.Rate(release, line.Day);
        var rule = Died(line) ? Death : Location;
        return draft.Trace.Add(rule, IsMileage(line.Line.Code) ? "Amount for one mile" : "Amount for one transport", Operation.Take, [Published(line, release, rate, amount.Value, field)], facts: facts);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        if (Find(line).Found is not { } found || !IsRuralGroundMileage(line, found.Place) || line.Units <= FirstMiles)
        {
            draft.Found(draft.Trace.Add(IsMileage(line.Line.Code) ? Mileage : Location, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));
            return;
        }

        // A supplied rate is never for these miles, so there is a published one.
        var release = line.Data.Ambulance.On(line.Day)!;
        var published = release.Data.Find(found.Place, GroundMileage)!;
        var near = draft.Trace.Add(Mileage, "Miles 1 to 17", Operation.Multiply, [Published(line, release, published, published.FirstMiles!.Value, "rural_miles_1_to_17"), new TraceValue("Miles", FirstMiles, new StatedByRule(Mileage), ValueFormat.Number)], true);
        var far = draft.Trace.Add(Mileage, "Miles over 17", Operation.Multiply, [rate, new TraceValue("Miles over 17", line.Units - FirstMiles, new EntrySource("units"), ValueFormat.Number)], true);
        draft.Found(draft.Trace.Add(Mileage, "Fee schedule amount", Operation.Add, [near, far]));
    }

    public override void Check(LineContext line, Draft draft)
    {
        // CMS tells the few organizations it applies to (42 CFR 414.610(c)(9)); a line never says.
        draft.Assume(DataReporting, "the ambulance organization gave CMS its cost data when asked. One that CMS told it did not is paid 10 percent less");
        if (CriticalAccess.At(line))
        {
            draft.Label(new Reason(ReasonCodes.Assumes, ("what", "another ambulance service is within a 35 mile drive of the hospital. Without one, Medicare pays the hospital its cost for the trip")));
        }

        var unknown = line.Line.Modifiers.Except(KnownModifiers).Except(Trips(line)).ToList();
        if (unknown.Count == 0)
        {
            draft.Check(Modifiers, CheckStatus.Checked);
        }
        else
        {
            draft.Check(Modifiers, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"payment rules for modifier {string.Join(", ", unknown)}")), Draft.AfterFee);
        }
    }

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        yield return new InputNeed("zip", true, "The amount depends on where the patient is picked up.", []) { Rule = Location };
        if (IsMileage(line.Line.Code))
        {
            yield return new InputNeed("units", true, "The miles with the patient on board.", []) { Rule = Mileage };
        }

        if (line.Line.Code is GroundMileage or BasicNonEmergency && Trips(line).Count == 0)
        {
            yield return new InputNeed("modifiers", false, "Where the trip began and ended. Medicare pays less for trips to and from dialysis.", []) { Rule = Modifiers };
        }

        if (IsAir(line) && !Died(line) && Trips(line).Count == 0)
        {
            yield return new InputNeed("modifiers", false, "Where the trip began and ended. Medicare pays an air ambulance only for a trip to a hospital.", []) { Rule = AirDestination };
        }

        yield return new InputNeed("patients", line.Line.Modifiers.Contains(Shared), "Medicare pays less for each of several patients on one trip.", []) { Rule = SharedTrip };
    }

    public override Reason? Refuses(SuppliedRate rate, LineContext line)
    {
        if (base.Refuses(rate, line) is { } refused)
        {
            return refused;
        }

        if (!Applies(line))
        {
            return new Reason(ReasonCodes.RateMismatch, ("what", "payment system"));
        }

        if (NotPriced(line) is { } why)
        {
            return new Reason(ReasonCodes.RateRulesMissing, ("what", why.Text), ("field", why.Details.GetValueOrDefault("field", "suppliedRate")));
        }

        // Rural ground mileage has two rates, and a death leaves a published one.
        return Died(line) || (line.Line.Code == GroundMileage && Find(line).Found?.Place.Area != "urban")
            ? new Reason(ReasonCodes.RateRulesMissing, ("what", "one rate does not price this line."))
            : null;
    }

    // Every pair is a trip, even one the code set also lists as a modifier, such as GJ: "when billed with an ambulance
    // transportation code, the reported modifiers can only indicate origin/destination" (chapter 15, 30 A).
    private static List<string> Trips(LineContext line) => [.. line.Line.Modifiers.Where(m => IsTrip(line.Line.Code, m)).Distinct()];

    /// <summary>What a line that does not say where its trip began and ended needs.</summary>
    internal static Reason FromAndTo => new(ReasonCodes.MissingInput, ("input", "where the trip began and ended, as a modifier"), ("field", "modifiers"));

    internal static bool IsAir(LineContext line) => AirCodes.Contains(line.Line.Code) || AirMileageCodes.Contains(line.Line.Code);

    // In rural and super rural areas alike.
    private static bool IsRuralGroundMileage(LineContext line, Place place) => line.Line.Code == GroundMileage && place.Area != "urban";

    private static TraceValue Published(LineContext line, Served<AmbulanceRates> release, AmbulanceRate rate, decimal amount, string field) =>
        new("Published amount", amount, line.Data.Ambulance.Source(release, rate.Row, field, line.Day) with { Method = Method(line.Line.Code) });

    // How CMS sets each kind of amount (chapter 15, 20.1.4; the increases in 42 CFR 414.610(c)). Breaking B prices from
    // the published amounts, which validation recomputes from the same file's inputs (ING-05).
    private const string Manual = "Medicare Claims Processing Manual, chapter 15, 20.1.4";

    internal static string Method(string code) =>
        code == GroundMileage
            ? $"CMS sets it as the national ground mileage rate, not adjusted for the locality, plus the temporary increase the law sets for urban or rural pickups; a rural pickup's miles 1 to 17 get half again ({Manual}; 42 CFR 414.610(c))."
            : AirMileageCodes.Contains(code)
                ? $"CMS sets it as the national air mileage rate, not adjusted for the locality; a rural pickup gets half again ({Manual})."
                : AirCodes.Contains(code)
                    ? $"CMS sets it as the national base rate for the aircraft, with half of it adjusted by the locality's practice expense geographic index; a rural pickup gets half again ({Manual})."
                    : $"CMS sets it as a national conversion factor times the service's relative value, with 70 percent of that adjusted by the locality's practice expense geographic index, plus the temporary increase the law sets for urban, rural or super rural pickups ({Manual}; 42 CFR 414.610(c)).";

    // Why a line has no price whatever its rate.
    private static Reason? NotPriced(LineContext line)
    {
        if (Trips(line).Count > 1)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The set of modifiers"), ("problem", "a line is for one trip, so enter one origin and destination"), ("field", "modifiers"));
        }

        // For a death before loading Medicare pays a ground ambulance for basic life support, so only that has a price.
        if (Died(line) && line.Line.Code is not (BasicNonEmergency or BasicEmergency) && !AirCodes.Contains(line.Line.Code))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The code"), ("problem", $"with modifier {PronouncedDead}, Medicare pays for basic life support ({BasicNonEmergency} or {BasicEmergency})"), ("field", "code"));
        }

        if (!IsMileage(line.Line.Code))
        {
            // Chapter 15, 30.2.
            return line.Units == 1 ? null : new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", "a transport is 1 unit, so enter each on a line of its own"), ("field", "units"));
        }

        if (line.Line.Units is not { } miles)
        {
            return new Reason(ReasonCodes.MissingInput, ("input", "the miles with the patient on board"), ("field", "units"));
        }

        // Chapter 15, 30.1.2.
        return decimal.Round(miles, miles < 100 ? 1 : 0) != miles
            ? new Reason(ReasonCodes.InputInvalid, ("input", "The number of miles"), ("problem", "round it up to a tenth, or from 100 miles to a whole mile"), ("field", "units"))
            : null;
    }

    // Where the patient is picked up.
    private static ((Place Place, IReadOnlyList<TraceFact> Facts)? Found, Reason? Missing) Find(LineContext line)
    {
        if (line.Line.Zip?[..5] is not { } zip)
        {
            return (null, new Reason(ReasonCodes.MissingInput, ("input", "the ZIP code where the patient is picked up"), ("field", "zip")));
        }

        if (line.Data.Places.On(line.Day) is not { } places)
        {
            return (null, line.Data.Missing(line.Data.Places, line.Day));
        }

        if (places.Data.FindByFiveDigits(zip) is not { } place)
        {
            return (null, new Reason(ReasonCodes.ZipUnknown, ("zip", zip), ("date", Reason.Day(line.Day)), ("field", "zip")));
        }

        TraceFact Fact(string name, string value, string field) => new(name, value, line.Data.Places.Source(places, places.Data.RowOf(zip), field, line.Day));
        return ((place, [Fact("Contractor", place.Contractor, "contractor"), Fact("Locality", place.Locality, "locality"), Fact("Area", place.Area.Replace('_', ' '), "area")]), null);
    }
}

/// <summary>
/// No ground mileage for paramedic intercept: the mileage rate applies to every ground service but that one
/// (Claims Processing Manual, chapter 15, 20.1.4 A.4). Mileage of a trip whose only transport is A0432 pays nothing.
/// </summary>
internal sealed class InterceptMileageRule(int position) : Adjustment
{
    public override string Rule => AmbulanceSystem.InterceptMileage;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (line.Line.Code != AmbulanceSystem.GroundMileage || AmbulanceSystem.Died(line))
        {
            return null;
        }

        var transports = encounter.Where(o => !AmbulanceSystem.IsMileage(o.Line.Code) && !AmbulanceSystem.Died(o) && AmbulanceSystem.MayShareTrip(line, o)).ToList();
        return transports.Count > 0 && transports.All(o => o.Line.Code == AmbulanceSystem.ParamedicIntercept) ? line.Line.Id : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            draft.Change(Rule, "Not paid: mileage of a paramedic intercept", Operation.Multiply, new TraceValue("Share paid", 0, new StatedByRule(Rule), ValueFormat.Percent));
            draft.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", "the mileage rate applies to every ground ambulance service but paramedic intercept")));
        }
    }
}

/// <summary>
/// An air ambulance is paid only to a hospital (Claims Processing Manual, chapter 15, 20.3; Benefit Policy Manual, chapter
/// 10, 10.4.5). The trip's second letter says where it went: a hospital (H), a stop on the way to one (X), or the place,
/// such as an airport, where another ambulance took over (I), which is read as on the way to one too. Mileage that names
/// no trip goes with the date's air transports that could be its own.
/// </summary>
internal sealed class AirDestinationRule(int position) : Adjustment
{
    public override string Rule => AmbulanceSystem.AirDestination;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => ToHospital(line, encounter) == false ? line.Line.Id : null;

    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        AmbulanceSystem.IsAir(line) && !AmbulanceSystem.Died(line) && ToHospital(line, encounter) is null ? AmbulanceSystem.FromAndTo : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            draft.Change(Rule, "Not paid: an air ambulance to a place other than a hospital", Operation.Multiply, new TraceValue("Share paid", 0, new StatedByRule(Rule), ValueFormat.Percent));
            draft.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", "an air ambulance is paid only to a hospital, and the modifier says the trip ended elsewhere")));
        }
    }

    // Null when the lines do not say.
    private static bool? ToHospital(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (!AmbulanceSystem.IsAir(line) || AmbulanceSystem.Died(line))
        {
            return null;
        }

        if (AmbulanceSystem.TripOf(line) is { } trip)
        {
            return trip[1] is 'H' or 'I' or 'X';
        }

        if (!AmbulanceSystem.IsMileage(line.Line.Code))
        {
            return null;
        }

        var transports = encounter.Where(o => !AmbulanceSystem.IsMileage(o.Line.Code) && !AmbulanceSystem.Died(o) && AmbulanceSystem.MayShareTrip(line, o)).Select(o => ToHospital(o, encounter)).Distinct().ToList();
        return transports.Count == 1 ? transports[0] : null;
    }
}

/// <summary>
/// No mileage when the patient dies before being loaded (Medicare Benefit Policy Manual, chapter 10, 10.2.6
/// and 10.4.9). A line that says so has no amount to change; this finds mileage that does not say so.
/// </summary>
internal sealed class DeathRule(int position) : Adjustment
{
    public override string Rule => AmbulanceSystem.Death;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        AmbulanceSystem.IsMileage(line.Line.Code) && encounter.Any(o => AmbulanceSystem.Died(o) && !AmbulanceSystem.IsMileage(o.Line.Code) && AmbulanceSystem.MayShareTrip(line, o))
            ? new Reason(ReasonCodes.MissingInput, ("input", $"modifier {AmbulanceSystem.PronouncedDead} if the mileage is for the trip before which the patient died, or else where each trip began and ended"), ("field", "modifiers"))
            : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
    }
}

/// <summary>
/// Several patients on one trip (42 CFR 414.610(c)(6)): of the base, 75 percent for two and 60 percent
/// for more; of the mileage, an equal share.
/// </summary>
internal sealed class SharedTripRule(int position) : Adjustment
{
    public override string Rule => AmbulanceSystem.SharedTrip;

    public override int Position => position;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => line.Line.Patients > 1 && !AmbulanceSystem.Died(line) ? line.Line.Id : null;

    // The other lines of a shared trip are shared too. One patient says that a line is not for that trip.
    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) => line.Line.Patients switch
    {
        > 1 => null,
        _ when AmbulanceSystem.Died(line) => null,
        null when encounter.Any(o => IsShared(o) && AmbulanceSystem.MayShareTrip(line, o)) => HowMany,
        _ => IsShared(line) ? HowMany : null,
    };

    private static Reason HowMany => new(ReasonCodes.MissingInput, ("input", "how many patients were on board"), ("field", "patients"));

    private static bool IsShared(LineContext line) => !AmbulanceSystem.Died(line) && (line.Line.Patients > 1 || line.Line.Modifiers.Contains(AmbulanceSystem.Shared));

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            var patients = draft.Line.Line.Patients!.Value;
            var mileage = AmbulanceSystem.IsMileage(draft.Line.Line.Code);
            if (mileage)
            {
                draft.Change(Rule, "Share of the mileage", Operation.Divide, new TraceValue("Patients", patients, new EntrySource("patients"), ValueFormat.Number), true);
            }
            else
            {
                draft.Change(
                    Rule, "Amount for a shared trip", Operation.Multiply, new TraceValue("Share for each patient", patients == 2 ? 0.75m : 0.6m, new StatedByRule(Rule), ValueFormat.Percent), true,
                    [new TraceFact("Patients", patients.ToString(System.Globalization.CultureInfo.InvariantCulture), new EntrySource("patients"))]);
            }
        }
    }
}

/// <summary>
/// Trips to and from dialysis that are basic life support and not an emergency, and their mileage, pay
/// less (42 CFR 414.610(c)(8)). Modifiers with G or J mark them (Claims Processing Manual, chapter 15, 20.6).
/// </summary>
internal sealed class DialysisTripRule(int position) : Adjustment
{
    private static readonly DateOnly Start = new(2013, 10, 1);
    private static readonly DateOnly Changed = new(2018, 10, 1);

    public override string Rule => AmbulanceSystem.Dialysis;

    public override int Position => position;

    public override DateRange Dates => new(Start, DateOnly.MaxValue);

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Trip(line) is not null && !AmbulanceSystem.Died(line) && IsReduced(line, encounter) == true ? line.Line.Id : null;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        AmbulanceSystem.Died(line) ? null
        : Trip(line) is not null && IsReduced(line, encounter) is null ? new Reason(ReasonCodes.MissingInput, ("input", "the transport that the mileage is for, with the same date and modifier"), ("field", "lines"))
        : Unstated(line) && encounter.Any(o => MayBeReduced(o) && Trip(o) is not null && AmbulanceSystem.MayShareTrip(line, o)) ? AmbulanceSystem.FromAndTo
        : null;

    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Unstated(line) && !AmbulanceSystem.Died(line) && IsReduced(line, encounter) != false ? AmbulanceSystem.FromAndTo : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked)
        {
            draft.Change(
                Rule, "Amount for a dialysis trip", Operation.Multiply, new TraceValue("Share after the reduction", draft.Line.Day < Changed ? 0.9m : 0.77m, new StatedByRule(Rule), ValueFormat.Percent), true,
                [new TraceFact("Modifier", Trip(draft.Line)!, new EntrySource("modifiers"))]);
        }
    }

    private static bool MayBeReduced(LineContext line) => line.Line.Code is AmbulanceSystem.GroundMileage or AmbulanceSystem.BasicNonEmergency;

    private static bool Unstated(LineContext line) => MayBeReduced(line) && AmbulanceSystem.TripOf(line) is null;

    // The modifier that says the trip was to or from dialysis.
    private static string? Trip(LineContext line) => AmbulanceSystem.TripOf(line) is { } trip && trip.AsSpan().ContainsAny('G', 'J') ? trip : null;

    // Null when it depends on a transport that is not there.
    private static bool? IsReduced(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (line.Line.Code != AmbulanceSystem.GroundMileage)
        {
            return line.Line.Code == AmbulanceSystem.BasicNonEmergency;
        }

        var transports = encounter.Where(o => !AmbulanceSystem.IsMileage(o.Line.Code) && o.Line.DateOfService == line.Line.DateOfService && Trip(o) == Trip(line))
            .Select(o => o.Line.Code == AmbulanceSystem.BasicNonEmergency).Distinct().ToList();
        return transports.Count == 1 ? transports[0] : null;
    }
}
