using System.Globalization;
using BreakingB.Catalog;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>Writes engine results in the shape the REST API and MCP share (RES-04, RES-06).</summary>
/// <param name="Trace">Whether to include the step-by-step math.</param>
/// <param name="Advice">What the caller can do about missing data; null when the catalog is not known.</param>
public sealed class ResultWriter(bool Trace, CatalogAdvice? Advice)
{
    public static string Money(decimal value) => value.ToString("0.00##########", CultureInfo.InvariantCulture);

    public static ReasonBody Reason(Reason reason) => new(reason.Code, reason.Text);

    public static string Kind(AmountKind kind) => kind switch
    {
        AmountKind.FeeSchedule => "feeSchedule",
        AmountKind.Allowed => "allowed",
        AmountKind.MedicarePayment => "medicarePayment",
        _ => "patientResponsibility",
    };

    public static DateRangeBody Range(DateRange range) => new(range.From, range.Until.AddDays(-1));

    public PriceResponse Write(PricingResult result, PriceRequestBody body)
    {
        var inputs = body.Lines.ToDictionary(l => l.Id);
        var requested = result.Requested!;
        return new PriceResponse
        {
            BundleId = result.Bundle?.ToString(CultureInfo.InvariantCulture),
            EngineVersion = result.EngineVersion,
            PublishedAsOf = result.Cutoff,
            Note = PricingResult.Note,
            Notes = [.. result.Notes.Select(Reason)],
            Lines = [.. requested.Lines.Select(l => Line(l, inputs[l.Line.Id]))],
            Totals = [.. requested.Totals.Select(Total)],
            Labels = [.. requested.Labels.Select(Reason)],
            Provisional = Encounter(result.Provisional, inputs),
            Supplied = Encounter(result.Supplied, inputs),
            RefusedRates = [.. result.RefusedRates.Select(r => new LineReason(r.Key, r.Value.Code, r.Value.Text))],
            Offer = result.Offer is { } offer ? new OfferBody(
                [.. offer.Sets.Select(s => new OfferedSetBody(s.Lines, s.Date, s.Split, Reason(s.Reason)))],
                [.. offer.Refused.Select(r => new LineReason(r.Key, r.Value.Code, r.Value.Text))]) : null,
            ExternalFindings = [],
        };
    }

    public LineBodyResult Line(LineResult line, LineBody input)
    {
        var (state, load) = Advice?.For(line) ?? (null, null);
        return new LineBodyResult
        {
            Id = line.Line.Id,
            Input = input,
            Unavailable = line.Unavailable is { } unavailable ? Reason(unavailable) : null,
            DateBasis = Basis(line.DateBasis, line.Line.DateOfService),
            Coverage = line.Coverage is { } coverage ? Coverage(coverage) : null,
            CodeSource = line.CodeSource is { } code ? Source(code) : null,
            AvailablePricingDates = [.. line.AvailableDates.Select(Range)],
            Attention = [.. line.Attention.Select(a => Attention(a, load))],
            Data = state,
            Estimates = [.. line.Estimates.Select(e => Estimate(e, load))],
        };
    }

    public const string NoCoverageIndicator = "No CMS coverage indicator is published for this code.";

    public static CoverageBody Coverage(CodeCoverage coverage) => coverage.Label is not { } label
        ? new(null, NoCoverageIndicator, null, false)
        : new(label, $"CMS coverage indicator: {label}. General CMS reference information, not a coverage decision for any patient.", coverage.Source is { } source ? Source(source) : null, coverage.NotCovered);

    public static DateBasisBody Basis(DateBasis basis, DateOnly dateOfService)
    {
        var reason = basis.Provisional
            ? new Reason(ReasonCodes.Provisional, ("reference", Day(basis.Day)), ("date", Day(dateOfService)))
            : new Reason(ReasonCodes.RequestedDate);
        return new DateBasisBody(basis.Provisional ? "referenceDate" : "requestedDate", basis.Day, reason.Code, reason.Text);
    }

    public static CheckBody Check(CheckResult check) => new(
        check.Rule,
        check.Status switch { CheckStatus.Checked => "checked", CheckStatus.PartiallyChecked => "partiallyChecked", _ => "skipped" },
        [.. check.Reasons.Select(Reason)],
        [.. check.Affects.Select(Kind)],
        [.. check.Findings.Select(f => new CheckFindingBody(f.Reason.Code, f.Reason.Text, f.Lines, f.Source is { } source ? Source(source) : null))]);

    public static StepBody Step(TraceStep step) => new()
    {
        Step = step.Number,
        Rule = step.Rule,
        Operation = step.Operation switch
        {
            Operation.Take => "take",
            Operation.Add => "add",
            Operation.Subtract => "subtract",
            Operation.Multiply => "multiply",
            Operation.Divide => "divide",
            Operation.GreaterOf => "greaterOf",
            _ => "lesserOf",
        },
        Formula = step.Formula,
        Substituted = step.Substituted,
        Inputs = [.. step.Inputs.Select(Value)],
        Facts = [.. step.Facts.Select(f => new FactBody(f.Name, f.Value, Source(f.Source)))],
        Result = Value(step.Result),
        RoundedToCents = step.RoundedToCents,
        RoundedToTenths = step.RoundedToTenths,
        RoundedToPlaces = step.RoundedToPlaces,
        Case = step.Case switch { DeductibleCase.Met => "met", DeductibleCase.NotMet => "notMet", _ => null },
    };

    public static SourceBody Source(ValueSource source) => source switch
    {
        RowSource row => new SourceBody
        {
            Kind = "file",
            SourceId = row.Row.File.Artifact,
            Dataset = row.Dataset,
            Release = row.ReleaseName,
            ReleaseId = row.Release,
            File = row.Row.File.Member,
            Row = row.Row.Number,
            Field = row.Field,
            Title = row.Title,
            Effective = row.Effective is { } effective ? Range(effective) : null,
            Method = row.Method,
        },
        EntrySource entry => new SourceBody { Kind = "input", Input = entry.Input },
        StepSource step => new SourceBody
        {
            Kind = "step",
            Step = step.Step,
            Line = step.Line,
            Estimate = step.Of is { } of ? new EstimateKeyBody(of.System, PayeeName(of.Payee), of.Setting, QpStatus(of.Qualifying)) : null,
        },
        PolicySource policy => new SourceBody
        {
            Kind = "policy",
            Name = policy.Parameter.Name,
            Title = policy.Parameter.Source.Title,
            Url = policy.Parameter.Source.Url,
            Retrieved = policy.Parameter.Source.Retrieved,
        },
        StatedByRule rule => new SourceBody { Kind = "rule", Name = rule.Rule },
        SuppliedSource => new SourceBody { Kind = "supplied", Input = "suppliedRate" },
        _ => throw new ArgumentException("Every source has a kind.", nameof(source)),
    };

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static ValueBody Value(TraceValue value) => new(
        value.Name,
        value.Format == ValueFormat.Dollars ? Money(value.Value) : value.Value.ToString("0.############", CultureInfo.InvariantCulture),
        value.Format switch { ValueFormat.Dollars => "dollars", ValueFormat.Percent => "percent", _ => "number" },
        Source(value.Source));

    private static AmountBody Amount(Amount amount) => new()
    {
        Status = amount.Status switch { AmountStatus.Available => "available", AmountStatus.Scenarios => "scenarios", _ => "unavailable" },
        Value = amount.Value is { } value ? Money(value) : null,
        Scenarios = amount.Status == AmountStatus.Scenarios ? [new("met", Money(amount.IfMet!.Value)), new("notMet", Money(amount.IfNotMet!.Value))] : null,
        Reason = amount.Reason is { } reason ? Reason(reason) : null,
        BeforeEdits = amount.BeforeEdits,
    };

    private static TotalBody Total(Total total) => new()
    {
        PaymentSystem = total.System,
        Setting = total.Setting,
        Payee = PayeeName(total.Payee),
        QpStatus = QpStatus(total.Qualifying),
        Amount = Kind(total.Kind),
        Value = Amount(total.Amount),
        LinesIncluded = total.Lines.Included,
        LinesTotal = total.Lines.Of,
        Excluded = [.. total.Lines.Excluded.Select(e => new LineReason(e.Line, e.Reason.Code, e.Reason.Text))],
        Subtotals = [.. total.Subtotals.Select(s => new SubtotalBody(
            Amount(s.Amount),
            s.DateBasis is { } basis ? basis.Provisional ? "referenceDate" : "requestedDate" : null,
            s.DateBasis?.Day,
            Geography(s.Geography),
            s.Lines.Included,
            [.. s.Labels.Select(Reason)]))],
        Labels = [.. total.Labels.Select(Reason)],
    };

    /// <summary>How the API names who is paid (PS-04).</summary>
    public static string? PayeeName(Payee? payee) => payee switch
    {
        Payee.Clinician => Clinician,
        Payee.Facility => "facility",
        Payee.Supplier => "supplier",
        _ => null,
    };

    /// <summary>What <see cref="PayeeName"/> calls the clinician.</summary>
    public const string Clinician = "clinician";

    /// <summary>How the API names a qualifying APM participant status (ADJ-10).</summary>
    public static string? QpStatus(bool? qualifying) => qualifying switch
    {
        true => "qp",
        false => "notQp",
        null => null,
    };

    private static string Geography(Geography geography) => geography switch
    {
        Engine.Geography.Local => "local",
        Engine.Geography.National => "national",
        _ => "uniform",
    };

    private static NextStepBody Step(NextStep step) => step.Action switch
    {
        NextAction.EnterInput => new NextStepBody { Action = "enterInput", Fills = [], Parameter = step.Input },
        NextAction.OtherDate => new NextStepBody { Action = "otherDate", Fills = ["rate"], Parameter = "dateOfService" },
        NextAction.ReferenceDate => new NextStepBody { Action = "referenceDate", Fills = ["rate"], Parameter = "referenceDates", Value = Day(step.Date!.Value) },
        _ => new NextStepBody { Action = "suppliedRate", Fills = ["rate"], Parameter = "suppliedRate", Value = step.System },
    };

    // Loading official data comes first: it is confirmed data (RES-04).
    private static AttentionBody Attention(AttentionItem item, NextStepBody? load) => new(
        item.Reason.Code,
        item.Reason.Text,
        [.. item.Affects.Select(Kind)],
        [.. load is not null && item.Reason.Code == ReasonCodes.NoDataForDate ? [load] : Array.Empty<NextStepBody>(), .. item.NextSteps.Select(Step)])
    {
        Checks = item.Checks,
    };

    private EncounterBody? Encounter(Encounter? encounter, Dictionary<string, LineBody> inputs) => encounter is null ? null : new EncounterBody(
        [.. encounter.Lines.Select(l => Line(l, inputs[l.Line.Id]))],
        [.. encounter.Totals.Select(Total)],
        [.. encounter.Labels.Select(Reason)]);

    private EstimateBody Estimate(LineEstimate estimate, NextStepBody? load) => new()
    {
        PaymentSystem = estimate.System,
        Setting = estimate.Setting,
        Payee = PayeeName(estimate.Payee),
        QpStatus = QpStatus(estimate.Qualifying),
        Amounts = estimate.Amounts.OrderBy(a => a.Key).ToDictionary(a => Kind(a.Key), a => Amount(a.Value)),
        Facts = new FactsBody
        {
            DateOfService = estimate.Facts.DateOfService,
            DateBasis = Basis(estimate.Facts.DateBasis, estimate.Facts.DateOfService),
            GeographicBasis = Geography(estimate.Facts.Geography),
            Defaults = [.. estimate.Facts.Labels.Select(Reason)],
            ChargeReview = Review(estimate.Facts.ChargeReview),
            RateSource = estimate.Facts.RateSource is { } rate ? RateSource(rate) : null,
        },
        Attention = [.. estimate.Attention.Select(a => Attention(a, load))],
        References = [.. estimate.References.Select(r => new ReferenceBody(
            Reason(r.Label), r.Status, r.Amount is { } amount ? Money(amount) : null, r.Calculated, r.Source is { } source ? Source(source) : null))],
        Bonuses = [.. estimate.Bonuses.Select(b => new BonusBody(b.Rule, Reason(b.Label), Amount(b.Amount)))],
        Trace = Trace ? [.. estimate.Trace.Select(Step)] : null,
        Checks = [.. estimate.Checks.Select(Check)],
        IfAnswered = [.. estimate.Answers.Select(a => new AnsweredShareBody
        {
            Setting = a.Setting,
            QpStatus = QpStatus(a.Qualifying),
            MedicarePayment = Amount(a.MedicarePayment),
            Sequestration = Amount(a.Sequestration),
            PatientResponsibility = Amount(a.PatientResponsibility),
        })],
    };

    /// <summary>Where the rate comes from, for the REST API and the MCP tools alike (EXP-09).</summary>
    public static RateSourceBody RateSource(RateSource rate) => new(
        rate.Origin switch { RateOrigin.CmsDataset => "cmsDataset", RateOrigin.ContractorDataset => "contractorDataset", RateOrigin.User => "user", _ => "web_lookup" },
        rate.Dataset,
        rate.Release,
        rate.Verified)
    {
        Title = rate.Title,
        Effective = rate.Effective is { } effective ? Range(effective) : null,
    };

    /// <summary>How the charge compares, as the API, MCP and bulk jobs show it (CHG-01, ADJ-02).</summary>
    public static ChargeReviewBody Review(ChargeReview review) => new()
    {
        Status = review.Status switch
        {
            ChargeStatus.BelowFeeSchedule => "chargeBelowFeeSchedule",
            ChargeStatus.EqualToFeeSchedule => "chargeEqualsFeeSchedule",
            ChargeStatus.AboveFeeSchedule => "chargeAboveFeeSchedule",
            ChargeStatus.AboveLimitingCharge => "chargeAboveLimitingCharge",
            _ => "notCompared",
        },
        Reason = Reason(review.Reason),
        Charge = review.Charge is { } charge ? Money(charge) : null,
        FeeSchedule = review.FeeSchedule is { } fee ? Money(fee) : null,
        Allowed = review.Allowed is { } allowed ? Money(allowed) : null,
        Difference = review.Difference is { } difference ? Money(difference) : null,
        LimitingCharge = review.LimitingCharge is { } limiting ? Money(limiting) : null,
    };
}
