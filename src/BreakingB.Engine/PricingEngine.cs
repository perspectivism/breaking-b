using System.Collections.Frozen;
using System.Reflection;

namespace BreakingB.Engine;

/// <summary>
/// Prices requests (ENG-01). It has no state, clock, files or network: the same request and snapshot
/// always give the same result (ENG-02).
/// </summary>
public sealed class PricingEngine
{
    private const decimal Most = 999_999_999;
    private const string MostText = "999,999,999";

    private readonly IReadOnlyList<PaymentSystem> _systems;

    public PricingEngine(IEnumerable<PaymentSystem> systems)
    {
        _systems = [.. systems];
        foreach (var system in _systems)
        {
            CheckOrder(system);
        }
    }

    /// <summary>With every payment system this version has.</summary>
    public static PricingEngine Standard { get; } = new([new AmbulanceSystem(), new AnesthesiaSystem(), new AscSystem(), new DrugSystem(), new EquipmentSystem(), new LabSystem(), new OppsSystem(), new PhysicianSystem(), new VaccineAdministrationSystem()]);

    /// <summary>The build, which a result needs to be replayed (ING-19).</summary>
    public static string Version { get; } = typeof(PricingEngine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    internal IReadOnlyList<PaymentSystem> Systems => _systems;

    /// <summary>Every dataset each payment system reads, by its ID (ING-23).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Datasets => _systems.ToDictionary(s => s.Id, s => s.Datasets, StringComparer.Ordinal);

    /// <summary>
    /// For each payment system, the dates of service on which every base dataset it needs is loaded (ADM-06, ENG-11),
    /// before any change of method this version does not implement: a line can be priced on them, data permitting for
    /// its code. Between two ranges is a gap.
    /// </summary>
    public IReadOnlyList<SystemDates> PricingDates(Snapshot data) =>
        [.. _systems.OrderBy(s => s.Id, StringComparer.Ordinal).Select(s => new SystemDates(
            s.Id, s.BaseDatasets, Common([.. s.BaseDatasets.Select(d => data.Serves(d).ToList()), Implemented(s)])))];

    /// <summary>The datasets that list what each payment system prices: a code in none of them has no price.</summary>
    public IReadOnlySet<string> BaseDatasets => _systems.SelectMany(s => s.BaseDatasets).ToHashSet(StringComparer.Ordinal);

    // The dates before the system's first change of method that this version does not implement.
    private static List<DateRange> Implemented(PaymentSystem system) =>
        [new(DateOnly.MinValue, system.MethodChanges.Where(m => !m.Implemented).Select(m => m.From).DefaultIfEmpty(DateOnly.MaxValue).Min())];

    // The days every list of ranges contains, as ranges.
    private static List<DateRange> Common(IReadOnlyList<List<DateRange>> lists)
    {
        var days = lists.SelectMany(l => l).SelectMany(r => new[] { r.From, r.Until }).Distinct().Order().ToList();
        var ranges = new List<DateRange>();
        foreach (var (from, until) in days.Zip(days.Skip(1)))
        {
            if (!lists.All(l => l.Any(r => r.Contains(from))))
            {
                continue;
            }

            if (ranges.Count > 0 && ranges[^1].Until == from)
            {
                ranges[^1] = ranges[^1] with { Until = until };
            }
            else
            {
                ranges.Add(new DateRange(from, until));
            }
        }

        return ranges;
    }

    public PricingResult Price(PricingRequest request, Snapshot data)
    {
        var problems = Problems(request, data).ToList();
        var result = new PricingResult { Request = request, Bundle = data.Bundle, Cutoff = data.Cutoff, Notes = [.. Notes(request, data)] };
        if (problems.Count > 0)
        {
            return result with { Problems = problems };
        }

        var dates = new ReferenceDates(_systems, data, request);
        var requested = Evaluation.Of(_systems, request, data);
        var offer = dates.Offer(requested);
        var presentation = new Presentation(data, dates, offer);
        var rates = request.Lines.Where(l => l.SuppliedRate is not null).ToDictionary(l => l.Id, l => Refuse(l, requested, data));
        var supplied = rates.Where(r => r.Value is null).Select(r => r.Key).ToHashSet();
        var provisional = Provisional(request, data, dates, offer);
        return result with
        {
            Notes = [.. result.Notes, .. StillLoading(requested, data)],
            Requested = presentation.Show(requested),
            Provisional = provisional is null ? null : presentation.Show(provisional),
            Supplied = supplied.Count == 0 ? null : presentation.Show(Evaluation.Of(_systems, request, data, new EvaluationOptions { Supplied = supplied })),
            RefusedRates = rates.Where(r => r.Value is not null).ToDictionary(r => r.Key, r => r.Value!),
            Offer = Remaining(offer, provisional),
        };
    }

    // Anything a line's payment systems read for its day that is still being loaded can change its amounts, so the result
    // says so (ENG-14). A line no system took yet may turn out to be any system's.
    private IEnumerable<Reason> StillLoading(Evaluation requested, Snapshot data)
    {
        if (data.Loading.Count == 0)
        {
            return [];
        }

        var left = requested.Lines.SelectMany(l => data.LoadingOf(
            (l.Gap?.Code == ReasonCodes.StillLoading ? _systems : l.Drafts.Select(d => d.System)).SelectMany(s => s.Datasets).ToHashSet(StringComparer.Ordinal), l.Basis.Day))
            .Distinct().Order(StringComparer.Ordinal).ToList();
        return left.Count > 0 ? [Snapshot.StillLoading(string.Join(", ", left))] : [];
    }

    /// <summary>
    /// The payment systems whose base amounts for a day are in: those that still wait for a file, or for rows a license now
    /// lets in, are not (ENG-14).
    /// </summary>
    public IReadOnlySet<string> Ready(Snapshot data, DateOnly day) =>
        _systems.Where(s => s.BaseDatasets.All(d => data.Serves(d).Any(r => r.Contains(day))) && data.LoadingOf(s.BaseDatasets.ToHashSet(StringComparer.Ordinal), day).Count == 0)
            .Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>The datasets a payment system prices from that have nothing in use for a day.</summary>
    public IReadOnlyList<string> Missing(Snapshot data, DateOnly day, string system) =>
        [.. _systems.Single(s => s.Id == system).BaseDatasets.Where(d => !data.Serves(d).Any(r => r.Contains(day)))];

    /// <summary>Whether a file that lists codes for a day is still to come, so that a code not found may be in it (ENG-14).</summary>
    public bool ListsLoading(Snapshot data, DateOnly day) => data.LoadingOf(BaseDatasets, day).Count > 0;

    /// <summary>The inputs that matter for a line, and the dates it can be priced on (ENG-06, ENG-11).</summary>
    /// <param name="dates">Whether to find the dates, which evaluates the line once for each day its data changes.</param>
    /// <param name="earlier">Whether a line without rates for its date will be priced with earlier ones, so what they need is required.</param>
    public RequiredInputs Inputs(LineRequest line, Snapshot data, bool dates = true, bool earlier = false)
    {
        if (Problems(line).FirstOrDefault() is { } problem)
        {
            return new RequiredInputs([], [], problem, []);
        }

        var available = dates ? new ReferenceDates(_systems, data).Available(line) : [];
        var basis = new DateBasis(line.DateOfService, false);
        var evaluated = Evaluation.Of(_systems, new PricingRequest { Lines = [line] }, data).Lines[0];
        var systems = evaluated.Drafts.Select(d => d.System).Distinct().ToList();

        var paid = systems;

        // Without rates for its date, a line may still get an estimate with earlier ones, and that asks for what its code needs
        // on their date (ENG-12). None of it gives an amount on the date of service, so none is required here.
        var search = new ReferenceDates(_systems, data);
        var noRates = !evaluated.HasBase && evaluated.NeedsAnotherDate;
        var nearest = noRates ? search.Nearest([line], [line]).GetValueOrDefault(line.Id) : null;
        var refused = nearest is not null && ReferenceDates.Refuses(nearest) ? nearest : null;
        var before = refused is null ? nearest : null;
        if (before is not null)
        {
            basis = before.Basis;
            systems = [.. before.Drafts.Select(d => d.System).Distinct()];
        }

        var context = new LineContext(line, basis, data);
        var parts = systems.SelectMany(s => s.Parts(context).Select(p => (System: s, Line: p))).ToList();
        InputNeed[] common =
        [
            new("units", false, "The number of units of service.", []) { Default = "1" },
            .. systems.Any(s => s.Adjustments.OfType<ChargeCap>().Any()) ? [new InputNeed("charge", false, "Medicare pays on the lesser of the charge and the fee schedule amount.", []) { Rule = systems.SelectMany(s => s.Adjustments.OfType<ChargeCap>()).First().Rule }] : Array.Empty<InputNeed>(),
            .. parts.Any(p => p.System.CostShare(p.Line).Deductible)
                ? [new InputNeed("deductible", false, "How much of the annual deductible is left changes what Medicare and the patient pay.", ["unknown", "met", "notMet", "partlyMet"]) { Rule = "common.deductible" }]
                : Array.Empty<InputNeed>(),
        ];
        // What a facility and the clinician are each asked for the same reason is asked once.
        var own = parts.SelectMany(p => p.System.Inputs(p.Line)).DistinctBy(i => (i.Input, i.Rule, i.Reason)).ToList();
        if (line.Setting is null && own.All(o => o.Input != "setting") && FacilitySettings(context) is { Length: > 0 } settings)
        {
            own.Add(new InputNeed("setting", false, "An ambulatory surgical center or a hospital outpatient department is paid an amount of its own.", settings));
        }

        InputNeed[] needs = [.. own, .. common.Where(c => own.All(o => o.Input != c.Input))];
        return new RequiredInputs(
            before is null || earlier ? needs : [.. needs.Select(n => n with { Required = false })],
            [.. paid.Select(s => s.Id)],
            evaluated.Gap ?? Refused(evaluated),
            available)
        {
            NoRates = noRates,
            MayBeEquipment = MayBeEquipment(evaluated.Drafts.Count > 0 || !noRates ? evaluated : nearest ?? search.Later(line) ?? evaluated, data),
            NearestSystems = nearest is null ? [] : [.. nearest.Drafts.Select(d => d.System.Id).Distinct()],
            NearestRefusal = refused is null ? null : ReferenceDates.Why(refused),
            Lacks = LackOf(earlier && nearest is not null ? nearest : evaluated),
            Coverage = CodeCoverage.Of(data, line.Code, line.DateOfService),
            Edits = CodingEdits.Facts(line.Code, line.DateOfService, parts.Select(p => p.System.EditSettingOf(p.Line)).OfType<EditSetting>(), data),
        };
    }

    // Whether the equipment fee schedule takes the line, or the contractor prices such an item, or its code or a modifier is on
    // no list for the day, so nothing says what the service is.
    private static bool MayBeEquipment(EvaluatedLine line, Snapshot data) =>
        line.Drafts.Any(d => d.System is EquipmentSystem)
        || line.Gap?.Code switch
        {
            ReasonCodes.ContractorPriced => EquipmentSystem.ForContractor(new LineContext(line.Request, line.Basis, data)),
            ReasonCodes.CodeEnded or ReasonCodes.CodeNotYet or ReasonCodes.CodeUnknown
                or ReasonCodes.ModifierEnded or ReasonCodes.ModifierNotYet or ReasonCodes.ModifierUnknown => true,
            _ => false,
        };

    // Why no payment system has a fee schedule amount for a line; null when one has.
    private static Reason? LackOf(EvaluatedLine line) =>
        line.Drafts.Count > 0 && line.Drafts.All(d => d.FeeGap is not null) ? line.Drafts[0].FeeGap : null;

    // Why every payment system for the line refuses it as entered, such as for modifiers that conflict or a fraction of a
    // unit, which only an edit to the line can change (EDI-07); null when one can price it.
    private static Reason? Refused(EvaluatedLine line) =>
        line.Drafts.Count > 0 && line.Drafts.All(d => d.FeeGap?.Code is ReasonCodes.InputInvalid or ReasonCodes.ModifiersConflict) ? line.Drafts[0].FeeGap : null;

    // The facility settings whose payment systems list the code, where no other input offers them (PS-ASC, PS-06): a code
    // only they pay, such as a drug or a clinic visit, is otherwise priced as if in an office.
    private static string[] FacilitySettings(LineContext line) =>
        [.. AscSystem.Lists(line) ? [AscSystem.Setting] : Array.Empty<string>(), .. OppsSystem.RowOf(line) is { Indicator: not ("A" or "Y") } ? [OppsSystem.Setting] : Array.Empty<string>()];

    // What a publication cutoff means for the request (ING-19).
    private static IEnumerable<Reason> Notes(PricingRequest request, Snapshot data)
    {
        if (data.Cutoff is not { } cutoff)
        {
            yield break;
        }

        yield return new Reason(ReasonCodes.PublishedAsOf, ("cutoff", Reason.Day(cutoff)));
        foreach (var release in data.LeftOut.Where(r => request.Lines.Any(l => r.Dates.Contains(l.DateOfService))))
        {
            yield return new Reason(ReasonCodes.ObservedAfterCutoff, ("release", release.Name), ("day", Reason.Day(release.FirstObserved)), ("cutoff", Reason.Day(cutoff)));
        }
    }

    // Two rules that could both apply at one position, with no declared relation, would depend on the order they are listed in.
    private static void CheckOrder(PaymentSystem system)
    {
        foreach (var same in system.Adjustments.GroupBy(a => a.Position))
        {
            var rules = same.ToList();
            for (var i = 0; i < rules.Count; i++)
            {
                for (var j = i + 1; j < rules.Count; j++)
                {
                    var (a, b) = (rules[i], rules[j]);
                    if (a.Dates.From < b.Dates.Until && b.Dates.From < a.Dates.Until && !a.Excludes.Contains(b.Rule) && !b.Excludes.Contains(a.Rule))
                    {
                        throw new ArgumentException($"{system.Id}: {a.Rule} and {b.Rule} have the same position.", nameof(system));
                    }
                }
            }
        }
    }

    // The sets that the caller has not accepted, or whose accepted date no longer serves.
    private static ReferenceOffer? Remaining(ReferenceOffer? offer, Evaluation? provisional)
    {
        var honored = provisional?.Lines.Where(l => l.Basis.Provisional && l.Gap is null).Select(l => l.Request.Id).ToHashSet() ?? [];
        var sets = offer?.Sets.Where(s => !s.Lines.All(honored.Contains)).ToList() ?? [];
        var refused = offer?.Refused.Where(r => !honored.Contains(r.Key)).ToDictionary() ?? [];
        return sets.Count + refused.Count == 0 ? null : new ReferenceOffer(sets, refused);
    }

    private static bool IsMoney(decimal amount) => decimal.Round(amount, 2) == amount;

    private static Reason Invalid(string input, string problem, string field) => new(ReasonCodes.InputInvalid, ("input", input), ("problem", problem), ("field", field));

    private Evaluation? Provisional(PricingRequest request, Snapshot data, ReferenceDates dates, ReferenceOffer? offer)
    {
        if (request.ReferenceDates.Count == 0)
        {
            return null;
        }

        var chosen = new Dictionary<string, DateOnly>();
        var leftOut = new Dictionary<string, Reason>();
        foreach (var accepted in request.ReferenceDates)
        {
            if (dates.Ineligible(accepted, [.. request.Lines.Where(l => accepted.Lines.Contains(l.Id))]) is { } reasons)
            {
                foreach (var (line, reason) in reasons)
                {
                    leftOut.Add(line, reason);
                }
            }
            else
            {
                foreach (var line in accepted.Lines)
                {
                    chosen.Add(line, accepted.Date);
                }
            }
        }

        // A line whose code or modifier the nearest data says is not valid is out for that, not for want of rates: it counts
        // in no edit of the others, as on a date with rates.
        foreach (var (line, reason) in CodingEdits.NotValid(offer?.Refused ?? FrozenDictionary<string, Reason>.Empty).Where(r => !chosen.ContainsKey(r.Key)))
        {
            leftOut.TryAdd(line, reason);
        }

        // One refused for anything else is on the claim all the same: the others are priced as if it were seen on their day.
        var beside = dates.Beside(request.Lines, offer, chosen).ToDictionary(b => b.Key, b => (b.Value.Days, leftOut.GetValueOrDefault(b.Key, b.Value.Why)));
        foreach (var line in beside.Keys)
        {
            leftOut.Remove(line);
        }

        return Evaluation.Of(_systems, request, data, new EvaluationOptions { ReferenceDates = chosen, LeftOut = leftOut, Beside = beside });
    }

    // Why a line's supplied rate cannot be used (ENG-13).
    private Reason? Refuse(LineRequest line, Evaluation requested, Snapshot data)
    {
        var rate = line.SuppliedRate!;
        var context = new LineContext(line, new DateBasis(line.DateOfService, false), data);
        if (data.Codes.On(line.DateOfService) is not { } codes || Evaluation.Invalid(line, codes.Data, line.DateOfService, data.DentalContent) is not null)
        {
            return new Reason(ReasonCodes.RateCodeUnknown);
        }

        if (rate is { Finding: not null, Traceable: false })
        {
            return new Reason(ReasonCodes.RateNotTraceable);
        }

        if (rate is { Finding: not null, Mismatch: { } what })
        {
            return new Reason(ReasonCodes.RateMismatch, ("what", what));
        }

        if (_systems.FirstOrDefault(s => s.Id == rate.System) is not { } system)
        {
            return new Reason(ReasonCodes.RateMismatch, ("what", "payment system"));
        }

        var evaluated = requested.Lines.Single(l => l.Request.Id == line.Id);
        var drafts = evaluated.Drafts.Where(d => d.System == system).ToList();

        // A rate for a service the facility and the clinician each bill a part of does not say whose part it is.
        if (system.Parts(context) is not [var part])
        {
            return drafts.Count > 0 && drafts.All(d => d.HasBase) ? new Reason(ReasonCodes.RateNotNeeded) : PhysicianSystem.PartUnknown(context);
        }

        if (system.Refuses(rate, part) is { } refused)
        {
            return refused;
        }

        if (drafts.Any(d => d.HasBase))
        {
            return new Reason(ReasonCodes.RateNotNeeded);
        }

        // Only a missing rate can be supplied, not an input or a rule.
        var why = drafts.Select(d => d.FeeGap).FirstOrDefault() ?? evaluated.Gap;
        if (why is not null && !why.Definition.NextSteps.Contains("suppliedRate"))
        {
            return new Reason(ReasonCodes.RateRulesMissing, ("what", why.Text), ("field", why.Details.GetValueOrDefault("field", "suppliedRate")));
        }

        return system.Settings(part).Count > 1 ? new Reason(ReasonCodes.RateMismatch, ("what", "setting"))
            : system.Qualifying(part).Count > 1 ? new Reason(ReasonCodes.RateMismatch, ("what", "qualifying Alternative Payment Model participant status"))
            : Evaluation.Unimplemented(system, line) is { } change ? new Reason(ReasonCodes.RateRulesMissing, ("what", change.Text))
            : null;
    }

    private static IEnumerable<Reason> Problems(PricingRequest request, Snapshot data)
    {
        if (data is { Cutoff: { } cutoff, FirstPublished: { } first })
        {
            yield return new Reason(ReasonCodes.BeforeFirstRelease, ("cutoff", Reason.Day(cutoff)), ("first", Reason.Day(first)), ("field", "cutoff"));
        }

        if (request.Lines.Count == 0)
        {
            yield return Invalid("The request", "it has no lines", "lines");
        }

        foreach (var same in request.Lines.GroupBy(l => l.Id).Where(g => g.Count() > 1))
        {
            yield return Invalid($"Line {same.Key}", "another line has the same ID", "id");
        }

        foreach (var problem in request.Lines.SelectMany(Problems))
        {
            yield return problem;
        }

        foreach (var (year, deductible) in request.Deductibles)
        {
            if (deductible.Status == DeductibleStatus.PartlyMet && deductible.Remaining is null or < 0 or > Most)
            {
                yield return Invalid("The remaining deductible", $"it needs an amount for {year}", "deductible");
            }
            else if (deductible.Remaining is { } entered && !IsMoney(entered))
            {
                yield return Invalid("The remaining deductible", "it must be in dollars and cents", "deductible");
            }
            else if (deductible.Remaining is { } remaining && year is >= 1 and <= 9999 && data.Policy.Find(Policy.Deductible, new DateOnly(year, 1, 1)) is { } annual && remaining > annual.Value)
            {
                yield return new Reason(
                    ReasonCodes.DeductibleTooLarge,
                    ("year", year.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    ("maximum", new TraceValue(string.Empty, annual.Value, new PolicySource(annual)).ToString()),
                    ("field", "deductible"));
            }
        }

        var accepted = request.ReferenceDates.SelectMany(r => r.Lines.Select(l => (Line: l, r.Date))).ToList();
        if (request.ReferenceDates.Any(r => r.Lines.Count == 0))
        {
            yield return Invalid("The reference date", "it names no lines", "referenceDates");
        }

        foreach (var (line, date) in accepted)
        {
            if (request.Lines.FirstOrDefault(l => l.Id == line) is not { } found)
            {
                yield return Invalid("The reference date", $"there is no line {line}", "referenceDates");
            }
            else if (date >= found.DateOfService)
            {
                yield return Invalid("The reference date", $"it is not before the date of service of line {line}", "referenceDates");
            }
        }

        foreach (var twice in accepted.GroupBy(a => a.Line).Where(g => g.Count() > 1))
        {
            yield return Invalid("The reference date", $"line {twice.Key} has more than one", "referenceDates");
        }
    }

    private static IEnumerable<Reason> Problems(LineRequest line)
    {
        if (string.IsNullOrWhiteSpace(line.Code))
        {
            yield return Invalid("The code", "it is blank", "code");
        }

        if (line.Units is <= 0 or > Most)
        {
            yield return Invalid("Units", $"it must be more than zero and at most {MostText}", "units");
        }
        else if (line.Units is { } units && decimal.Round(units, 3) != units)
        {
            yield return Invalid("Units", "it has more than three decimal places", "units");
        }

        if (line.Charge is < 0 or > Most)
        {
            yield return Invalid("The charge", $"it must be from zero to {MostText}", "charge");
        }
        else if (line.Charge is { } charge && !IsMoney(charge))
        {
            yield return Invalid("The charge", "it must be in dollars and cents", "charge");
        }

        if (line.RentalMonth is <= 0)
        {
            yield return Invalid("The rental month", "the first is 1", "rentalMonth");
        }

        if (line.Patients is <= 0)
        {
            yield return Invalid("The number of patients", "it must be at least 1", "patients");
        }

        if (line.Zip is { } zip && !(zip.Length is 5 or 9 && zip.All(char.IsAsciiDigit)))
        {
            yield return Invalid("The ZIP code", "it must have five or nine digits", "zip");
        }

        if (line.Cbsa is { } area && !(area.Length is 2 or 5 && area.All(char.IsAsciiDigit)))
        {
            yield return Invalid("The CBSA", "it must have five digits, or two for a state's rural areas", "cbsa");
        }

        if (line.Ccn is { } ccn && !(ccn.Length == 6 && ccn.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c))))
        {
            yield return Invalid("The CCN", "it must have six digits or capital letters", "ccn");
        }

        if (line.SuppliedRate is { Amount: <= 0 or > Most })
        {
            yield return Invalid("The supplied rate", $"it must be more than zero and at most {MostText}", "suppliedRate");
        }
    }
}

/// <summary>The dates of service a payment system's base datasets are all loaded for.</summary>
public sealed record SystemDates(string System, IReadOnlyList<string> Datasets, IReadOnlyList<DateRange> Ranges);

/// <param name="Systems">The payment systems that pay for the code.</param>
/// <param name="Unavailable">Why the line cannot be priced on its date, if it cannot.</param>
public sealed record RequiredInputs(IReadOnlyList<InputNeed> Inputs, IReadOnlyList<string> Systems, Reason? Unavailable, IReadOnlyList<DateRange> AvailableDates)
{
    /// <summary>Whether the line has no rates for its date.</summary>
    public bool NoRates { get; init; }

    /// <summary>
    /// Whether the line is equipment, a brace or a supply, which a fee schedule or the contractor prices, or may be one, its
    /// code or a modifier being on no list. For a date without data, as the nearest day that has some says, earlier or later.
    /// </summary>
    public bool MayBeEquipment { get; init; }

    /// <summary>For a line whose date has no rates, the payment systems that take its code on the last day before it with data; else empty.</summary>
    public IReadOnlyList<string> NearestSystems { get; init; } = [];

    /// <summary>Why that day's data gives the line no amount as entered; null when it gives one or asks for an input.</summary>
    public Reason? NearestRefusal { get; init; }

    /// <summary>Why no payment system has a fee schedule amount for the line as entered; null when one has.</summary>
    public Reason? Lacks { get; init; }

    /// <summary>CMS's coverage indicator on the date of service; null when the code was not found (CODE-06).</summary>
    public CodeCoverage? Coverage { get; init; }

    /// <summary>The code's own coding edits on the date of service (CODE-07).</summary>
    public IReadOnlyList<EditFact> Edits { get; init; } = [];
}
