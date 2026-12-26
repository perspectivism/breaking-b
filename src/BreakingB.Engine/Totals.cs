namespace BreakingB.Engine;

/// <summary>Adds up lines (ENG-09).</summary>
internal static class Totals
{
    private sealed record Item(string Line, LineEstimate Estimate, Amount Amount)
    {
        public DateOnly? ReferenceDate => Estimate.Facts.DateBasis.ReferenceDate;

        public Geography Geography => Estimate.Facts.Geography;
    }

    /// <param name="lines">The lines.</param>
    /// <param name="pricedOnly">The label naming every line left out of the Medicare and patient split, if any.</param>
    public static IReadOnlyList<Total> Of(IReadOnlyList<LineResult> lines, Reason? pricedOnly)
    {
        var estimates = lines.SelectMany(l => l.Estimates.Select(e => (l.Line.Id, Estimate: e))).ToList();

        // What the physician fee schedule pays a hospital, such as for therapy, is no part of what it pays the clinician
        // (PS-04). Each alternative of a payment system (each setting with each status, ADJ-10, PS-04) has its own totals. An
        // estimate counts in each alternative its line has no estimate for, as cost sharing draws it: one for which the
        // setting or status does not matter, or a line whose setting or status was entered.
        var alternatives = estimates.GroupBy(e => (e.Estimate.System, e.Estimate.Payee)).ToDictionary(
            g => g.Key,
            g =>
            {
                var lines = g.GroupBy(e => e.Id).ToList();
                return (Settings: Alternatives.Settings(lines, e => e.Estimate.Setting), Statuses: Alternatives.Statuses(lines, e => e.Estimate.Qualifying));
            });
        var groups =
            from e in estimates
            let own = estimates.Where(o => o.Id == e.Id && o.Estimate.System == e.Estimate.System && o.Estimate.Payee == e.Estimate.Payee).ToList()
            let alternative = alternatives[(e.Estimate.System, e.Estimate.Payee)]
            from setting in alternative.Settings
            where Alternatives.Fits(e, own, o => o.Estimate.Setting, setting)
            from status in alternative.Statuses
            where Alternatives.Fits(e, own, o => o.Estimate.Qualifying, status)
            group (e.Id, e.Estimate) by (e.Estimate.System, e.Estimate.Payee, Setting: setting, Status: status);
        var unavailable = lines.Where(l => l.Unavailable is not null).ToList();
        return
        [
            .. from g in groups
               from kind in Enum.GetValues<AmountKind>()
               select Add(g.Key.System, g.Key.Setting, kind, [.. g.Select(e => new Item(e.Id, e.Estimate, e.Estimate.Amounts[kind]))], unavailable, pricedOnly) with { Payee = g.Key.Payee, Qualifying = g.Key.Status },
        ];
    }

    private static Total Add(string system, string? setting, AmountKind kind, List<Item> all, List<LineResult> unavailable, Reason? pricedOnly)
    {
        var items = all.Where(i => i.Amount.Status != AmountStatus.Unavailable).ToList();
        List<ExcludedLine> excluded =
        [
            .. all.Except(items).Select(i => new ExcludedLine(i.Line, i.Amount.Reason!)),
            .. unavailable.Select(l => new ExcludedLine(l.Line.Id, l.Unavailable!)),
        ];
        var mixed = items.Any(i => i.Geography == Geography.National) && items.Any(i => i.Geography == Geography.Local);
        var subtotals = items.GroupBy(i => (i.ReferenceDate, Geography: mixed ? i.Geography : default)).Select(g => Part([.. g])).ToList();
        var problem = subtotals.Select(s => s.DateBasis).Distinct().Count() > 1 ? new Reason(ReasonCodes.MixedDates)
            : mixed ? new Reason(ReasonCodes.MixedLocations, ("field", "zip"))
            : excluded.Count > 0 ? new Reason(ReasonCodes.LineUnavailable, ("lines", Reason.Lines(excluded.Select(e => e.Line), capital: true)))
            : null;
        var included = Included(items, excluded, all.Count + unavailable.Count);
        return problem is null
            ? new Total(system, setting, kind, subtotals[0].Amount, included, [], subtotals[0].Labels)
            : new Total(system, setting, kind, Amount.None(problem), included, subtotals, []);

        Subtotal Part(List<Item> part) => new(
            Sum(part),
            part[0].ReferenceDate is { } day ? new DateBasis(day, true) : null,
            part.Any(i => i.Geography == Geography.National) ? Geography.National : part.Any(i => i.Geography == Geography.Local) ? Geography.Local : Geography.Uniform,
            Included(
                part,
                [.. excluded, .. items.Except(part).Select(i => new ExcludedLine(i.Line, new Reason(i.ReferenceDate != part[0].ReferenceDate ? ReasonCodes.MixedDates : ReasonCodes.MixedLocations)))],
                all.Count + unavailable.Count),
            Labels(part, kind, pricedOnly));
    }

    private static LinesIncluded Included(List<Item> items, List<ExcludedLine> excluded, int of) => new([.. items.Select(i => i.Line)], of, excluded);

    private static Amount Sum(List<Item> items)
    {
        decimal Add(DeductibleCase when) => items.Sum(i => i.Amount.In(when)!.Value);
        var sum = items.Any(i => i.Amount.Status == AmountStatus.Scenarios) ? Amount.Either(Add(DeductibleCase.Met), Add(DeductibleCase.NotMet)) : Amount.Of(Add(DeductibleCase.Met));
        return sum with { BeforeEdits = [.. items.SelectMany(i => i.Amount.BeforeEdits).Distinct().Order(StringComparer.Ordinal)] };
    }

    private static List<Reason> Labels(List<Item> items, AmountKind kind, Reason? pricedOnly)
    {
        var labels = new List<Reason>();
        if (items.Any(i => i.Estimate.Facts.RateSource is { Origin: RateOrigin.User or RateOrigin.WebLookup }))
        {
            labels.Add(new Reason(ReasonCodes.SuppliedRateTotal));
        }

        if (pricedOnly is not null && kind is AmountKind.MedicarePayment or AmountKind.PatientResponsibility)
        {
            labels.Add(pricedOnly);
        }

        return labels;
    }
}
