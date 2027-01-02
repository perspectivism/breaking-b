using System.Globalization;
using BreakingB.Pricing.Contract;

namespace BreakingB.Ai;

/// <summary>
/// The engine's amounts of a claim in sentences, for a question about it (AI-01): what Medicare allows and who pays it, for
/// each line and for the whole claim, for each answer still open and each deductible case. Nothing here prices anything: a
/// claim's total adds the amounts its lines have, as the worksheet does (WS-09, ADR 0074).
/// </summary>
internal static class ClaimAmounts
{
    /// <summary>An answer still open: a place of service, the clinician's status, or neither.</summary>
    private sealed record Answer(string? Setting, string? Qp);

    /// <summary>What Medicare allows, and who pays it in each deductible case; one case, unnamed, when only one applies.</summary>
    private sealed record Shares(decimal Allowed, IReadOnlyList<(string? Deductible, decimal Medicare, decimal Patient)> Split);

    /// <summary>What a line is paid, to each payee and from each payment system, in words.</summary>
    public static IEnumerable<(string System, string? Payee, string Text)> OfLine(LineBodyResult line) => OfLine(line, Say);

    /// <summary>The same, of what the patient pays alone.</summary>
    public static IEnumerable<(string System, string? Payee, string Text)> PatientOf(LineBodyResult line) => OfLine(line, SayPatient);

    private static IEnumerable<(string System, string? Payee, string Text)> OfLine(LineBodyResult line, Func<Shares, string> inWords)
    {
        foreach (var part in line.Estimates.GroupBy(e => (e.PaymentSystem, e.Payee)))
        {
            var says = Say(Open(Varied([.. part])).Select(a => (Answer: a, Shares: Of(part.FirstOrDefault(e => Fits(e, a, part)), a))), inWords);
            if (says is not null)
            {
                yield return (part.Key.PaymentSystem, part.Key.Payee, says);
            }
        }
    }

    /// <summary>
    /// What the claim comes to, once for each payee: several where a facility and a clinician bill apart (PS-04). Lines
    /// without an amount are named as left out. Nothing where the amounts do not add up to one claim: a line paid twice, or
    /// national amounts beside local ones (ENG-09).
    /// </summary>
    public static IEnumerable<(string? Payee, string Text)> OfClaim(IReadOnlyList<LineBodyResult> lines) => OfClaim(lines, Say);

    /// <summary>The same, of what the patient pays alone.</summary>
    public static IEnumerable<(string? Payee, string Text)> PatientOfClaim(IReadOnlyList<LineBodyResult> lines) => OfClaim(lines, SayPatient);

    private static IEnumerable<(string? Payee, string Text)> OfClaim(IReadOnlyList<LineBodyResult> lines, Func<Shares, string> inWords)
    {
        if (lines.Count < 2)
        {
            yield break;
        }

        foreach (var payee in lines.SelectMany(l => l.Estimates).Select(e => e.Payee).Distinct().Order(StringComparer.Ordinal))
        {
            if (Sums(lines, payee) is not { } sums || Say(sums.Of.Select(s => (s.Answer, (Shares?)s.Shares)), inWords) is not { } says)
            {
                continue;
            }

            var left = lines.Select(l => l.Id).Except(sums.Lines, StringComparer.Ordinal).ToList();
            yield return (payee, $"{Whose(payee)}, adding up {(left.Count > 0 ? Lines(sums.Lines) : lines.Count == 2 ? "both lines" : $"all {lines.Count} lines")}: {says}{(left.Count == 0 ? "" : $" {Capital(Lines(left))} {(left.Count == 1 ? "is" : "are")} not in it.")}");
        }
    }

    /// <summary>What Medicare allows for the claim's lines paid to no one in particular, the least and the most; null when it does not add up.</summary>
    public static (decimal Least, decimal Most)? Total(IReadOnlyList<LineBodyResult> lines) =>
        Sums(lines, null) is { } sums && sums.Lines.Count == lines.Count ? (sums.Of.Min(s => s.Shares.Allowed), sums.Of.Max(s => s.Shares.Allowed)) : null;

    /// <summary>
    /// Each line's allowed amount in one result beside another's, for the same payment system, payee and answers, with the
    /// difference; only what both have.
    /// </summary>
    public static IEnumerable<(LineBodyResult Line, string? Payee, string? Answer, decimal Before, decimal After)> Differences(IReadOnlyList<LineBodyResult> before, IReadOnlyList<LineBodyResult> after)
    {
        foreach (var line in after)
        {
            var old = before.FirstOrDefault(l => l.Id == line.Id);
            foreach (var e in line.Estimates)
            {
                // Each payee's estimates are told apart among themselves: the hospital's setting is no alternative to the clinician's.
                List<EstimateBody> earlier = Alike(old), later = Alike(line);
                // A year with one rate for every clinician, as before 2026, is compared with each rate of a year that has two (ADJ-10).
                // A line with one setting in each is compared where the change is the setting itself.
                foreach (var o in earlier.Where(o => (o.Setting == e.Setting || !(Several(earlier, x => x.Setting) || Several(later, x => x.Setting)))
                    && (o.QpStatus == e.QpStatus || o.QpStatus is null || e.QpStatus is null)))
                {
                    if (Value(o, "allowed") is { } was && Value(e, "allowed") is { } now)
                    {
                        // An answer given is no condition: only one that is open in either result is named.
                        var openQp = Several(later, x => x.QpStatus) || Several(earlier, x => x.QpStatus);
                        yield return (line, e.Payee, Words(new Answer(Several(later, x => x.Setting) ? e.Setting : null, openQp ? e.QpStatus ?? o.QpStatus : null)), was, now);
                    }
                }

                List<EstimateBody> Alike(LineBodyResult? l) => [.. (l?.Estimates ?? []).Where(x => (x.PaymentSystem, x.Payee) == (e.PaymentSystem, e.Payee))];
            }
        }
    }

    /// <summary>Why a line has no amount at all: the line's own reason, or those of its estimates; none where any has an amount.</summary>
    public static IReadOnlyList<ReasonBody> WhyNone(LineBodyResult line) =>
        line.Unavailable is { } why ? [why]
        : line.Estimates.Any(e => Value(e, "allowed") is not null) ? []
        : [.. line.Estimates.Select(e => e.Amounts.GetValueOrDefault("allowed")?.Reason).OfType<ReasonBody>().DistinctBy(r => r.Text)];

    /// <summary>Whether two results give a line the same amounts, denied for the same reason if at all.</summary>
    public static bool Same(LineBodyResult one, LineBodyResult other) =>
        OfLine(one).SequenceEqual(OfLine(other)) && one.Estimates.Select(e => Denials.Of(e)?.Text).SequenceEqual(other.Estimates.Select(e => Denials.Of(e)?.Text));

    /// <summary>"line 2", or "line 2, paid to the facility" where the hospital and the clinician are each paid for a line (PS-04).</summary>
    public static string Named(string line, string? payee) => payee is null ? $"line {line}" : $"line {line}, paid to the {payee}";

    public static string Dollars(decimal amount) => $"${amount.ToString("#,0.00", CultureInfo.InvariantCulture)}";

    /// <summary>"$1.84 more (2.0%)", "$1.84 less (2.0%)" or "the same".</summary>
    public static string Change(decimal before, decimal after) =>
        after == before ? "the same"
        : $"{Dollars(Math.Abs(after - before))} {(after > before ? "more" : "less")}{(before == 0 ? "" : $" ({decimal.Round(Math.Abs(after - before) / before * 100, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture)}%)")}";

    public static string Lines(IReadOnlyList<string> ids) => ids.Count == 1 ? $"line {ids[0]}" : $"lines {string.Join(", ", ids.Take(ids.Count - 1))} and {ids[^1]}";

    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static (IReadOnlyList<string> Lines, IReadOnlyList<(Answer Answer, Shares Shares)> Of)? Sums(IReadOnlyList<LineBodyResult> lines, string? payee)
    {
        var paid = lines.Select(l => (l.Id, Of: l.Estimates.Where(e => e.Payee == payee && Value(e, "allowed") is not null).ToList())).Where(l => l.Of.Count > 0).ToList();

        // Where the place is open, a line can be paid as one claim under one answer and as two under another.
        if (paid.Count == 0 || lines.Any(l => l.Estimates.Select(e => e.Payee is null).Distinct().Count() > 1)
            || Apart([.. paid.SelectMany(l => l.Of).Select(e => e.Facts)]))
        {
            return null;
        }

        var answers = Open([.. paid.SelectMany(l => Varied(l.Of))]);
        var sums = new List<(Answer, Shares)>();
        foreach (var answer in answers)
        {
            var each = new List<Shares>();
            foreach (var line in paid)
            {
                var fits = line.Of.Where(e => Fits(e, answer, line.Of)).ToList();
                if (fits.Count != 1 || Of(fits[0], answer) is not { } shares)
                {
                    return null;
                }

                each.Add(shares);
            }

            sums.Add((answer, new Shares(each.Sum(s => s.Allowed), Split(each))));
        }

        return ([.. paid.Select(l => l.Id)], sums);
    }

    // As the worksheet has it: a rate that is the same everywhere, such as a drug's, adds to any other.
    private static bool Apart(List<FactsBody> facts) =>
        (facts.Exists(f => f.GeographicBasis == "national") && facts.Exists(f => f.GeographicBasis == "local"))
        || facts.Select(f => f.DateBasis is { Kind: "referenceDate", Date: var day } ? day : (DateOnly?)null).Distinct().Count() > 1;

    // Only what a line has several of is open: a setting or status that was given is no answer to wait for.
    private static IEnumerable<EstimateBody> Varied(List<EstimateBody> of)
    {
        var (setting, qp) = (Several(of, e => e.Setting), Several(of, e => e.QpStatus));
        return of.Select(e => e with { Setting = setting ? e.Setting : null, QpStatus = qp ? e.QpStatus : null });
    }

    private static bool Several(IEnumerable<EstimateBody> of, Func<EstimateBody, string?> what) => of.Select(what).Distinct().Count() > 1;

    // Known for the claim only where every line has it: in one case, or in both.
    private static IReadOnlyList<(string?, decimal, decimal)> Split(List<Shares> each)
    {
        if (each.Any(s => s.Split.Count == 0))
        {
            return [];
        }

        return [.. (each.Any(s => s.Split.Count > 1) ? Cases : [null]).Select(c => (c, each.Sum(s => In(s, c).Medicare), each.Sum(s => In(s, c).Patient)))];

        static (string? Deductible, decimal Medicare, decimal Patient) In(Shares s, string? c) => s.Split.Count == 1 ? s.Split[0] : s.Split.First(x => x.Deductible == c);
    }

    // The deductible cases an amount can have.
    private static readonly string?[] Cases = ["met", "notMet"];

    private static IReadOnlyList<Answer> Open(IEnumerable<EstimateBody> estimates)
    {
        var all = estimates.ToList();
        var settings = all.Select(e => e.Setting).OfType<string>().Concat(all.SelectMany(e => e.IfAnswered).Select(a => a.Setting).OfType<string>()).Distinct().ToList();
        var statuses = all.Select(e => e.QpStatus).OfType<string>().Concat(all.SelectMany(e => e.IfAnswered).Select(a => a.QpStatus).OfType<string>()).Distinct().ToList();
        return [.. from setting in settings.Cast<string?>().DefaultIfEmpty() from qp in statuses.Cast<string?>().DefaultIfEmpty() select new Answer(setting, qp)];
    }

    private static bool Fits(EstimateBody e, Answer answer, IEnumerable<EstimateBody> of) =>
        (e.Setting is null || e.Setting == answer.Setting || !Several(of, o => o.Setting)) && (e.QpStatus is null || e.QpStatus == answer.Qp || !Several(of, o => o.QpStatus));

    private static Shares? Of(EstimateBody? e, Answer answer)
    {
        if (e is null || Value(e, "allowed") is not { } allowed)
        {
            return null;
        }

        var (medicare, patient) = (e.Amounts.GetValueOrDefault("medicarePayment"), e.Amounts.GetValueOrDefault("patientResponsibility"));
        if (medicare is null or { Status: "unavailable" }
            && e.IfAnswered.FirstOrDefault(a => (a.Setting is null || a.Setting == answer.Setting) && (a.QpStatus is null || a.QpStatus == answer.Qp)) is { } answered)
        {
            (medicare, patient) = (answered.MedicarePayment, answered.PatientResponsibility);
        }

        if (medicare is { Value: { } m } && patient is { Value: { } p })
        {
            return new Shares(allowed, [(null, Number(m), Number(p))]);
        }

        var cases = from c in Cases
                    let x = Case(medicare, c)
                    let y = Case(patient, c)
                    where x is not null && y is not null
                    select (c, x.Value, y.Value);
        return new Shares(allowed, cases.ToList() is { Count: 2 } both ? both : []);

        static decimal? Case(AmountBody? amount, string? deductible) =>
            (amount?.Value ?? amount?.Scenarios?.FirstOrDefault(s => s.Deductible == deductible)?.Value) is { } value ? Number(value) : null;
    }

    // Answers that come to the same are said once, and an open question that changes nothing is not named.
    private static string? Say(IEnumerable<(Answer Answer, Shares? Shares)> each, Func<Shares, string> inWords)
    {
        var said = each.Where(x => x.Shares is not null).Select(x => (x.Answer, Text: inWords(x.Shares!))).ToList();
        if (said.GroupBy(s => s.Answer.Qp).All(Same))
        {
            said = [.. said.Select(s => (s.Answer with { Setting = null }, s.Text)).Distinct()];
        }

        if (said.GroupBy(s => s.Answer.Setting).All(Same))
        {
            said = [.. said.Select(s => (s.Answer with { Qp = null }, s.Text)).Distinct()];
        }

        // What Medicare allows is said once where only who pays it depends on the answer, as after another line's deductible.
        var allows = each.Where(x => x.Shares is not null).Select(x => $"Medicare allows {Dollars(x.Shares!.Allowed)}").Distinct().ToList();
        if (said.Count > 1 && allows is [var one] && said.TrueForAll(s => s.Text.StartsWith($"{one}: ", StringComparison.Ordinal)))
        {
            return $"{one}. {string.Join(" ", said.Select(s => $"If {Words(s.Answer)}, {s.Text[(one.Length + 2)..]}."))}";
        }

        return said.Count == 0 ? null : string.Join(" ", said.Select(s => Words(s.Answer) is { } answer ? $"If {answer}, {s.Text}." : $"{Capital(s.Text)}."));

        static bool Same(IEnumerable<(Answer, string Text)> of) => of.Select(s => s.Text).Distinct().Count() == 1;
    }

    private static string Say(Shares s) => s.Split switch
    {
        [] => $"Medicare allows {Dollars(s.Allowed)}",
        [var only] => $"Medicare allows {Dollars(s.Allowed)}: Medicare pays {Dollars(only.Medicare)} and the patient pays {Dollars(only.Patient)}",
        [var met, var not, ..] => $"Medicare allows {Dollars(s.Allowed)}: once the yearly deductible is met, Medicare pays {Dollars(met.Medicare)} and the patient pays {Dollars(met.Patient)}; "
            + $"with none of it paid yet, Medicare pays {Dollars(not.Medicare)} and the patient pays {Dollars(not.Patient)}",
    };

    private static string SayPatient(Shares s) => s.Split switch
    {
        [] => "what the patient pays is not known",
        [var only] => $"the patient pays {Dollars(only.Patient)}",
        [var met, var not, ..] when met.Patient == not.Patient => $"the patient pays {Dollars(met.Patient)}",
        [var met, var not, ..] => $"the patient pays {Dollars(met.Patient)} once the yearly deductible is met, or {Dollars(not.Patient)} with none of it paid yet",
    };

    /// <summary>What an estimate depends on, such as "the service was given in a facility"; null where nothing is open.</summary>
    public static string? If(string? setting, string? qp) => Words(new Answer(setting, qp));

    private static string? Words(Answer answer)
    {
        string?[] parts =
        [
            answer.Setting switch
            {
                null => null,
                "facility" => "the service was given in a facility",
                "nonFacility" => "the service was given in an office or at home",
                "asc" => "the service was given at an ambulatory surgical center",
                "outpatientHospital" => "the service was given at a hospital outpatient department",
                "criticalAccessHospital" => "the service was given at a critical access hospital",
                _ => $"the setting is {answer.Setting}",
            },
            answer.Qp switch
            {
                null => null,
                "qp" => "the clinician is a Qualifying APM Participant (QP)",
                _ => "the clinician is not a Qualifying APM Participant (QP)",
            },
        ];
        return parts.OfType<string>().ToList() is { Count: > 0 } known ? string.Join(" and ", known) : null;
    }

    private static string Whose(string? payee) => payee switch
    {
        null => "The whole claim",
        "facility" => "The facility's claim",
        "clinician" => "The clinician's claim",
        _ => $"The {payee}'s claim",
    };

    private static decimal? Value(EstimateBody e, string kind) => e.Amounts.GetValueOrDefault(kind)?.Value is { } value ? Number(value) : null;

    private static decimal Number(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
}
