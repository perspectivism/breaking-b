using BreakingB.Catalog;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;

namespace BreakingB.Ai;

/// <summary>
/// The answer to the suggested question <b>What changed since last year?</b> (AI-01, RES-03): the claim priced with every
/// date a year earlier, the difference in the claim and in each line, and which of Medicare's values moved it. All of it is
/// the engine's, so no model writes it and nothing is sent.
/// </summary>
internal static class YearlyChange
{
    /// <summary>The most lines and changed values said; the comparison of two dates has them all (EXP-07).</summary>
    public const int MostLines = 8;
    public const int MostValues = 5;

    public static async Task<AnswerResponse> AnswerAsync(PricingService pricing, PriceRequestBody request, PriceResponse now, LoadRights rights, DateOnly today)
    {
        var asked = request with { Include = [], CompareDates = [], DateRange = null, ReferenceDates = [] };
        var earlier = asked with { Lines = [.. asked.Lines.Select(l => l with { DateOfService = (l.DateOfService ?? today).AddYears(-1) })] };
        var before = await pricing.PriceAsync(earlier, rights, today, Channels.Ai);
        var says = new List<string>();
        if (before.Result is { } then)
        {
            says.AddRange(Amounts(now, then));
            says.AddRange(await ValuesAsync());
        }

        if (says.Count == 0)
        {
            says.Add($"There is no price a year earlier to compare with. {before.Unpriced?.Detail ?? string.Join(" ", before.Errors.Select(e => e.Message))}".Trim());
        }

        return new AnswerResponse
        {
            Label = GeneralAnswers.Label,
            Answer = [.. says.Select(s => new AnswerSentence(s, "notice", []))],
            Citations = [],
            NoSource = false,
            PromptVersion = GeneralAnswers.Version,
        };

        // What Medicare's files changed: the comparison moves every line to one date, so the lines need to share theirs.
        async Task<IReadOnlyList<string>> ValuesAsync()
        {
            if (asked.Lines.Select(l => l.DateOfService ?? today).Distinct().ToList() is not [var date])
            {
                return [];
            }

            var compared = await pricing.PriceAsync(asked with { CompareDates = [date.AddYears(-1), date] }, rights, today, Channels.Ai);
            var moved = (compared.Result?.Comparison?.Changes ?? []).Where(c => c.Value is { } v && v.From != v.To)
                .GroupBy(c => c.Value!).Select(g => (Value: g.Key, Lines: g.Select(c => c.Line).Distinct().ToList())).ToList();
            if (moved.Count == 0)
            {
                return [];
            }

            var each = moved.Take(MostValues).Select(m => $"{m.Value.Name} from {m.Value.From} to {m.Value.To}{(asked.Lines.Count > 1 ? $" ({ClaimAmounts.Lines(m.Lines)})" : "")}");
            return [$"What changed in Medicare's rates: {string.Join("; ", each)}.{(moved.Count > MostValues ? " Compare dates, under the estimate, lists the rest." : "")}"];
        }
    }

    private static IEnumerable<string> Amounts(PriceResponse now, PriceResponse then)
    {
        if (now.Lines.Count > 1 && ClaimAmounts.Total(now.Lines) is { } total && ClaimAmounts.Total(then.Lines) is { } old)
        {
            yield return total.Least == total.Most && old.Least == old.Most
                ? $"For the whole claim, Medicare allows {ClaimAmounts.Dollars(total.Least)}, {Than(old.Least, total.Least)}."
                : $"For the whole claim, Medicare allows {Between(total)}; a year earlier it was {Between(old)}.";
        }

        var none = new List<(string Line, string Why)>();
        var said = 0;
        var differences = ClaimAmounts.Differences(then.Lines, now.Lines).ToLookup(d => d.Line.Id, StringComparer.Ordinal);
        foreach (var line in now.Lines.Take(MostLines))
        {
            said++;
            var name = $"{(now.Lines.Count > 1 ? $"line {line.Id}, " : "")}{string.Join(' ', line.Input.Modifiers.Prepend(line.Input.Code))}";
            if (differences[line.Id].ToList() is { Count: > 0 } own)
            {
                var each = own.Select(d => (d.Answer, Text: $"Medicare allows {(d.Payee is null ? "" : $"the {d.Payee} ")}{ClaimAmounts.Dollars(d.After)}, {Than(d.Before, d.After)}")).ToList();
                foreach (var (answer, text) in each.Select(e => e.Text).Distinct().Count() == 1 ? [each[0] with { Answer = null }] : each)
                {
                    yield return $"For {name}{(answer is null ? "" : $", if {answer}")}, {text}.";
                }
            }
            else
            {
                var (here, there) = (Lacks(line), then.Lines.FirstOrDefault(l => l.Id == line.Id) is { } same ? Lacks(same) : null);
                none.Add((line.Id, here ?? (there is not null ? $"A year earlier: {there}" : "It is priced in another way than a year earlier.")));
            }
        }

        foreach (var same in none.GroupBy(n => n.Why, n => n.Line))
        {
            yield return $"There is nothing to compare{(now.Lines.Count > 1 ? $" for {ClaimAmounts.Lines([.. same])}" : "")}. {same.Key}";
        }

        if (said < now.Lines.Count)
        {
            yield return "Compare dates, under the estimate, lists the other lines.";
        }

        static string Between((decimal Least, decimal Most) t) =>
            t.Least == t.Most ? ClaimAmounts.Dollars(t.Least) : $"between {ClaimAmounts.Dollars(t.Least)} and {ClaimAmounts.Dollars(t.Most)}";
    }

    private static string Than(decimal before, decimal after) =>
        before == after ? "the same as a year earlier" : $"{ClaimAmounts.Change(before, after)} than the {ClaimAmounts.Dollars(before)} of a year earlier";

    // Why a line has no allowed amount.
    private static string? Lacks(LineBodyResult line) =>
        line.Unavailable?.Text ?? line.Estimates.Select(e => e.Amounts.GetValueOrDefault("allowed")).FirstOrDefault(a => a is { Value: null })?.Reason?.Text;
}
