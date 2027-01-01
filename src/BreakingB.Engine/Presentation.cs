using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>Turns an evaluation into a result.</summary>
internal sealed class Presentation(Snapshot data, ReferenceDates dates, ReferenceOffer? offer)
{
    // The labels that belong with what could change an amount (RES-06).
    private static readonly FrozenSet<string> ForAttention =
        new[]
        {
            ReasonCodes.AddOnPrimaryDenied, ReasonCodes.DenialExpected, ReasonCodes.ModifierDenied, ReasonCodes.MueDayDenied, ReasonCodes.MueDayDeniedWithClaims, ReasonCodes.MueDaysDenied, ReasonCodes.MueLineDenied, ReasonCodes.NotCoveredIndicator, ReasonCodes.Provisional, ReasonCodes.PtpDenied,
            ReasonCodes.PtpDeniedSameModifier, ReasonCodes.PtpDeniedWithoutModifier,
            ReasonCodes.ReferenceYear, ReasonCodes.SuppliedRate, ReasonCodes.UnverifiedOnDate, ReasonCodes.VisitComplexityAddOnNotPaid, ReasonCodes.ZipStateDiffers,
        }.ToFrozenSet();

    private readonly Dictionary<string, IReadOnlyList<DateRange>> _available = [];

    public Encounter Show(Evaluation evaluation)
    {
        var lines = evaluation.Lines.Select(Show).ToList();
        var estimates = lines.SelectMany(l => l.Estimates).ToList();
        var edits = estimates.SelectMany(e => e.Amounts.Values).SelectMany(a => a.BeforeEdits).Distinct().Order(StringComparer.Ordinal).ToList();
        // The Medicare and patient split of the whole estimate, and of each total, leaves out every line left out of a
        // year's deductible balance, in any year, named once (ENG-09, ADJ-07).
        var leftOut = evaluation.Lines.Where(l => l.LeftOut).Select(l => l.Request.Id).ToList();
        var pricedOnly = leftOut.Count > 0 && evaluation.Lines.Any(l => !l.LeftOut)
            ? new Reason(ReasonCodes.PricedLinesOnly, ("lines", Reason.Lines(leftOut)))
            : null;
        return new Encounter(
            lines,
            Totals.Of(lines, pricedOnly),
            [
                .. pricedOnly is null ? Array.Empty<Reason>() : [pricedOnly],
                .. estimates.SelectMany(e => e.Facts.Labels).Where(l => l.Code is ReasonCodes.Provisional).Distinct(),
                .. edits.Count > 0 ? [BeforeEdits(edits)] : Array.Empty<Reason>(),
            ]);
    }

    private static Reason BeforeEdits(IEnumerable<string> edits) => new(ReasonCodes.BeforeEdits, ("edits", string.Join(", ", edits)));

    private LineResult Show(EvaluatedLine line)
    {
        var codes = data.Codes.On(line.Basis.Day);
        var code = codes?.Data.Codes.GetValueOrDefault(line.Request.Code);
        var attention = new Attention();
        if (line.Gap is not null)
        {
            attention.Add(line.Gap, Enum.GetValues<AmountKind>());
        }

        return new LineResult
        {
            Line = line.Request,
            Unavailable = line.Gap,
            Estimates = [.. line.Drafts.Select(d => Show(line, d, code))],
            CodeSource = code?.Row is { } row ? data.Codes.Source(codes!, row, "code", line.Basis.Day) : null,
            Coverage = CodeCoverage.Of(data, line.Request.Code, line.Basis.Day),
            DateBasis = line.Basis,
            Attention = Finish(attention, line, line.Drafts is [var only] ? only.System.Id : null),
            AvailableDates = line.HasBase ? [] : Available(line.Request),
        };
    }

    private LineEstimate Show(EvaluatedLine line, Draft draft, CodeEntry? code)
    {
        var amounts = new Dictionary<AmountKind, Amount>
        {
            [AmountKind.FeeSchedule] = draft.Fee is { } fee ? Amount.Of(fee.Value) : Amount.None((draft.FeeGap ?? draft.PaysNothing)!),
            [AmountKind.Allowed] = draft.Running is { } allowed ? Amount.Of(allowed.Value) : Amount.None((draft.PaysNothing ?? draft.AllowedGap ?? draft.FeeGap)!),
            [AmountKind.MedicarePayment] = draft.Medicare!,
            [AmountKind.PatientResponsibility] = draft.Patient!,
        };
        if (draft.BeforeEdits.Count > 0)
        {
            foreach (var (kind, amount) in amounts.Where(a => a.Key != AmountKind.FeeSchedule && a.Value.Status != AmountStatus.Unavailable).ToList())
            {
                amounts[kind] = amount with { BeforeEdits = draft.BeforeEdits };
            }
        }

        var labels = Labels(line, draft, code);
        var review = Review(draft);
        CheckResult[] checks = [Validity(line), .. draft.Checks];
        return new LineEstimate
        {
            System = draft.System.Id,
            Setting = draft.Setting,
            Payee = draft.System.PayeeOf(draft.Line),
            Qualifying = draft.Qualifying,
            Amounts = amounts,
            Facts = new EstimateFacts
            {
                DateOfService = line.Request.DateOfService,
                DateBasis = line.Basis,
                Geography = draft.Geography,
                Labels = labels,
                ChargeReview = review,
                RateSource = draft.Fee is null ? null : draft.RateSource,
            },
            Attention = Finish(Collect(draft, amounts, labels, checks), line, draft.System.Id),
            References = draft.References,
            Bonuses = Bonuses(draft),
            Trace = draft.Trace.Steps,
            Checks = checks,
            Answers = draft.Answers,
        };
    }

    // A bonus whose share is known has an amount when Medicare's payment has one.
    private static List<BonusAmount> Bonuses(Draft draft) =>
    [
        .. draft.System.Bonuses(draft).Select(b => draft.BonusAmounts.GetValueOrDefault(b.Rule)
            ?? new BonusAmount(b.Rule, b.Label, Amount.None(b.Share is null ? b.Label : draft.Medicare?.Reason ?? b.Label))),
    ];

    private static CheckResult Validity(EvaluatedLine line) => line.Basis.Provisional
        ? new CheckResult(CommonRules.Validity, CheckStatus.PartiallyChecked, [new Reason(ReasonCodes.NearestPriorRelease)], [])
        : new CheckResult(CommonRules.Validity, CheckStatus.Checked, [], []);

    private static IReadOnlyList<Reason> Labels(EvaluatedLine line, Draft draft, CodeEntry? code)
    {
        var labels = new List<Reason>();
        if (line.Basis.Provisional)
        {
            labels.Add(new Reason(ReasonCodes.Provisional, ("reference", Reason.Day(line.Basis.Day)), ("date", Reason.Day(line.Request.DateOfService))));
        }

        if (line.Unverified)
        {
            labels.Add(new Reason(ReasonCodes.UnverifiedOnDate));
        }

        if (code?.Coverage is { } coverage && CodeCoverage.NotCoveredLabels.Contains(coverage))
        {
            labels.Add(new Reason(ReasonCodes.NotCoveredIndicator, ("indicator", coverage)));
        }

        if (draft.Geography == Geography.National)
        {
            labels.Add(new Reason(ReasonCodes.NationalAmount, ("field", "zip")));
        }

        if (line.Request.Units is null && draft.System.UsesUnits(draft.Line) && !draft.System.Inputs(draft.Line).Any(i => i is { Input: "units", Required: true }))
        {
            labels.Add(new Reason(ReasonCodes.DefaultUnits, ("field", "units")));
        }

        if (draft.Fee is not null && line.Request.Charge is null && IsCapped(draft))
        {
            labels.Add(new Reason(ReasonCodes.DefaultCharge, ("field", "charge")));
        }

        // An entered participation replaces the assumption only where the payment system reads it; elsewhere the line
        // is still priced as assigned (ENG-07).
        if (draft.Running is not null && !draft.System.AssignmentRequired(draft.Line) && (line.Request.Participation is null || !draft.System.Inputs(draft.Line).Any(i => i.Input == "participation")))
        {
            labels.Add(new Reason(ReasonCodes.DefaultAssignment));
        }

        return [.. labels, .. draft.Labels];
    }

    private static bool IsCapped(Draft draft) => draft.System.Adjustments.OfType<ChargeCap>().Any();

    private static ChargeReview Review(Draft draft)
    {
        var charge = draft.Line.Line.Charge;
        var why = charge is null ? new Reason(ReasonCodes.NoCharge, ("field", "charge"))
            : draft.PaysNothing is { } nothing ? nothing
            : draft.Denied is { } denied ? denied
            : charge == 0 ? new Reason(ReasonCodes.ChargeZero, ("field", "charge"))
            : draft.Fee is null ? draft.FeeGap?.Code is ReasonCodes.ContractorPriced or ReasonCodes.IndividualConsideration or ReasonCodes.LevelOneRowsFiltered ? draft.FeeGap : new Reason(ReasonCodes.AmountUnavailable)
            : draft.BeforeEdits.Count > 0 ? BeforeEdits(draft.BeforeEdits)
            : draft.Unsettled is { } unsettled ? unsettled
            : IsCapped(draft) && draft.BeforeCap is null ? new Reason(ReasonCodes.AmountUnavailable)
            : null;
        if (why is not null)
        {
            return new ChargeReview(ChargeStatus.NotCompared, why, charge, draft.Fee?.Value, draft.Running?.Value);
        }

        // The fee schedule amount before the cap, after any reduction CMS applies to the amount itself.
        var fee = draft.BeforeCap ?? draft.Fee!.Value;
        var difference = charge!.Value - fee;
        if (draft.LimitingCharge is { } limiting && charge > limiting)
        {
            return new ChargeReview(
                ChargeStatus.AboveLimitingCharge, new Reason(ReasonCodes.ChargeAboveLimiting, ("amount", limiting.ToString("$0.00", System.Globalization.CultureInfo.InvariantCulture))), charge, fee, draft.Running?.Value, difference, limiting);
        }

        var (status, code) = difference switch
        {
            > 0 => (ChargeStatus.AboveFeeSchedule, ReasonCodes.ChargeAbove),
            < 0 => (ChargeStatus.BelowFeeSchedule, IsCapped(draft) ? ReasonCodes.ChargeBelow : ReasonCodes.ChargeBelowUncapped),
            _ => (ChargeStatus.EqualToFeeSchedule, ReasonCodes.ChargeEqual),
        };
        return new ChargeReview(status, new Reason(code), charge, fee, draft.Running?.Value, difference, draft.LimitingCharge);
    }

    private static Attention Collect(Draft draft, Dictionary<AmountKind, Amount> amounts, IReadOnlyList<Reason> labels, IReadOnlyList<CheckResult> checks)
    {
        var attention = new Attention();
        foreach (var (kind, amount) in amounts.Where(a => a.Value.Reason is not null))
        {
            attention.Add(amount.Reason!, kind);
        }

        if (draft.BeforeEdits.Count > 0)
        {
            attention.Add(BeforeEdits(draft.BeforeEdits), [.. amounts.Where(a => a.Value.BeforeEdits.Count > 0).Select(a => a.Key)]);
        }

        // An edit that the item above names already needs no second one.
        var named = CodingEdits.Names.Where(n => draft.BeforeEdits.Contains(n.Value)).Select(n => n.Key).ToHashSet();
        foreach (var check in checks.Where(c => c.Status != CheckStatus.Checked && c.Affects.Count > 0 && !named.Contains(c.Rule)))
        {
            foreach (var reason in check.Reasons)
            {
                attention.Add(reason, [.. check.Affects]);
                attention.From(reason, check.Rule);
            }
        }

        // Medicare pays an add-on code only beside its primary code, which another claim may have, and some supplies only for the
        // days the claim gives. The amount stays and the biller is told (ENG-10).
        foreach (var finding in checks.SelectMany(c => c.Findings).Where(f => f.Reason.Code is ReasonCodes.AddOnWithoutPrimary or ReasonCodes.MueDaysNeeded))
        {
            attention.Add(finding.Reason, Enum.GetValues<AmountKind>());
        }

        foreach (var label in labels.Where(l => ForAttention.Contains(l.Code)))
        {
            attention.Add(label, Enum.GetValues<AmountKind>());
        }

        return attention;
    }

    private IReadOnlyList<DateRange> Available(LineRequest line) =>
        _available.TryGetValue(line.Id, out var found) ? found : _available[line.Id] = dates.Available(line);

    private IReadOnlyList<AttentionItem> Finish(Attention attention, EvaluatedLine line, string? system = null) =>
        [.. attention.Items.Select(i => new AttentionItem(i.Key, [.. i.Value], [.. Steps(i.Key, i.Value, line, system)]) { Checks = attention.Checks.GetValueOrDefault(i.Key) ?? [] })];

    // Only the steps that are available. The layers above add those they know of: loading data and looking things up.
    private IEnumerable<NextStep> Steps(Reason reason, IReadOnlyCollection<AmountKind> affects, EvaluatedLine line, string? system)
    {
        foreach (var step in reason.Definition.NextSteps)
        {
            switch (step)
            {
                case "enterInput" when reason.Details.TryGetValue("field", out var field):
                    yield return new NextStep(NextAction.EnterInput, field);
                    break;
                case "otherDate" when Available(line.Request).Count > 0:
                    yield return new NextStep(NextAction.OtherDate);
                    break;
                case "referenceDate" when offer?.Sets.FirstOrDefault(s => s.Lines.Contains(line.Request.Id)) is { } set:
                    yield return new NextStep(NextAction.ReferenceDate, Date: set.Date);
                    break;
                case "suppliedRate" when affects.Contains(AmountKind.FeeSchedule)
                    && data.Codes.On(line.Request.DateOfService) is { } codes && Evaluation.Invalid(line.Request, codes.Data, line.Request.DateOfService, data.DentalContent) is null:
                    yield return new NextStep(NextAction.SuppliedRate, System: system);
                    break;
                default:
                    break;
            }
        }
    }

    private sealed class Attention
    {
        public OrderedDictionary<Reason, SortedSet<AmountKind>> Items { get; } = [];

        public void Add(Reason reason, params AmountKind[] affects)
        {
            if (!Items.TryGetValue(reason, out var kinds))
            {
                Items.Add(reason, kinds = []);
            }

            kinds.UnionWith(affects);
        }

        /// <summary>The checks each reason came from, in the order they ran.</summary>
        public Dictionary<Reason, List<string>> Checks { get; } = [];

        public void From(Reason reason, string rule)
        {
            if (!Checks.TryGetValue(reason, out var rules))
            {
                Checks.Add(reason, rules = []);
            }

            if (!rules.Contains(rule))
            {
                rules.Add(rule);
            }
        }
    }
}
