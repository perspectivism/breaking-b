using System.ComponentModel;
using BreakingB.Catalog;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>
/// A request that cannot be priced at all, with the fields RES-04 names. REST sends it as problem
/// details; MCP returns it as structured output.
/// </summary>
public sealed record UnpricedBody
{
    public required string Reason { get; init; }

    public required string Detail { get; init; }

    public string? Line { get; init; }

    public DateOnly? DateOfService { get; init; }

    public required IReadOnlyList<DateRangeBody> AvailablePricingDates { get; init; }

    [Description("Every amount, null: none is known.")]
    public required IReadOnlyDictionary<string, string?> Amounts { get; init; }

    public required IReadOnlyList<NextStepBody> NextSteps { get; init; }

    public CatalogStateBody? Data { get; init; }

    public OfferBody? Offer { get; init; }

    [Description("The code's CMS coverage indicator, as on a priced line (CODE-06); null when the code is not in the code file.")]
    public CoverageBody? Coverage { get; init; }

    [Description("Supplied rates that were not used, each with the reason, as on a priced response (ENG-13); empty when none was refused.")]
    public IReadOnlyList<LineReason> RefusedRates { get; init; } = [];
}

/// <summary>A claim's links to the other claims of its uploaded file (EDI-14), and what its job withholds.</summary>
/// <param name="Lines">The lines of earlier claims for the same patient and billing provider.</param>
/// <param name="Unlinked">Whether the claim's patient or billing provider could not be matched reliably.</param>
public sealed record ClaimLinks(IReadOnlyList<LinkedLine> Lines, bool Unlinked)
{
    /// <summary>By line, why the job withholds its estimates other than the practitioner's (<see cref="PricingRequest.Withheld"/>).</summary>
    public IReadOnlyDictionary<string, Reason> Withheld { get; init; } = new Dictionary<string, Reason>();

    /// <summary>The claim's lines held out of pricing (<see cref="PricingRequest.HeldOut"/>).</summary>
    public IReadOnlyList<HeldLine> HeldOut { get; init; } = [];

    /// <summary>By line, the deductible and coinsurance a remittance reports, for payment reconciliation (<see cref="PricingRequest.Reported"/>).</summary>
    public IReadOnlyDictionary<string, ReportedShare> Reported { get; init; } = new Dictionary<string, ReportedShare>();

    /// <summary>Whether the claim names Medicare as a later payer (<see cref="PricingRequest.MedicareSecondary"/>).</summary>
    public bool MedicareSecondary { get; init; }
}

/// <summary>One of: field errors, a request that cannot be priced, or a result.</summary>
public sealed record PricingOutcome(IReadOnlyList<FieldError> Errors, UnpricedBody? Unpriced, PriceResponse? Result)
{
    /// <summary>The engine's result behind it, for telemetry; null when the request could not be read.</summary>
    internal PricingResult? Priced { get; init; }

    /// <summary>
    /// The whole answer of a request that cannot be priced, its line with the reason, for rates shown while a person types:
    /// there, a line with no rate yet is expected, not an error (WS-08).
    /// </summary>
    public PriceResponse? Preview { get; init; }
}

/// <summary>Pricing for every channel: the REST API and MCP call the same methods (MCP-01).</summary>
public sealed class PricingService(Snapshots snapshots)
{
    private static readonly PricingEngine Engine = PricingEngine.Standard;

    /// <param name="channel">Where the request came from, one of <see cref="Channels"/>, for telemetry only.</param>
    /// <param name="links">For a claim in an uploaded file, the claims it is linked to (EDI-14); no other channel has them.</param>
    public async Task<PricingOutcome> PriceAsync(PriceRequestBody body, LoadRights rights, DateOnly today, string channel, ClaimLinks? links = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var outcome = await PriceAsync(body, rights, today, links);
        PricingMetrics.Record(channel, outcome.Priced, outcome switch
        {
            { Result: not null } => "priced",
            { Unpriced: not null } => "unpriced",
            _ => "invalid",
        }, started);
        return outcome;
    }

    private async Task<PricingOutcome> PriceAsync(PriceRequestBody body, LoadRights rights, DateOnly today, ClaimLinks? links)
    {
        var (request, errors, data) = await ReadAsync(body);
        if (request is null)
        {
            return new PricingOutcome(errors, null, null);
        }

        if (links is not null)
        {
            request = request with { Linked = links.Lines, Unlinked = links.Unlinked, Withheld = links.Withheld, Reported = links.Reported, HeldOut = links.HeldOut, MedicareSecondary = links.MedicareSecondary };
        }

        var result = Engine.Price(request, data!);
        var writer = new ResultWriter(body.Include.Contains(RequestReader.Trace), Advice(rights, today));
        if (Invalid(result) is { Count: > 0 } invalid)
        {
            return new PricingOutcome(invalid, null, null) { Priced = result };
        }

        var response = writer.Write(result, body);
        if (body.CompareDates.Count > 0 || body.DateRange is not null)
        {
            var (comparison, error) = History.Compare(Engine, request, data!, body.CompareDates, body.DateRange);
            if (error is not null)
            {
                return new PricingOutcome([error], null, null);
            }

            response = response with { Comparison = comparison };
        }

        // A single request with no amount at all is unpriced (RES-04); one priced as of an accepted date, or with a supplied rate, is not.
        if (result.Requested!.Lines is [var only] && Unavailable(only) is { } requested
            && !(result.Provisional?.Lines ?? []).Concat(result.Supplied?.Lines ?? []).Any(l => Unavailable(l) is null))
        {
            // An accepted date that can no longer be used says so, before what it was meant to fill.
            var (why, line) = result.Provisional?.Lines is [var accepted] && Unavailable(accepted) is { } refused
                ? (refused, response.Provisional!.Lines[0])
                : (requested, response.Lines[0]);
            var steps = line.Attention.Concat(line.Estimates.SelectMany(e => e.Attention)).Where(a => a.Reason == why.Code).SelectMany(a => a.NextSteps);
            return new PricingOutcome([], Unpriced(
                why, line.Id, line.Input.DateOfService, line.AvailablePricingDates, [.. steps.DistinctBy(s => (s.Action, s.Value))], line.Data, response.Offer) with
            { Coverage = line.Coverage, RefusedRates = response.RefusedRates }, null)
            { Priced = result, Preview = response };
        }

        return new PricingOutcome([], null, response) { Priced = result };
    }

    /// <summary>
    /// Marks the codes from uploaded CPT files that no CMS pricing file loaded for the date lists (CPT-03): no payment
    /// system has the code, as pricing would find. Nothing is marked unless every fee schedule that lists Level I codes
    /// has a release for the date loaded with its Level I rows, since otherwise the answer is not known.
    /// </summary>
    public SearchResponse MarkNotPriced(SearchResponse found, DateOnly date)
    {
        if (snapshots.Current is { } current && Engine.ListsLoading(current, date))
        {
            return found with { StillLoading = true };
        }

        if (snapshots.Current is not { } data
            || new[] { data.Physician.On(date)?.Release, data.Lab.On(date)?.Release, data.BaseUnits.On(date)?.Release, data.Drugs.On(date)?.Release }
                .Any(r => r is null || data.WithoutLevelOne.Contains(r.Value)))
        {
            return found;
        }

        return found with
        {
            Items = [.. found.Items.Select(item =>
                CodeShape.IsLevelOne(item.Code) && item.Descriptions.Any(d => d.Source == SearchService.Ama)
                    && Engine.Inputs(new LineRequest { Id = "1", Code = item.Code, DateOfService = date }, data, dates: false).Unavailable?.Code == ReasonCodes.NoPaymentSystem
                    ? item with { NotPricedByMedicare = true }
                    : item)],
        };
    }

    /// <param name="dates">Whether to list the dates each line can be priced on; bulk intake does not need them.</param>
    /// <param name="earlier">Whether lines without rates for their date will be priced with earlier ones, so what they need is required.</param>
    public async Task<(RequiredInputsResponse? Result, IReadOnlyList<FieldError> Errors)> InputsAsync(PriceRequestBody body, bool dates = true, bool earlier = false)
    {
        var (request, errors, data) = await ReadAsync(body);
        if (request is null)
        {
            return (null, errors);
        }

        return (new RequiredInputsResponse([.. request.Lines.Select(line =>
        {
            var inputs = Engine.Inputs(line, data!, dates, earlier);
            return new LineInputs(
                line.Id,
                inputs.Systems,
                [.. inputs.Inputs.Where(i => i.Required).Select(Input)],
                [.. inputs.Inputs.Where(i => !i.Required).Select(Input)],
                inputs.Unavailable is { } reason ? ResultWriter.Reason(reason) : null,
                [.. inputs.AvailableDates.Select(ResultWriter.Range)])
            {
                NoRates = inputs.NoRates,
                MayBeEquipment = inputs.MayBeEquipment,
                NearestSystems = inputs.NearestSystems,
                NearestRefusal = inputs.NearestRefusal is { } refusal ? ResultWriter.Reason(refusal) : null,
                Lacks = inputs.Lacks,
                Coverage = inputs.Coverage is { } coverage ? ResultWriter.Coverage(coverage) : null,
                Edits = [.. inputs.Edits.Select(e => new EditFactBody(e.Rule, e.Table, ResultWriter.Reason(e.Text), e.Source is { } source ? ResultWriter.Source(source) : null)
                {
                    Primaries = e.Primaries,
                    Notes = [.. e.Notes.Select(ResultWriter.Reason)],
                })],
            };
        })]), []);

        static InputBody Input(InputNeed need) => new(need.Input, need.Reason, need.Choices)
        {
            Default = need.Default,
            Rule = need.Rule,
            Indicator = need.Indicator is { } indicator ? new FactBody(indicator.Name, indicator.Value, ResultWriter.Source(indicator.Source)) : null,
        };
    }

    public async Task<(PolicyEvaluationResponse? Result, IReadOnlyList<FieldError> Errors)> ChecksAsync(PriceRequestBody body)
    {
        var (result, errors) = await EvaluateAsync(body);
        return result is null ? (null, errors) : (new PolicyEvaluationResponse(
            result.Bundle?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [.. Lines(result).Select(l => new LineChecks(
                l.Line.Id,
                l.Unavailable is { } reason ? ResultWriter.Reason(reason) : null,
                [.. l.Estimates.Select(e => new EstimateChecks(e.System, e.Setting, [.. e.Checks.Select(ResultWriter.Check)], ResultWriter.QpStatus(e.Qualifying)))]))]), []);
    }

    public async Task<(ExplanationResponse? Result, IReadOnlyList<FieldError> Errors)> ExplainAsync(PriceRequestBody body)
    {
        var (result, errors) = await EvaluateAsync(body);
        return result is null ? (null, errors) : (new ExplanationResponse(
            result.Bundle?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            result.EngineVersion,
            [.. Lines(result).Select(Steps)],
            result.Supplied is { } supplied ? [.. supplied.Lines.Select(Steps)] : null), []);
    }

    private static LineSteps Steps(LineResult line) => new(
        line.Line.Id,
        [.. line.Estimates.Select(e => new EstimateSteps(e.System, e.Setting, [.. e.Trace.Select(ResultWriter.Step)], ResultWriter.QpStatus(e.Qualifying)))]);

    private static UnpricedBody Unpriced(
        Reason reason, string? line, DateOnly? date, IReadOnlyList<DateRangeBody> dates, IReadOnlyList<NextStepBody> steps, CatalogStateBody? data, OfferBody? offer) => new()
        {
            Reason = reason.Code,
            Detail = reason.Text,
            Line = line,
            DateOfService = date,
            AvailablePricingDates = dates,
            Amounts = Enum.GetValues<AmountKind>().ToDictionary(ResultWriter.Kind, _ => (string?)null),
            NextSteps = steps,
            Data = data,
            Offer = offer,
        };

    /// <summary>Why a line has no amount at all; null when it has one.</summary>
    internal static Reason? Unavailable(LineResult line) =>
        line.Unavailable
        ?? (line.Estimates.Count > 0 && line.Estimates.All(e => e.Amounts.Values.All(a => a.Status == AmountStatus.Unavailable))
            ? line.Estimates[0].Amounts[AmountKind.FeeSchedule].Reason
            : null);

    // The lines as accepted: provisional where the caller accepted a reference date.
    private static IEnumerable<LineResult> Lines(PricingResult result) =>
        result.Requested?.Lines.Select(l => result.Provisional?.Lines.FirstOrDefault(p => p.Line.Id == l.Line.Id && p.Estimates.Count > 0) ?? l) ?? [];

    private CatalogAdvice? Advice(LoadRights rights, DateOnly today) => snapshots.Catalog is { } catalog ? new CatalogAdvice(catalog, rights, today) : null;

    private async Task<(PricingResult? Result, IReadOnlyList<FieldError> Errors)> EvaluateAsync(PriceRequestBody body)
    {
        var (request, errors, data) = await ReadAsync(body);
        if (request is null)
        {
            return (null, errors);
        }

        var result = Engine.Price(request, data!);
        return Invalid(result) is { Count: > 0 } invalid ? (null, invalid) : (result, []);
    }

    /// <summary>
    /// The yearly Part B deductible of each year the request has a date of service in, and of today's, from the data that
    /// prices it (ADJ-05); none where the request cannot be read.
    /// </summary>
    public async Task<IReadOnlyList<(int Year, PolicyParameter Amount)>> DeductiblesAsync(PriceRequestBody body, DateOnly today)
    {
        var (_, _, data) = await ReadAsync(body);
        return data is null ? [] : [.. body.Lines.Select(l => l.DateOfService ?? today).Append(today).DistinctBy(d => d.Year).OrderBy(d => d.Year).SelectMany(d => data.Policy.Find(Policy.Deductible, d) is { } amount ? new[] { (d.Year, amount) } : [])];
    }

    /// <summary>
    /// What the engine refuses in a request that reads well, such as a remaining deductible over the year's, as
    /// field errors (ADJ-07, DSN-09): invalid input, never an estimate that is unavailable.
    /// </summary>
    private static List<FieldError> Invalid(PricingResult result) =>
        [.. result.Problems.Select(p => new FieldError(
            p.Details.GetValueOrDefault("field") switch
            {
                "cutoff" => "publishedAsOf",
                "deductible" when p.Details.GetValueOrDefault("year") is { } year => $"settings.deductible.{year}.remaining",
                "deductible" => "settings.deductible",
                "referenceDates" => "referenceDates",

                // RequestReader checks every line field the engine does, so this names a rule added to one and not the other.
                _ => "lines",
            },
            p.Text))];

    /// <summary>The data a bundle prices with, the current data when it is null; null when the bundle is gone.</summary>
    public async Task<Snapshot?> DataAsync(long? bundle, DateOnly? publishedAsOf = null)
    {
        try
        {
            return await snapshots.ForAsync(bundle, publishedAsOf);
        }
        catch (UnknownBundleException)
        {
            return null;
        }
    }

    private async Task<(PricingRequest? Request, IReadOnlyList<FieldError> Errors, Snapshot? Data)> ReadAsync(PriceRequestBody body)
    {
        var (request, errors) = RequestReader.Read(body);
        if (request is null)
        {
            return (null, errors, null);
        }

        try
        {
            return (request, [], await snapshots.ForAsync(RequestReader.Bundle(body), body.PublishedAsOf));
        }
        catch (FutureCutoffException e)
        {
            return (null, [new FieldError("publishedAsOf", e.Message)], null);
        }
        catch (UnknownBundleException)
        {
            return (null, [new FieldError("bundleId", "No bundle has this ID. Use a bundleId that a result returned.")], null);
        }
    }
}
