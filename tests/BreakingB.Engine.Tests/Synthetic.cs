using System.Collections.Frozen;
using System.Globalization;
using Xunit;

namespace BreakingB.Engine.Tests;

/// <summary>
/// A made-up world: its codes, rates, rules and policy are synthetic, so the amounts expected from it
/// are arithmetic and say nothing about what Medicare pays.
/// </summary>
internal static class Synthetic
{
    public const string A = "TEST-0001";
    public const string B = "TEST-0002";
    public const string C = "TEST-0003";

    public static readonly OfficialSource Source = new("Synthetic", new Uri("https://example.com/synthetic"), new DateOnly(2026, 1, 1));

    public static readonly DateRange Always = Span("2025-01-01", "2028-01-01");

    /// <summary>The last day of <see cref="Always"/>.</summary>
    public static readonly DateOnly LastDay = On("2027-12-31");

    /// <summary>The day most tests price.</summary>
    public static readonly DateOnly Day = On("2026-08-10");

    public static DateOnly On(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateRange Span(string from, string until) => new(On(from), On(until));

    /// <summary>A deductible of $100, coinsurance of 20 percent and sequestration of 2 percent.</summary>
    public static Policy Policy(DateRange? dates = null, params string[] without)
    {
        var span = dates ?? Always;
        return new Policy(
        [
            .. new[] { (Engine.Policy.Coinsurance, 0.2m), (Engine.Policy.Deductible, 100m), (Engine.Policy.Sequestration, 0.02m) }
                .Where(p => !without.Contains(p.Item1))
                .Select(p => new PolicyParameter(p.Item1, span.From, span.Until, null, p.Item2, Source)),
        ]);
    }

    public static CodeEntry Code(string code, string? added = null, string? last = null, string? pricing = null, string? coverage = null) => new()
    {
        Code = code,
        Added = added is null ? DateOnly.MinValue : On(added),
        LastDay = last is null ? null : On(last),
        Pricing = pricing,
        Coverage = coverage,
        Row = Row("hcpcs_code", 1),
    };

    public static FileRow Row(string table, int number) => new(new SourceFile(Guid.Empty, table, $"{table}.txt"), number);

    /// <summary>
    /// A made-up ZIP code, built at run time from one digit repeated (PS-06). In <see cref="WithZips"/>, the ZIP code of
    /// ones lies in one county of the area given, twos in two of its counties, threes in counties of two areas, and fours
    /// in a county the crosswalk does not list; fives is no ZCTA.
    /// </summary>
    public static string Zip(char digit) => new(digit, 5);

    /// <summary>The wage index's areas with a county crosswalk, and the Census ZCTAs of <see cref="Zip"/>, for <paramref name="area"/>.</summary>
    public static Snapshot WithZips(this Snapshot world, FrozenDictionary<string, AscWageIndex> areas, string area)
    {
        var county = (int n) => n.ToString("D5", CultureInfo.InvariantCulture);
        var counties = new Dictionary<string, CountyArea>
        {
            [county(1001)] = new(county(1001), "SOMEWHERE", "XX", area, Row("asc_county_cbsa", 2)),
            [county(1003)] = new(county(1003), "NEARBY", "XX", area, Row("asc_county_cbsa", 3)),
            [county(1005)] = new(county(1005), "ELSEWHERE", "XX", "98", Row("asc_county_cbsa", 4)),
        };
        var zctas = new Dictionary<string, IReadOnlyList<ZctaCounty>>
        {
            [Zip('1')] = [new(county(1001), Row("zcta_county", 2))],
            [Zip('2')] = [new(county(1001), Row("zcta_county", 3)), new(county(1003), Row("zcta_county", 4))],
            [Zip('3')] = [new(county(1001), Row("zcta_county", 5)), new(county(1005), Row("zcta_county", 6))],
            [Zip('4')] = [new(county(9001), Row("zcta_county", 7))],
        };
        return world with
        {
            AscWageIndex = Dataset("asc-wage-index", Release(new AscWageIndexRelease(areas, counties.ToFrozenDictionary()))),
            ZipCounties = Dataset("zcta-county", Release(zctas.ToFrozenDictionary())),
        };
    }

    public static Dataset<T> Dataset<T>(string id, params Served<T>[] releases) => new(id, $"The {id} data", releases);

    public static Served<T> Release<T>(T data, params DateRange[] serves) => new(Guid.Empty, "Synthetic release", serves.Length == 0 ? [Always] : serves, data);

    /// <summary>Codes A, B and C and modifiers ZA and ZB, always valid unless given otherwise.</summary>
    public static Snapshot Data(DateRange? codes = null, Policy? policy = null, params CodeEntry[] entries) => new()
    {
        Bundle = 7,
        Codes = Dataset("hcpcs", Release(new CodeSet(new[] { A, B, C }.Where(c => entries.All(e => e.Code != c)).Select(c => Code(c)).Concat(entries), [Code("ZA"), Code("ZB", added: "2026-03-01")]), codes ?? Always)),
        Policy = policy ?? Policy(),
    };

    public static LineRequest Line(string id, string code = A, DateOnly? on = null, decimal? charge = null, string? session = null, decimal units = 1, params string[] modifiers) => new()
    {
        Id = id,
        Code = code,
        DateOfService = on ?? Day,
        Units = units,
        Charge = charge,
        Session = session,
        Modifiers = modifiers,
    };

    /// <summary>The NCCI edit datasets: each table given is loaded for <paramref name="dates"/>; the edits are made up.</summary>
    public static Snapshot WithEdits(this Snapshot data, PairEdits? pairs = null, UnitLimits? practitioner = null, UnitLimits? supplier = null, AddOnEdits? addOns = null, DateRange? dates = null) => data with
    {
        PractitionerPairs = pairs is null ? data.PractitionerPairs : Dataset(data.PractitionerPairs.Id, Release(pairs, dates ?? Always) with { Name = "Synthetic PTP part 1" }),
        PractitionerUnitLimits = practitioner is null ? data.PractitionerUnitLimits : Dataset(data.PractitionerUnitLimits.Id, Release(practitioner, dates ?? Always)),
        SupplierUnitLimits = supplier is null ? data.SupplierUnitLimits : Dataset(data.SupplierUnitLimits.Id, Release(supplier, dates ?? Always)),
        AddOnEdits = addOns is null ? data.AddOnEdits : Dataset(data.AddOnEdits.Id, Release(addOns, dates ?? Always)),
    };

    /// <summary>The same for the tables of hospitals' outpatient claims.</summary>
    public static Snapshot WithHospitalEdits(this Snapshot data, PairEdits? pairs = null, UnitLimits? limits = null) => data with
    {
        HospitalPairs = pairs is null ? data.HospitalPairs : Dataset(data.HospitalPairs.Id, Release(pairs, Always) with { Name = "Synthetic hospital PTP part 1" }),
        HospitalUnitLimits = limits is null ? data.HospitalUnitLimits : Dataset(data.HospitalUnitLimits.Id, Release(limits, Always) with { Name = "Synthetic hospital MUEs" }),
    };

    /// <summary>The NCCI edit datasets loaded, with no edit in them: every edit check runs and matches nothing.</summary>
    public static Snapshot WithEmptyEdits(this Snapshot data) => data.WithEdits(Pairs(), Limits(), Limits(), AddOns()).WithHospitalEdits(Pairs(), Limits());

    /// <summary>Every NCCI edit dataset waits for its license to be accepted.</summary>
    public static Snapshot AwaitingLicense(this Snapshot data, bool cptContent) => data with
    {
        AwaitingLicense = new HashSet<string> { data.AddOnEdits.Id, data.HospitalPairs.Id, data.HospitalUnitLimits.Id, data.PractitionerPairs.Id, data.PractitionerUnitLimits.Id, data.SupplierUnitLimits.Id },
        CptContent = cptContent,
    };

    /// <summary>Synthetic PTP edits in effect from 2025: column one, column two and the modifier indicator.</summary>
    public static PairEdits Pairs(bool filtered = false, params (string One, string Two, char Modifier)[] edits) =>
        new(new SourceFile(Guid.Empty, "edit_ptp", "ptp.txt"), edits.Select((e, i) => (e.One, e.Two, On("2025-01-01"), (DateOnly?)null, e.Modifier, "Synthetic rationale", i + 1)), filtered);

    /// <summary>Synthetic MUEs: the code, its units and its adjudication indicator.</summary>
    public static UnitLimits Limits(bool filtered = false, params (string Code, decimal Units, int Indicator)[] limits) =>
        new(limits.Select((l, i) => (l.Code, Limit: new UnitLimit(l.Units, l.Indicator, "Synthetic rationale", Row("edit_mue", i + 1)))).ToFrozenDictionary(l => l.Code, l => l.Limit), filtered);

    /// <summary>Synthetic add-on code edits in effect from 2025: the add-on code, its type and a primary code.</summary>
    public static AddOnEdits AddOns(params (string AddOn, int Type, string? Primary)[] edits) =>
        new(edits.Select((e, i) => (e.AddOn, Edit: new AddOnEdit(e.Type, e.Primary, On("2025-01-01"), null, Row("edit_add_on", i + 1)))).GroupBy(e => e.AddOn).ToFrozenDictionary(g => g.Key, g => g.Select(e => e.Edit).ToArray()), false);

    public static PricingRequest Request(params LineRequest[] lines) => new() { Lines = lines };

    public static PricingRequest With(this PricingRequest request, DeductibleStatus status, decimal? remaining = null, int year = 2026) =>
        request with { Deductibles = new Dictionary<int, Deductible>(request.Deductibles) { [year] = new(status, remaining) } };

    public static PricingRequest Accept(this PricingRequest request, string date, params string[] lines) =>
        request with { ReferenceDates = [.. request.ReferenceDates, new AcceptedDate(lines.Length == 0 ? [.. request.Lines.Select(l => l.Id)] : lines, On(date))] };

    /// <summary>Prices, and checks what holds for every result.</summary>
    public static PricingResult Price(PricingRequest request, Snapshot data, params PaymentSystem[] systems)
    {
        var result = new PricingEngine(systems).Price(request, data);
        Invariants.Hold(result);
        return result;
    }

    /// <summary>
    /// Each line's allowed amounts, or the code of the reason it has none, on the last day that has data and, with every
    /// earlier rate offered, weeks after it.
    /// </summary>
    public static (string[] Loaded, string[] Earlier) LastDayAndAfter(PricingEngine engine, Snapshot data, params LineRequest[] lines)
    {
        var loaded = engine.Price(Request([.. lines.Select(l => l with { DateOfService = LastDay })]), data);
        var late = Request([.. lines.Select(l => l with { DateOfService = LastDay.AddDays(40) })]);
        var offer = engine.Price(late, data).Offer!;
        var after = engine.Price(offer.Sets.Aggregate(late, (r, s) => r.Accept($"{s.Date:O}", [.. s.Lines])), data);
        Invariants.Hold(loaded);
        Invariants.Hold(after);
        return (Shown(loaded.Requested!), after.Provisional is { } provisional ? Shown(provisional) : [.. lines.Select(l => offer.Refused[l.Id].Code)]);

        static string[] Shown(Encounter encounter) =>
            [.. encounter.Lines.Select(l => l.Unavailable?.Code ?? string.Join(", ", l.Estimates.Select(e => e.Amounts[AmountKind.Allowed].Show()).Distinct()))];
    }

    public static LineEstimate Estimate(this Encounter? encounter, string line = "1") => Assert.Single(encounter.Line(line).Estimates);

    public static LineResult Line(this Encounter? encounter, string id = "1") => Assert.Single(Assert.IsType<Encounter>(encounter).Lines, l => l.Line.Id == id);

    public static Total Total(this Encounter? encounter, AmountKind kind) => Assert.Single(Assert.IsType<Encounter>(encounter).Totals, t => t.Kind == kind);

    /// <summary>"10.00", "met 8.00, not met 10.00", or the reason there is none.</summary>
    public static string Show(this Amount amount) => amount.Status switch
    {
        AmountStatus.Available => amount.Value!.Value.ToString("0.00", CultureInfo.InvariantCulture),
        AmountStatus.Scenarios => string.Create(CultureInfo.InvariantCulture, $"met {amount.IfMet:0.00}, not met {amount.IfNotMet:0.00}"),
        _ => amount.Reason!.Code,
    };

    /// <summary>The fee schedule amount, allowed amount, Medicare payment and patient responsibility.</summary>
    public static string[] Show(this LineEstimate estimate)
    {
        // Relative values, units and shares are no dollars, so only a conversion factor turns them into some (ENG-03).
        Assert.All(
            estimate.Trace.Where(s => s.Result.Format == ValueFormat.Dollars),
            s => Assert.Contains(s.Inputs, i => i.Format == ValueFormat.Dollars || i.Name.Contains("onversion factor", StringComparison.Ordinal)));
        return [.. Enum.GetValues<AmountKind>().Select(k => estimate.Amounts[k].Show())];
    }

    public static string[] Codes(this IEnumerable<Reason> reasons) => [.. reasons.Select(r => r.Code)];
}

/// <summary>A synthetic payment system: each code has one rate for some dates.</summary>
internal sealed class SyntheticSystem(params (string Code, decimal Rate, DateRange Dates)[] rates) : PaymentSystem
{
    public string Name { get; init; } = "synthetic";

    public List<Adjustment> Rules { get; init; } = [];

    /// <summary>The NCCI edit tables its lines are tested against; none unless a test sets them.</summary>
    public EditSetting? Edits { get; init; }

    /// <summary>Whether it prices a line whatever Level I modifiers it has.</summary>
    public bool LevelOneModifiers { get; init; }

    public override bool ReadsLevelOneModifiers => LevelOneModifiers;

    public List<MethodChange> Methods { get; init; } = [];

    /// <summary>Says what is special about a line. Returns whether that settles its rate.</summary>
    public Func<LineContext, Draft, bool> Status { get; init; } = (_, _) => false;

    public Func<LineContext, Geography> Where { get; init; } = _ => Geography.Local;

    public Func<LineContext, IReadOnlyList<string?>> Within { get; init; } = l => [l.Line.Setting];

    /// <summary>The rate's share in a setting.</summary>
    public Dictionary<string, decimal> SettingRates { get; init; } = [];

    /// <summary>Codes that the deductible does not apply to.</summary>
    public string[] NoDeductible { get; init; } = [];

    public override string Id => Name;

    public override IReadOnlyList<string> BaseDatasets { get; } = ["hcpcs"];

    public override IReadOnlyList<Adjustment> Adjustments => Rules;

    public override EditSetting? EditSetting => Edits;

    public override IReadOnlyList<MethodChange> MethodChanges => Methods;

    public override IEnumerable<DateOnly> Changes => rates.SelectMany(r => new[] { r.Dates.From, r.Dates.Until });

    public static SyntheticSystem Of(decimal a, decimal b = 0, decimal c = 0) =>
        new([.. new[] { (Synthetic.A, a), (Synthetic.B, b), (Synthetic.C, c) }.Where(r => r.Item2 > 0).Select(r => (r.Item1, r.Item2, Synthetic.Always))]);

    public override bool Applies(LineContext line) => rates.Any(r => r.Code == line.Line.Code);

    public override IReadOnlyList<string?> Settings(LineContext line) => Within(line);

    public override CostShare CostShare(LineContext line) => base.CostShare(line) with { Deductible = !NoDeductible.Contains(line.Line.Code) };

    public override TraceValue? FindRate(LineContext line, Draft draft)
    {
        if (Status(line, draft))
        {
            return null;
        }

        draft.Geography = Where(line);
        var row = Array.FindIndex(rates, r => r.Code == line.Line.Code && r.Dates.Contains(line.Day));
        if (row < 0)
        {
            draft.Unavailable(new Reason(ReasonCodes.NoDataForDate, ("source", "The synthetic rates"), ("date", line.Day.ToString("O", CultureInfo.InvariantCulture))));
            return null;
        }

        draft.RateSource = new RateSource(RateOrigin.CmsDataset, Id, "Synthetic release", true);
        var rate = draft.Trace.Add("synthetic.rate", "Rate", Operation.Take, [new TraceValue("Published rate", rates[row].Rate, new RowSource(Id, Guid.Empty, "Synthetic release", Synthetic.Row("rates", row + 1), "rate"))]);
        return draft.Setting is { } setting && SettingRates.TryGetValue(setting, out var share)
            ? draft.Trace.Add("synthetic.setting", "Rate in the setting", Operation.Multiply, [rate, new TraceValue("Share", share, new StatedByRule("synthetic.setting"), ValueFormat.Percent)], true)
            : rate;
    }

    public override void Calculate(LineContext line, Draft draft, TraceValue rate) =>
        draft.Found(draft.Trace.Add("synthetic.units", "Fee schedule amount", Operation.Multiply, [rate, line.UnitsValue]));
}

/// <summary>A synthetic rule: of the lines of one session on one day, every one but the highest is paid at half.</summary>
internal sealed class HalfAfterFirst(int position = 1, DateRange? dates = null, bool asks = false) : Adjustment
{
    public override string Rule => "synthetic.half";

    public override int Position => position;

    public override DateRange Dates => dates ?? Synthetic.Always;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        line.Line.Session is null ? null : $"{line.Line.DateOfService:O} {line.Line.Session}";

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        asks && line.Line.Session is null && encounter.Count(e => e.Line.DateOfService == line.Line.DateOfService) > 1
            ? new Reason(ReasonCodes.MissingInput, ("input", "the session"), ("field", "session"))
            : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var (rank, draft) in linked.OrderByDescending(d => d.Running!.Value).Index().Skip(1))
        {
            draft.Change(Rule, "Half", Operation.Multiply, new TraceValue("Half", 0.5m, new StatedByRule(Rule), ValueFormat.Percent), true, [new TraceFact("Rank", $"{rank + 1}", new StatedByRule(Rule))]);
        }
    }
}

/// <summary>A synthetic reduction to 90 percent, whose data covers only some dates.</summary>
internal sealed class Reduction(DateRange data) : Adjustment
{
    public override string Rule => "synthetic.reduction";

    public override int Position => 5;

    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) => line.Line.Id;

    public override Reason? Lacks(LineContext line, IReadOnlyList<LineContext> encounter) =>
        data.Contains(line.Day) ? null : new Reason(ReasonCodes.NoDataForDate, ("source", "The synthetic reductions"), ("date", line.Day.ToString("O", CultureInfo.InvariantCulture)));

    public override void Apply(IReadOnlyList<Draft> linked) =>
        linked[0].Change(Rule, "Reduced", Operation.Multiply, new TraceValue("Reduction", 0.9m, new StatedByRule(Rule), ValueFormat.Percent), true);
}
