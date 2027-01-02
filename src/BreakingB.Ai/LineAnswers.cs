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
    // What the estimate says of the patient's amount: why it is not the usual share, or what would change it.
    private static readonly HashSet<string> OfPatients = new(StringComparer.Ordinal)
    {
        ReasonCodes.DenialExpected, ReasonCodes.LimitingCharge, ReasonCodes.NoCostSharing, ReasonCodes.NoCostSharingUnassigned, ReasonCodes.PreventiveBecameDiagnostic,
    };

    // What the checks say of a modifier that is on the claim, or of one that would change what they found.
    private static readonly HashSet<string> OfPairs = new(StringComparer.Ordinal) { ReasonCodes.PtpBypassed, ReasonCodes.PtpUndetermined };

    // An unpriced line's reasons that are about its modifiers without the word.
    private static readonly HashSet<string> OfPrices = new(StringComparer.Ordinal) { ReasonCodes.ModifiersNotPublished, ReasonCodes.OtherModifiersPublished };

    /// <summary>Whether the question asks what the patient owes for every line, and nothing else.</summary>
    public static bool AsksPatient(string question) => Patient().IsMatch(question);

    /// <summary>Whether the question asks which modifiers the claim's lines need, and nothing else.</summary>
    public static bool AsksModifiers(string question) => Modifiers().IsMatch(question);

    /// <param name="notAssigned">Whether the request says the claim is not assigned, though not every line can be priced so.</param>
    public static AnswerResponse PatientOwes(PriceResponse result, ExplanationResponse explained, bool notAssigned)
    {
        var each = new List<(string Line, string Text)>();
        foreach (var line in result.Lines)
        {
            var parts = ClaimAmounts.PatientOf(line).ToList();
            each.AddRange(parts.Select(p => (line.Id, To(p.Payee, $"{p.Text}{WhyNotKnown(line, p.System, p.Payee)}"))));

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
        says.AddRange(Each(result.Lines.SelectMany(l => Denied(l).Select(d => (l.Id, d)))));
        says.AddRange(WhoPays(result, explained, notAssigned, shares: false));
        return Written(says);
    }

    // What sets the patient's share and Medicare's, each thing said once for the lines it is true of.
    private static List<string> WhoPays(PriceResponse result, ExplanationResponse explained, bool notAssigned, bool shares)
    {
        var says = new List<string>();
        var estimates = result.Lines.SelectMany(l => l.Estimates.Select(e => (l.Id, Estimate: e))).ToList();

        // A line without an amount has no share to explain.
        estimates.RemoveAll(e => Denials.Of(e.Estimate) is not null || e.Estimate.Amounts.GetValueOrDefault("allowed")?.Value is null);
        says.AddRange(Each(estimates.SelectMany(e => e.Estimate.Facts.Defaults.Where(d => OfPatients.Contains(d.Reason) || (notAssigned && d.Reason == ReasonCodes.DefaultAssignment)).Select(d => (e.Id, d.Text)))));

        // Each rate with the lines it is taken on, read from the steps that take it. The limiting charge sets what the patient
        // owes on a line that is not assigned, so its rate explains nothing.
        var rates = new List<Share>();
        foreach (var (id, estimate) in estimates.Where(e => !IsUnassigned(e.Estimate)))
        {
            var steps = explained.Lines.Where(l => l.Line == id).SelectMany(l => l.Estimates)
                .FirstOrDefault(e => (e.PaymentSystem, e.Setting, e.QpStatus) == (estimate.PaymentSystem, estimate.Setting, estimate.QpStatus))?.Trace ?? [];
            var limit = steps.FirstOrDefault(s => s.Result.Name == CommonRules.LimitedCoinsurance && Number(s.Result.Value) < Number(s.Inputs[0].Value));
            rates.AddRange(Rates(steps, CommonRules.Coinsurance).Where(r => r > 0)
                .Select(r => new Share(id, Payee(result, id, estimate), r, steps.Any(s => s.Rule == CommonRules.Deductible), limit is null ? null : Number(limit.Inputs[1].Value), limit?.Inputs[1].Name == CommonRules.LimitLeft)));
        }

        if (rates.Select(r => r.Rate).Distinct().ToList() is [var standard])
        {
            // A line whose deductible waits on an earlier line's answer has no such step, but its amounts show the rate.
            rates.AddRange(estimates.Where(e => rates.TrueForAll(r => r.Line != e.Id) && !IsUnassigned(e.Estimate) && TakesOnly(e.Estimate, standard))
                .Select(e => new Share(e.Id, Payee(result, e.Id, e.Estimate), standard, true, null, false)).ToList());
        }

        var order = result.Lines.Select(l => l.Id).ToList();
        says.AddRange(Each(rates.OrderByDescending(s => s.Rate).ThenBy(s => order.IndexOf(s.Line)).Select(s => (s.Line, To(s.Payee, s.Text)))));

        var traced = explained.Lines.Where(l => estimates.Exists(e => e.Id == l.Line)).SelectMany(l => l.Estimates).SelectMany(e => e.Trace).ToList();
        if (traced.Exists(s => s.Rule == CommonRules.Deductible))
        {
            says.AddRange(estimates.SelectMany(e => e.Estimate.Facts.Defaults).Where(d => d.Reason is ReasonCodes.DefaultDeductibleOrder or ReasonCodes.HospitalDeductibleOrder).Select(d => d.Text).Distinct());
        }

        if (Rates(traced, CommonRules.Sequestration).Distinct().ToList() is [var cut])
        {
            // Not assigned, the patient owes up to the limiting charge less what Medicare pays after the cut (ADJ-08).
            var bears = estimates.Where(e => IsUnassigned(e.Estimate)).Select(e => e.Id).Distinct().ToList();
            says.Add($"Medicare's own payment is cut by {Percent(cut)} (sequestration). "
                + (bears.Count == 0 ? $"The patient does not owe that cut{(shares ? ", so the two shares add up to less than what Medicare allows" : "")}."
                    : estimates.TrueForAll(e => bears.Contains(e.Id)) ? "The patient's amount includes that cut, because the claim is not assigned."
                    : $"The patient's amount includes that cut for {ClaimAmounts.Lines(bears)}, priced as not assigned."));
        }

        return says;
    }

    /// <summary>How each line's allowed amount comes about, by line, and what sets who pays it, for a question that asks how.</summary>
    public static (ILookup<string, (string? Payee, string Text)> Lines, IReadOnlyList<string> All) How(PriceResponse result, ExplanationResponse explained) =>
        (result.Lines.SelectMany(l => Steps(l, explained).Select(s => (l.Id, Says: s))).ToLookup(l => l.Id, l => l.Says, StringComparer.Ordinal),
            WhoPays(result, explained, notAssigned: false, shares: true));

    /// <summary>Whether the question asks who pays, and not only what Medicare allows.</summary>
    public static bool AsksShares(string question) => Shares().IsMatch(question);

    /// <summary>A step in words: what it works out, from what, such as "Allowed amount: fee schedule amount $10.00 × units 2 = $20.00".</summary>
    public static string InWords(StepBody step)
    {
        var inputs = step.Inputs.Select(i => $"{Small(i.Name)} {Whole(i)}").ToList();
        return inputs.Count < 2 ? $"{step.Result.Name}: {Shown(step.Result)}" : $"{step.Result.Name}: {step.Operation switch
        {
            "add" => string.Join(" + ", inputs),
            "subtract" => string.Join(" − ", inputs),
            "multiply" => string.Join(" × ", inputs),
            "divide" => string.Join(" ÷ ", inputs),
            "lesserOf" => $"the lesser of {And(inputs)}",
            "greaterOf" => $"the greater of {And(inputs)}",
            _ => string.Join(", ", inputs),
        }} = {Shown(step.Result)}";
    }

    /// <summary>What the claim comes to with a line left out, priced again without it; or what the lines asked about come to.</summary>
    public static AnswerResponse Without(PriceResponse result, string line, IReadOnlyList<string> asked)
    {
        if (result.Lines.Where(l => asked.Contains(l.Id)).ToList() is { Count: > 0 } about)
        {
            return Written(about.SelectMany(l => ClaimAmounts.OfLine(l).Select(p => $"{ClaimAmounts.Capital(ClaimAmounts.Named(l.Id, p.Payee))}, without line {line}: {p.Text}")
                .Concat(ClaimAmounts.WhyNone(l) is { Count: > 0 } none ? [$"Line {l.Id}, without line {line}: no price. {string.Join(" ", none.Select(r => r.Text))}"] : [])
                .Concat(Denied(l).Select(d => $"Line {l.Id}: {d}"))));
        }

        var claim = ClaimAmounts.OfClaim(result.Lines).Select(c => c.Text).ToList();
        IEnumerable<string> says = claim.Count > 0 ? claim
            : result.Lines.SelectMany(l => ClaimAmounts.WhyNone(l) is { Count: > 0 } none ? [$"Line {l.Id}: no price. {string.Join(" ", none.Select(r => r.Text))}"]
                : ClaimAmounts.OfLine(l).Select(p => $"{ClaimAmounts.Capital(ClaimAmounts.Named(l.Id, p.Payee))}: {p.Text}"));
        const string whole = "The whole claim, adding up ";
        return Written([.. says.Select((s, n) => s.StartsWith(whole, StringComparison.Ordinal) ? $"Without line {line}, adding up {(result.Lines.Count == 2 ? ClaimAmounts.Lines([.. result.Lines.Select(l => l.Id)]) + s[(whole.Length + "both lines".Length)..] : s[whole.Length..])}"
            : n == 0 ? $"Without line {line}: {char.ToLowerInvariant(s[0])}{s[1..]}" : s)]);
    }

    // What each payment system's prices are called.
    private static readonly Dictionary<string, string> Lists = new(StringComparer.Ordinal)
    {
        ["ambulance"] = "the ambulance fee schedule",
        ["anesthesia"] = "Medicare's anesthesia rates",
        ["asc"] = "the ambulatory surgical center rates",
        ["clinical-lab"] = "the clinical laboratory fee schedule",
        ["dmepos"] = "the DMEPOS fee schedule",
        ["opps"] = "the hospital outpatient rates",
        ["part-b-drugs"] = "the Part B drug prices",
        ["physician-fee-schedule"] = "the physician fee schedule",
        ["vaccine-administration"] = "the vaccine administration rates",
    };

    private static IEnumerable<(string? Payee, string Text)> Steps(LineBodyResult line, ExplanationResponse explained)
    {
        var steps = explained.Lines.Where(l => l.Line == line.Id).SelectMany(l => l.Estimates).GroupBy(e => e.PaymentSystem).ToDictionary(g => g.Key, g => g.Select(e => Adjusts(e.Trace)).ToList(), StringComparer.Ordinal);
        var several = line.Estimates.Select(e => e.Payee).Distinct().Count() > 1;
        return
            from e in line.Estimates.DistinctBy(e => (e.PaymentSystem, Payee: several ? e.Payee : null))
            where e.Amounts.GetValueOrDefault("allowed")?.Value is not null && Lists.ContainsKey(e.PaymentSystem)
            let of = steps.GetValueOrDefault(e.PaymentSystem) ?? []
            select (several ? e.Payee : null, $"It is priced from {Lists[e.PaymentSystem]}{Calculation(of)}.");
    }

    // The steps that change an amount of money before anyone pays it: a number of units, a share for both sides, a limit.
    // Those that only work out the published rate are under "Show the math".
    private static List<StepBody> Adjusts(IReadOnlyList<StepBody> trace)
    {
        var steps = trace.TakeWhile(s => s.Rule is not (CommonRules.Coinsurance or CommonRules.Deductible or CommonRules.Sequestration))
            .Where(s => s.Operation is "multiply" or "divide" or "lesserOf" or "greaterOf" && s.Inputs.Count > 1 && s.Inputs[0].Format == "dollars" && s.Result.Format == "dollars"
                && !(s.Operation == "multiply" && s.Inputs.Skip(1).All(i => i.Format != "dollars" && Number(i.Value) == 1))).ToList();

        // Units multiplied in and divided out again, for an amount paid by side, cancel out.
        for (var i = 0; i + 1 < steps.Count; i++)
        {
            if (steps[i] is { Operation: "multiply" } times && steps[i + 1] is { Operation: "divide" } by && by.Inputs[0].Value == times.Result.Value && by.Result.Value == times.Inputs[0].Value)
            {
                steps.RemoveRange(i, 2);
                i--;
            }
        }

        return steps;
    }

    // With numbers where every estimate of the line has the same; an amount that depends on an open answer is only named.
    private static string Calculation(List<List<StepBody>> each)
    {
        if (each.Count == 0 || each[0].Count == 0 || each.Exists(e => !e.Select(s => s.Formula.Length == 0 ? "" : s.Rule + s.Operation).SequenceEqual(each[0].Select(s => s.Rule + s.Operation))))
        {
            return "";
        }

        return ": " + string.Join("; ", each[0].Select((step, n) =>
        {
            var inputs = step.Inputs.Select((input, i) => each.TrueForAll(e => e[n].Inputs.Count > i && e[n].Inputs[i].Value == input.Value) ? $"{Small(input.Name)} {(n > 0 && input.Value == each[0][n - 1].Result.Value ? Shown(input) : Whole(input))}" : Small(input.Name)).ToList();
            var result = each.TrueForAll(e => e[n].Result.Value == step.Result.Value) ? $" = {Shown(step.Result)}" : "";
            return step.Operation switch
            {
                "multiply" => string.Join(" × ", inputs) + result,
                "divide" => string.Join(" ÷ ", inputs) + result,
                "lesserOf" => $"the lesser of {And(inputs)}{result}",
                _ => $"the greater of {And(inputs)}{result}",
            };
        }));
    }

    // A name that starts a step's input starts no sentence here; an acronym keeps its capitals.
    private static string Small(string name) => name.Length > 1 && char.IsUpper(name[0]) && !char.IsUpper(name[1]) ? char.ToLowerInvariant(name[0]) + name[1..] : name;

    private static string Shown(ValueBody value) => value.Format switch
    {
        "dollars" => ClaimAmounts.Dollars(Number(value.Value)),
        "percent" => Percent(Number(value.Value)),
        _ => value.Value,
    };

    // A drug's price has a tenth of a cent, and the multiplication comes out only with it. An amount with more places was
    // worked out, not published, and is shown in cents.
    private static string Whole(ValueBody value) =>
        value.Format == "dollars" && Number(value.Value) is var amount && amount != decimal.Round(amount, 2) && amount == decimal.Round(amount, 4)
            ? $"${amount.ToString("#,0.00##", CultureInfo.InvariantCulture)}"
            : Shown(value);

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
                    if (need.Need.Choices.Where(c => c.Split(' ').All(m => has.Contains(m, StringComparer.OrdinalIgnoreCase))).MaxBy(c => c.Split(' ').Length) is { } chosen)
                    {
                        found.Add($"{chosen.Replace(" ", " with ", StringComparison.Ordinal)} is one of the choices the rate depends on ({Or(need.Need.Choices)}).");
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
            found.AddRange(Denied(line).Where(Names));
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

    /// <summary>Why a line is denied; where the facility and the clinician each bill for it, on whose claim.</summary>
    public static IEnumerable<string> Denied(LineBodyResult line) =>
        from e in line.Estimates
        let denied = Denials.Of(e)
        where denied is not null
        select line.Estimates.Select(o => o.Payee).Distinct().Count() > 1 && e.Payee is { } payee ? $"On the {payee}'s claim: {denied.Text}" : denied.Text;

    /// <summary>What sets the patient's share of a line, in words.</summary>
    private sealed record Share(string Line, string? Payee, decimal Rate, bool Deductible, decimal? Limit, bool Left)
    {
        public string Text =>
            (Deductible ? $"The patient pays any of the yearly deductible still open, then a coinsurance of {Percent(Rate)} of the rest of what Medicare allows" : $"The patient pays a coinsurance of {Percent(Rate)} of what Medicare allows")
            + (Limit is { } most ? Left ? $", held to the {ClaimAmounts.Dollars(most)} left of Medicare's limit for the month." : $", held to Medicare's limit of {ClaimAmounts.Dollars(most)} for the line." : ".");
    }

    // Whose claim an estimate is of, where a line has more than one.
    private static string? Payee(PriceResponse result, string line, EstimateBody estimate) =>
        result.Lines.First(l => l.Id == line).Estimates.Select(e => e.Payee).Distinct().Count() > 1 ? estimate.Payee : null;

    private static string To(string? payee, string text) => payee is null ? text : $"To the {payee}, {char.ToLowerInvariant(text[0])}{text[1..]}";

    // Priced as not assigned: the patient can owe up to the limiting charge.
    private static bool IsUnassigned(EstimateBody estimate) => estimate.Facts.Defaults.Any(d => d.Reason == ReasonCodes.LimitingCharge);

    // What an amount that is not known waits on, such as the charge of a line the patient pays in full.
    private static string WhyNotKnown(LineBodyResult line, string system, string? payee) =>
        string.Concat(line.Estimates.Where(e => (e.PaymentSystem, e.Payee) == (system, payee) && e.IfAnswered.Count == 0)
            .Select(e => e.Amounts.GetValueOrDefault("patientResponsibility")?.Reason?.Text).OfType<string>().Distinct().Select(r => $" {r}"));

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

    private static IEnumerable<decimal> Rates(IEnumerable<StepBody> steps, string rule) =>
        (from s in steps
         where s.Rule == rule && s.Operation == "multiply"
         from input in s.Inputs
         where input.Format == "percent"
         select Number(input.Value)).Distinct();

    private static bool TakesOnly(EstimateBody e, decimal rate) =>
        e.Amounts.GetValueOrDefault("allowed")?.Value is { } allowed
        && e.IfAnswered.Any(a => a.PatientResponsibility.Scenarios?.FirstOrDefault(s => s.Deductible == "met")?.Value is { } met
            && Number(met) == decimal.Round(Number(allowed) * rate, 2, MidpointRounding.AwayFromZero));

    private static decimal Number(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string Percent(decimal rate) => $"{(rate * 100).ToString("0.##", CultureInfo.InvariantCulture)}%";

    private static bool Names(string text) => text.Contains("modifier", StringComparison.OrdinalIgnoreCase);

    private static string And(List<string> of) => of.Count == 1 ? of[0] : $"{string.Join(", ", of.Take(of.Count - 1))} and {of[^1]}";

    // A choice of two entered together is one choice.
    private static string Or(IReadOnlyList<string> choices)
    {
        var each = choices.Select(c => c.Replace(" ", " with ", StringComparison.Ordinal)).ToList();
        return each.Count == 1 ? each[0] : $"{string.Join(", ", each.Take(each.Count - 1))} or {each[^1]}";
    }

    // Both are whole questions: with any other word in it, such as "as a rental" or "in 2025", it is about something else than
    // the claim as it is, and goes to the model, which can have it priced again.
    private const string OfClaim = @"(?:\s+(?:for|of|on)\s+(?:my|the|this)\s+(?:claim|estimate))?";
    private const string AndWhy = @"(?:\s*[,.?]?\s*(?:and\s+)?(?:(?:explain|say|tell\s+me)\s+)?(?:how|why))?\W*$";

    private const string TheLines =
        @"(?:(?:all|any|each|every)(?:\s+of)?(?:\s+(?:my|the|these|those))?\s+lines?|lines?\s*#?\s*[0-9]+(?:\s*(?:,\s*and|,|and|or|through|to|-)\s*[0-9]+)*|(?:my|the|these|this|those)\s+(?:claim|lines?))" + OfClaim;

    [GeneratedRegex(@"\b(?:beneficiary|co-?insurance|co-?pay\w*|deductible|owes?|patient|shares?)\b|\bout[\s-]of[\s-]pocket\b|\bMedicare\b[^.?!]*\bpays?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Shares();

    [GeneratedRegex(
        @"^\W*(?:(?:(?:can|could)\s+you\s+|please\s+)?(?:show|tell)\s+me\s+)?(?:"
        + @"(?:how\s+much|what)\s+(?:(?:do|does|will|would)\s+)?(?:(?:a|my|the|this)\s+)?(?:beneficiary|patient)\s+(?:(?:has|have|needs?)\s+to\s+|will\s+)?(?:owes?|pays?)"
        + @"|(?:(?:(?:how\s+much|what)\s+(?:are|is)|what['’]?s)\s+)?(?:(?:a|my|the|this)\s+)?(?:beneficiary|patient)(?:['’]s)?\s+(?:co-?insurance|costs?|out[\s-]of[\s-]pocket(?:\s+costs?)?|part|portion|responsibilit(?:ies|y)|share)"
        + @")(?:(?:\s+(?:for|of|on))?\s+(?:all|each|every)(?:\s+of)?(?:\s+(?:my|the|these|those))?(?:\s+[0-9]+)?\s+lines?(?:\s+items?)?|\s+per\s+line(?:\s+item)?|\s*,?\s+line[\s-]+by[\s-]+line)"
        + OfClaim + @"(?:\s+together)?" + AndWhy,
        RegexOptions.IgnoreCase)]
    private static partial Regex Patient();

    [GeneratedRegex(
        @"^\W*(?:"
        + @"(?:what|which)\s+modifiers?\s+(?:do|does|must|should)\s+(?:(?:I|we)\s+(?:(?:have|need)\s+to\s+)?(?:add|enter|have|need|put|report|use)\s+(?:for|on|to)\s+" + TheLines
        + "|" + TheLines + @"\s+(?:have|need|require)(?:\s+to\s+(?:be\s+paid|have))?)"
        + @"|(?:what|which)\s+modifiers?\s+(?:(?:are|is)\s+(?:missing|needed|required)|apply|belongs?|go(?:es)?)\s+(?:for|from|in|on|to|with)\s+" + TheLines
        + @"|(?:are|do|does|is|should)\s+" + TheLines + @"\s+(?:have|missing|need|require)\s+(?:(?:a|another|any)\s+)?(?:(?:missing|required)\s+)?modifiers?"
        + @"|(?:what|which)\s+lines?\s+(?:(?:are|is)\s+missing|needs?|requires?)\s+(?:(?:a|any)\s+)?modifiers?"
        + @"|do\s+(?:I|we)\s+need\s+(?:(?:a|any)\s+)?modifiers?\s+(?:for|on)\s+" + TheLines
        + ")" + AndWhy,
        RegexOptions.IgnoreCase)]
    private static partial Regex Modifiers();
}
