using Xunit;

namespace BreakingB.Engine.Tests;

/// <summary>What holds for every result, however it came about.</summary>
internal static class Invariants
{
    public static void Hold(PricingResult result)
    {
        All(result.Problems, "request");
        Assert.Equal(result.Problems.Count > 0, result.Requested is null);
        foreach (var encounter in new[] { result.Requested, result.Provisional, result.Supplied }.OfType<Encounter>())
        {
            Hold(encounter);
        }

        All(result.RefusedRates.Values, "rate");

        // A line gets no earlier rates for what the nearest data says of its amount, or for want of a date.
        All(result.Offer?.Refused.Values ?? [], "amount", "offer", "result");
    }

    private static void Hold(Encounter encounter)
    {
        foreach (var line in encounter.Lines)
        {
            Assert.Equal(line.Unavailable is not null, line.Estimates.Count == 0);
            All(line.Unavailable is null ? [] : [line.Unavailable], "result", "amount");
            foreach (var estimate in line.Estimates)
            {
                Hold(estimate);
            }
        }

        foreach (var total in encounter.Totals)
        {
            Hold(total.Amount, "total");
            Assert.Equal(total.Lines.Of, total.Lines.Included.Count + total.Lines.Excluded.Count);
            All(total.Labels, "label");
            foreach (var part in total.Subtotals)
            {
                Hold(part.Amount, "total");
                Assert.Equal(total.Lines.Of, part.Lines.Included.Count + part.Lines.Excluded.Count);
            }
        }
    }

    private static void Hold(LineEstimate estimate)
    {
        Assert.All(estimate.Amounts.Values.SelectMany(a => new[] { a.Value, a.IfMet, a.IfNotMet }).OfType<decimal>(), a => Assert.Equal(decimal.Round(a, 2), a));
        Assert.Equal(Enum.GetValues<AmountKind>(), estimate.Amounts.Keys.Order());
        foreach (var amount in estimate.Amounts.Values)
        {
            Hold(amount, "amount");
        }

        All(estimate.Facts.Labels, "label");
        All([estimate.Facts.ChargeReview.Reason], "charge");
        All(estimate.Checks.SelectMany(c => c.Reasons), "check");
        All(estimate.Checks.SelectMany(c => c.Findings).Select(f => f.Reason), "finding");
        All(estimate.References.Select(r => r.Label), "reference");
        All(estimate.Bonuses.Select(b => b.Label), "bonus");
        foreach (var bonus in estimate.Bonuses)
        {
            Hold(bonus.Amount, "bonus", "amount");
        }

        Assert.All(estimate.Checks, c => Assert.Equal(c.Status == CheckStatus.Checked, c.Reasons.Count == 0));

        // Every step can be worked out again from what it shows.
        foreach (var step in estimate.Trace)
        {
            var value = Trace.Calculate(step.Operation, step.Inputs.Select(i => i.Value), step.RoundedToCents);
            Assert.Equal(step.Result.Value, step.RoundedToPlaces is { } places ? Math.Round(value, places, MidpointRounding.AwayFromZero) : value);
            Assert.Equal(new StepSource(step.Number), step.Result.Source);
            foreach (var input in step.Inputs.Where(i => i.Source is StepSource { Line: null }))
            {
                var source = Assert.Single(estimate.Trace, s => s.Number == ((StepSource)input.Source).Step);
                Assert.Equal(source.Result, input);
                Assert.True(source.Number < step.Number);
                Assert.True(source.Case is null || source.Case == step.Case);
            }
        }
    }

    private static void Hold(Amount amount, params string[] kinds)
    {
        Assert.Equal(amount.Status == AmountStatus.Available, amount.Value is not null);
        Assert.Equal(amount.Status == AmountStatus.Scenarios, amount is { IfMet: not null, IfNotMet: not null });
        Assert.Equal(amount.Status == AmountStatus.Unavailable, amount.Reason is not null);
        All(amount.Reason is null ? [] : [amount.Reason], kinds);
    }

    private static void All(IEnumerable<Reason> reasons, params string[] kinds) => Assert.All(reasons, r =>
    {
        Assert.Contains(r.Definition.AppliesTo, kinds.Contains);
        Assert.DoesNotContain("{", r.Text, StringComparison.Ordinal);
    });
}
