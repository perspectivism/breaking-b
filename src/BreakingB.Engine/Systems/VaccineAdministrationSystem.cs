using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>Giving a preventive vaccine (PS-VAX). See docs/payment-systems/vaccine-administration.md.</summary>
public sealed class VaccineAdministrationSystem : PaymentSystem
{
    internal const string CostSharing = "vaccine-administration.cost-sharing";
    internal const string Facilities = "vaccine-administration.facilities";
    internal const string HomePayment = "vaccine-administration.home-payment";
    internal const string LesserOf = "vaccine-administration.lesser-of";
    internal const string Modifiers = "vaccine-administration.modifiers";
    internal const string Rate = "vaccine-administration.rate";

    // The additional payment for giving a vaccine in the patient's home.
    private const string Home = "M0201";

    private const string RateMethod = "CMS multiplies a national amount by the locality's geographic adjustment factor and rounds it to the cent";

    // Giving an influenza, pneumococcal or hepatitis B vaccine, and the home payment. The code for COVID-19 vaccines is a
    // Level I code, known only from CMS's file.
    private static readonly FrozenSet<string> LevelTwo = FrozenSet.Create("G0008", "G0009", "G0010", Home);

    // The HCPCS pricing indicator of vaccines and of giving them (record layout), which has those the drug file lacks.
    private const string PricedAsVaccine = "54";

    private static readonly DrugSystem Drugs = new();

    public override string Id => "vaccine-administration";

    // The rates differ by the physician fee schedule's localities (42 CFR 410.152(h)(4)).
    public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs", "vaccine-administration", "zip-locality"];

    protected override IReadOnlyList<string> OtherDatasets { get; } = ["covid-vaccine-administration"];

    public override IReadOnlyList<Adjustment> Adjustments { get; } = [new ChargeCap(LesserOf, 1)];

    // A hospital the OPPS pays is paid its rate for these instead (chapter 18, 10.2.2.1).
    public override bool Applies(LineContext line) => !OppsSystem.Pays(line) && Gives(line, line.Line.Code);

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (NotPriced(line) is { } why)
        {
            draft.Unavailable(why);
            return null;
        }

        var (place, facts, missing) = PhysicianSystem.PlaceOf(line, line.Line.Zip!);
        if (missing is not null)
        {
            draft.Unavailable(missing);
            return null;
        }

        var dataset = LevelTwo.Contains(line.Line.Code) ? line.Data.VaccineAdministration : line.Data.CovidVaccineAdministration;
        if (dataset.On(line.Day) is not { } release)
        {
            draft.Unavailable(line.Data.Missing(dataset, line.Day));
            return null;
        }

        if (release.Data.Find(place!, line.Line.Code) is not { } rate)
        {
            draft.Unavailable(new Reason(ReasonCodes.LocationNotPublished, ("location", $"contractor {place!.Contractor}, locality {place.Locality}")));
            return null;
        }

        RowSource Source(string field) => dataset.Source(release, rate.Row, field, line.Day);
        draft.Geography = Geography.Local;
        draft.RateSource = dataset.Rate(release, line.Day);
        var home = line.Line.Code == Home;
        return draft.Trace.Add(
            home ? HomePayment : Rate,
            home ? "Amount for one home visit" : "Amount for one dose",
            Operation.Take,
            [new TraceValue("Locality rate", rate.Rate, Source("rate") with { Method = RateMethod })],
            facts: [.. facts, new TraceFact("Geographic adjustment factor", rate.Factor.ToString(CultureInfo.InvariantCulture), Source("gaf"))]);
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate)
    {
        // A supplied rate replaces only the rate (ENG-13): the units and the rest of the claim still count.
        if (Refused(line) is { } why)
        {
            draft.Unavailable(why);
            return;
        }

        draft.Found(draft.Trace.Add(Rate, "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue], true));
    }

    public override void Check(LineContext line, Draft draft)
    {
        // Who bills decides how it is paid, and a line does not say (chapter 18, 10.2.2.1).
        draft.Assume(
            Facilities,
            CriticalAccess.At(line)
                ? "a clinician the critical access hospital bills for gave it. Medicare pays the hospital its cost for a vaccine its own staff gives"
                : "a practice, pharmacy or other supplier bills it. Medicare pays a critical access hospital, a home health agency or a rural health clinic another way");

        if (line.Line.Code == Home)
        {
            var other = line.Claim.Where(o => o.Id != line.Line.Id && o.DateOfService == line.Line.DateOfService).ToList();
            var services = other.Where(o => !Gives(line, o.Code) && !IsVaccine(line, o) && !Drugs.Applies(line with { Line = o })).Select(o => o.Id).ToList();
            const string Conditions = "the patient has difficulty leaving home or getting the vaccine elsewhere, the home is not an institution, and the visit was only for vaccines";
            var reason = services.Count > 0
                    ? new Reason(ReasonCodes.NeedsClaimInformation, ("what", $"whether {Reason.Lines(services)} {(services.Count == 1 ? "was" : "were")} furnished at the same home visit, which leaves no home payment"))
                : other.Any(o => o.Code != Home && Gives(line, o.Code)) ? null
                : new Reason(ReasonCodes.HomeVaccineAlone, ("code", Home));
            if (reason is null)
            {
                draft.Assume(HomePayment, Conditions);
            }
            else
            {
                draft.Label(new Reason(ReasonCodes.Assumes, ("what", Conditions)));
                draft.Check(HomePayment, CheckStatus.PartiallyChecked, reason, [AmountKind.FeeSchedule, .. Draft.AfterFee]);
            }
        }

        if (CostShare(line).Unknown is null)
        {
            draft.Check(CostSharing, CheckStatus.Checked);
        }
        else
        {
            draft.Check(CostSharing, CheckStatus.Skipped, new Reason(ReasonCodes.NotImplementedInRelease, ("what", "cost sharing for dates before the earliest one its rules record")));
        }

        var unknown = line.Line.Modifiers.Where(m => !OnlyForEdits(line, m)).Distinct().ToList();
        if (unknown.Count == 0)
        {
            draft.Check(Modifiers, CheckStatus.Checked);
        }
        else
        {
            draft.Check(Modifiers, CheckStatus.PartiallyChecked, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"payment rules for modifier {string.Join(", ", unknown)}")), Draft.AfterFee);
        }
    }

    // Neither the deductible nor coinsurance applies to these vaccines or to giving them (chapter 18, 10; 42 CFR 410.152(l), 410.160(b)).
    public override CostShare CostShare(LineContext line) =>
        line.Data.Policy.Find("preventive-coinsurance", line.Day) is { } none
            ? new CostShare(false, new TraceValue("Coinsurance for a preventive service", none.Value, new PolicySource(none), ValueFormat.Percent), Label: new Reason(ReasonCodes.PreventiveService))
            : base.CostShare(line) with { Unknown = new Reason(ReasonCodes.NoDataForDate, ("source", "Preventive services without cost sharing"), ("date", Reason.Day(line.Day))) };

    public override IEnumerable<InputNeed> Inputs(LineContext line)
    {
        yield return new InputNeed("zip", true, "The rate depends on the locality where the vaccine was given.", []) { Rule = Rate };
        yield return line.Line.Code == Home
            ? new InputNeed("units", false, "Medicare pays the home payment once a visit, however many vaccines are given.", []) { Default = "1", Rule = HomePayment }
            : new InputNeed("units", false, "One unit is one dose.", []) { Default = "1", Rule = Rate };
    }

    public override Reason? Refuses(SuppliedRate rate, LineContext line) =>
        base.Refuses(rate, line) ?? (Applies(line) ? null : new Reason(ReasonCodes.RateMismatch, ("what", "payment system")));

    /// <summary>Whether a code is for giving one of these vaccines, or for giving one at home.</summary>
    private static bool Gives(LineContext line, string code) =>
        LevelTwo.Contains(code) || (CodeShape.IsLevelOne(code) && line.Data.CovidVaccineAdministration.Releases.Any(r => r.Data.Codes.Contains(code)));

    private static bool IsVaccine(LineContext line, LineRequest other) =>
        line.Data.Codes.On(line.Day)?.Data.Codes.GetValueOrDefault(other.Code)?.Pricing == PricedAsVaccine;

    private static Reason? NotPriced(LineContext line) =>
        line.Line.Zip is null ? new Reason(ReasonCodes.MissingInput, ("input", "the ZIP code where the vaccine was given"), ("field", "zip")) : Refused(line);

    // Why a line has no price whatever its rate. One home payment is made a patient for each home visit, however many vaccines
    // are given; each dose has its own payment (Medicare Benefit Policy Manual, chapter 15, 50.4.4, part 2.E).
    private static Reason? Refused(LineContext line)
    {
        if (!decimal.IsInteger(line.Units))
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", "enter whole doses"), ("field", "units"));
        }

        if (line.Line.Code != Home)
        {
            return null;
        }

        if (line.Units > 1)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", "The number of units"), ("problem", $"Medicare pays {Home} once for a home visit, however many vaccines are given"), ("field", "units"));
        }

        return line.Claim.TakeWhile(o => o.Id != line.Line.Id).FirstOrDefault(o => o.Code == Home && o.DateOfService == line.Line.DateOfService) is { } first
            ? new Reason(ReasonCodes.InputInvalid, ("input", "This line"), ("problem", $"line {first.Id} bills {Home} for the same day, and Medicare pays it once for a home visit"), ("field", "code"))
            : null;
    }
}
