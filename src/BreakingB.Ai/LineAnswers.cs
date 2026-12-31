using System.Globalization;
using System.Text.RegularExpressions;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Ai;

/// <summary>
/// The answers to <b>What does the patient owe for each line?</b> and <b>Which modifiers does each line need?</b> (AI-01).
/// Both come line by line from the engine's own amounts, checks and inputs, so no model writes them and nothing is sent: a
/// model asked the same gave one line's modifier to another, stopped at the fourth line of twelve, and said that Medicare
/// pays all the patient does not.
/// </summary>
internal static partial class LineAnswers
{
    private static readonly HashSet<string> Free = new(StringComparer.Ordinal) { ReasonCodes.NoCostSharing, ReasonCodes.NoCostSharingUnassigned };

    // What the checks say of a modifier that is on the claim, or of one that would change what they found.
    private static readonly HashSet<string> OfPairs = new(StringComparer.Ordinal) { ReasonCodes.PtpBypassed, ReasonCodes.PtpUndetermined };

    // An unpriced line's reasons that are about its modifiers without the word.
    private static readonly HashSet<string> OfPrices = new(StringComparer.Ordinal) { ReasonCodes.ModifiersNotPublished, ReasonCodes.OtherModifiersPublished };

    /// <summary>Whether the question asks what the patient owes for every line, and nothing else.</summary>
    public static bool AsksPatient(string question) => Patient().IsMatch(question) && !Changed().IsMatch(question);

    /// <summary>Whether the question asks which modifiers the claim's lines need, and nothing else.</summary>
    public static bool AsksModifiers(string question) => Modifiers().IsMatch(question) && !Changed().IsMatch(question);

    public static AnswerResponse PatientOwes(PriceResponse result, ExplanationResponse explained)
    {
        var each = new List<(string Line, string Text)>();
        foreach (var line in result.Lines)
        {
            var parts = ClaimAmounts.PatientOf(line).ToList();
            each.AddRange(parts.Select(p => (line.Id, p.Payee is { } payee ? $"To the {payee}, {char.ToLowerInvariant(p.Text[0])}{p.Text[1..]}" : p.Text)));

            // A part without an amount is said beside the part that has one.
            each.AddRange(line.Estimates.Where(e => parts.Count > 0 && !parts.Exists(p => (p.System, p.Payee) == (e.PaymentSystem, e.Payee)))
                .Select(e => (e.Payee, Why: e.Amounts.GetValueOrDefault("allowed")?.Reason?.Text)).Where(e => e.Why is not null).Distinct()
                .Select(e => (line.Id, $"{(e.Payee is { } payee ? $"To the {payee}, no price" : "Part of it has no price")}. {e.Why}")));
            if (parts.Count == 0)
            {
                each.Add((line.Id, $"No price. {string.Join(" ", ClaimAmounts.WhyNone(line).Select(r => r.Text))}".TrimEnd()));
            }
        }

        List<string> says = [.. Each(each)];
        says.AddRange(ClaimAmounts.PatientOfClaim(result.Lines).Select(c => c.Text));

        var estimates = result.Lines.SelectMany(l => l.Estimates.Select(e => (l.Id, Estimate: e))).ToList();
        says.AddRange(Each(estimates.Where(e => Denials.Of(e.Estimate) is not null).Select(e => (e.Id, Denials.Of(e.Estimate)!.Text))));
        says.AddRange(Each(estimates.Where(e => Denials.Of(e.Estimate) is null)
            .SelectMany(e => e.Estimate.Facts.Defaults.Where(d => Free.Contains(d.Reason)).Select(d => (e.Id, d.Text)))));

        // Each rate with the lines it is taken on, read from the steps that take it.
        var paid = estimates.Where(e => Denials.Of(e.Estimate) is null).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var steps = explained.Lines.Where(l => paid.Contains(l.Line)).SelectMany(l => l.Estimates.SelectMany(e => e.Trace).Select(s => (l.Line, Step: s))).ToList();
        var rates = Rates(steps, CommonRules.Coinsurance).Where(r => r.Rate > 0).Distinct().ToList();
        if (rates.Select(r => r.Rate).Distinct().ToList() is [var standard])
        {
            // A line whose deductible waits on an earlier line's answer has no such step, but its amounts show the rate.
            rates.AddRange(estimates.Where(e => rates.TrueForAll(r => r.Line != e.Id) && TakesOnly(e.Estimate, standard)).Select(e => (e.Id, standard)).Distinct().ToList());
        }

        var order = result.Lines.Select(l => l.Id).ToList();
        foreach (var rate in rates.GroupBy(r => r.Rate, r => r.Line).OrderByDescending(r => r.Key))
        {
            says.Add($"{ClaimAmounts.Capital(ClaimAmounts.Lines([.. rate.Distinct().OrderBy(order.IndexOf)]))}: The patient pays any of the yearly deductible still open, then a coinsurance of {Percent(rate.Key)} of the rest of what Medicare allows.");
        }

        if (steps.Exists(s => s.Step.Rule == CommonRules.Deductible))
        {
            says.AddRange(estimates.SelectMany(e => e.Estimate.Facts.Defaults).Where(d => d.Reason == ReasonCodes.DefaultDeductibleOrder).Select(d => d.Text).Distinct());
        }

        if (Rates(steps, CommonRules.Sequestration).Select(r => r.Rate).Distinct().ToList() is [var cut])
        {
            says.Add($"Medicare's own payment is cut by {Percent(cut)} (sequestration). The patient does not owe that cut.");
        }

        return Written(says);
    }

    public static AnswerResponse NeededModifiers(PriceResponse result, RequiredInputsResponse inputs, IReadOnlyList<string> asked)
    {
        var says = new List<(string Line, string Text)>();
        foreach (var line in result.Lines.Where(l => asked.Count == 0 || asked.Contains(l.Id, StringComparer.Ordinal)))
        {
            var has = line.Input.Modifiers;
            var found = new List<string>();
            var why = ClaimAmounts.WhyNone(line);
            var lacks = why.Any(r => Names(r.Text) || OfPrices.Contains(r.Reason));
            if (inputs.Lines.FirstOrDefault(l => l.Line == line.Id) is { } needs)
            {
                foreach (var need in needs.Required.Select(n => (Need: n, Required: true)).Concat(needs.Optional.Select(n => (Need: n, Required: false))).Where(n => n.Need.Input == "modifiers"))
                {
                    if (need.Need.Choices.FirstOrDefault(c => c.Split(' ').All(m => has.Contains(m, StringComparer.OrdinalIgnoreCase))) is { } chosen)
                    {
                        found.Add($"{chosen.Replace(" ", " and ", StringComparison.Ordinal)} is one of the modifiers the rate depends on ({Or(need.Need.Choices)}).");
                    }
                    else if (!need.Required || !lacks)
                    {
                        // Where the line has no price for want of one, its reason names them.
                        found.Add(need.Need.Choices.Count == 0 ? need.Need.Reason
                            : $"{(need.Required ? "Needs" : "Can have")} {Or(need.Need.Choices)}{(need.Required ? "" : ", if it applies")}. {need.Need.Reason}");
                    }
                }
            }

            // A denial or a warning that names a modifier says what one would change, or that none would.
            found.AddRange(line.Estimates.Select(Denials.Of).OfType<ReasonBody>().Select(d => d.Text).Where(Names));
            if (why.Count > 0)
            {
                found.Add($"No price. {string.Join(" ", why.Select(r => r.Text))}");
            }

            found.AddRange(line.Attention.Concat(line.Estimates.SelectMany(e => e.Attention)).Select(a => a.Text).Where(t => Names(t) && !why.Any(r => r.Text == t)));
            foreach (var finding in line.Estimates.SelectMany(e => e.Checks).SelectMany(c => c.Findings).Where(f => OfPairs.Contains(f.Reason)))
            {
                // The edit is this line's, but the modifier can be on the other one.
                var on = finding.Lines.FirstOrDefault(id => result.Lines.FirstOrDefault(l => l.Id == id)?.Input.Modifiers.Any(m => finding.Text.Contains($"modifier {m}", StringComparison.OrdinalIgnoreCase)) == true);
                found.Add(on is null || on == line.Id ? finding.Text : $"{finding.Text} The modifier is on line {on}.");
            }

            // The other way round: this line's modifier is what another line is paid with.
            found.AddRange(
                from other in result.Lines
                where other.Id != line.Id
                from finding in other.Estimates.SelectMany(e => e.Checks).SelectMany(c => c.Findings)
                where finding.Reason == ReasonCodes.PtpBypassed && finding.Lines.Contains(line.Id)
                let modifier = has.FirstOrDefault(m => finding.Text.Contains($"modifier {m}", StringComparison.OrdinalIgnoreCase))
                where modifier is not null && !other.Input.Modifiers.Contains(modifier, StringComparer.OrdinalIgnoreCase)
                select $"{modifier} is what lets line {other.Id} be paid with line {line.Id}.");

            found = [.. found.Distinct(StringComparer.Ordinal)];
            var lead = has.Count == 0 ? "" : $"Has {And([.. has])}.";
            var none = found.Count == 0 ? has.Count == 0 ? "Nothing Breaking B checks asks for a modifier." : "Nothing Breaking B checks asks for another."
                : has.Count > 0 && why.Count == 0 && line.Estimates.All(e => Denials.Of(e) is null) ? "Nothing Breaking B checks asks for another." : "";
            says.Add((line.Id, string.Join(" ", new[] { lead }.Concat(found).Append(none).Where(s => s.Length > 0))));
        }

        return Written([
            .. Each(says),
            "A modifier belongs on a line only when the medical record supports it, which Breaking B cannot see.",
        ]);
    }

    private static AnswerResponse Written(IEnumerable<string> says) => new()
    {
        Label = GeneralAnswers.Label,
        Answer = [.. says.Select(s => new AnswerSentence(s, "notice", []))],
        Citations = [],
        NoSource = false,
        PromptVersion = GeneralAnswers.Version,
    };

    // The same words are said once, for all the lines they are true of.
    private static IEnumerable<string> Each(IEnumerable<(string Line, string Text)> found) =>
        found.Distinct().GroupBy(f => f.Text, f => f.Line).Select(same => $"{ClaimAmounts.Capital(ClaimAmounts.Lines([.. same]))}: {same.Key}");

    private static IEnumerable<(string Line, decimal Rate)> Rates(IEnumerable<(string Line, StepBody Step)> steps, string rule) =>
        from s in steps
        where s.Step.Rule == rule && s.Step.Operation == "multiply"
        from input in s.Step.Inputs
        where input.Format == "percent"
        select (s.Line, Number(input.Value));

    private static bool TakesOnly(EstimateBody e, decimal rate) =>
        e.Amounts.GetValueOrDefault("allowed")?.Value is { } allowed
        && e.IfAnswered.Any(a => a.PatientResponsibility.Scenarios?.FirstOrDefault(s => s.Deductible == "met")?.Value is { } met
            && Number(met) == decimal.Round(Number(allowed) * rate, 2, MidpointRounding.AwayFromZero));

    private static decimal Number(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string Percent(decimal rate) => $"{(rate * 100).ToString("0.##", CultureInfo.InvariantCulture)}%";

    private static bool Names(string text) => text.Contains("modifier", StringComparison.OrdinalIgnoreCase);

    private static string And(IReadOnlyList<string> of) => of.Count == 1 ? of[0] : $"{string.Join(", ", of.Take(of.Count - 1))} and {of[^1]}";

    // A choice of two entered together is one choice.
    private static string Or(IReadOnlyList<string> choices)
    {
        var each = choices.Select(c => c.Replace(" ", " with ", StringComparison.Ordinal)).ToList();
        return each.Count == 1 ? each[0] : $"{string.Join(", ", each.Take(each.Count - 1))} or {each[^1]}";
    }

    [GeneratedRegex(
        @"^\W*(?:how\s+much|what)\s+(?:do|does|is|will|would)\s+(?:(?:a|my|the|this)\s+)?patient(?:['’]s)?\s+(?:(?:have|need)\s+to\s+)?(?!.*\band\s+(?!how\b|why\b))(?:co-?insurance|cost|owes?|part|pays?|portion|responsib\w+|share)\b[^.?!;]*\b(?:(?:all|each|every)\b[^.?!;]*\blines?|line[\s-]+by[\s-]+line)\b(?:\s*,?\s*and\s+(?:how|why))?\W*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex Patient();

    [GeneratedRegex(
        @"^\W*(?:(?:what|which)\s+modifiers?\s+(?=[^.?!;]*\b(?:claim|lines?)\b)(?=[^.?!;]*\b(?:have\s+to|missing|must|need(?:ed|s)?|require[ds]?|should)\b)(?:are|do|does|is|must|should)\b|(?:are|do|does|is)\s+(?:any|each|every)\b(?=[^.?!;]*\blines?\b)(?=[^.?!;]*\b(?:missing|need|require)\b)(?=[^.?!;]*\bmodifiers?\b))[^.?!;]*\W*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex Modifiers();

    // A question about something other than the claim as it is goes to the model, which can have it priced again.
    [GeneratedRegex(@"\b(?:chang\w+|except|if|instead|last|next|unless|were|without)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Changed();
}
