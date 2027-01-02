using System.Globalization;
using System.Text.RegularExpressions;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Ai;

/// <summary>
/// Answers about a line that its own result and one rule settle (AI-01, ADR 0092): that a question takes an amount for
/// another than it is, who can be billed for an item packaged into a facility's payment, and when a DMEPOS item needs its
/// written order. Asked the same, a model agreed that Medicare allows less where it does not, explained a charge as if it
/// were the estimate, said that a notice could make the patient pay for a packaged item, and asked for the written order of
/// DMEPOS for a hospital's drug. No model writes these and nothing is sent.
/// </summary>
internal static partial class LineRules
{
    private static readonly string[] Packaging = ["cfr-419-2"];
    private static readonly string[] NoCharge = ["ch30-bundled", "cfr-489-21"];
    private static readonly string[] OnlyHospital = ["cfr-410-42"];
    private static readonly string[] CenterPackaging = ["cfr-416-164"];
    private static readonly string[] CenterInFull = ["ch14-full-payment"];
    private static readonly string[] Orders = ["cfr-410-38"];
    private static readonly string[] TestOrders = ["cfr-410-32"];
    private static readonly string[] OrdersFirst = ["cfr-410-38", "cms-order-list"];
    private static readonly string[] OrderList = ["cms-order-list"];

    /// <param name="named">The lines the question names; none where it is about any of them.</param>
    /// <param name="supposes">Whether the question is about the claim with a change, which only the order of an item does not depend on.</param>
    /// <returns>The answer, or null where the question is about something else or the line's result does not settle it.</returns>
    public static AnswerResponse? Answer(string question, PriceResponse result, IReadOnlyList<string> named, bool supposes)
    {
        var lines = result.Lines.Where(l => named.Count == 0 || named.Contains(l.Id, StringComparer.Ordinal)).ToList();
        return lines.Count == 0 ? null
            : (supposes ? null : NotLess(question, lines) ?? NotCharge(question, lines, named) ?? NotZero(question, lines, named) ?? Packaged(question, result, lines, named)) ?? WrittenOrder(question, lines);
    }

    // "Why does Medicare allow less than the fee schedule amount?", where it allows all of it.
    private static AnswerResponse? NotLess(string question, List<LineBodyResult> lines)
    {
        if (!Less().IsMatch(question) || (Pays().IsMatch(question) && !Allows().IsMatch(question)))
        {
            return null;
        }

        var amounts = lines.SelectMany(l => l.Estimates).Select(e => (Allowed: e.Amounts.GetValueOrDefault("allowed")?.Value, Fee: e.Amounts.GetValueOrDefault("feeSchedule")?.Value)).ToList();
        if (lines.Exists(l => l.Estimates.Count == 0) || !amounts.TrueForAll(a => a.Allowed is not null && a.Allowed == a.Fee))
        {
            return null;
        }

        var amount = lines.Count == 1 && amounts.Select(a => a.Allowed).Distinct().ToList() is [{ } one] ? $", {Dollars(one)}" : "";
        List<WrittenSentence> says = [new($"Medicare does not allow less than the fee schedule amount for {ClaimAmounts.Lines([.. lines.Select(l => l.Id)])}: it allows all of it{amount}.", [])];
        if (lines is [{ Input.Charge: { Length: > 0 } charge }] && amounts.TrueForAll(a => Number(charge) > Number(a.Fee!)))
        {
            says.Add(new($"Only the charge, {Dollars(charge)}, is higher.", []));
        }

        return Written(says, question);
    }

    // "Why is the estimate for line 2 only $60?", where $60 is the charge entered and the estimate is another amount.
    private static AnswerResponse? NotCharge(string question, List<LineBodyResult> lines, IReadOnlyList<string> named)
    {
        if (named.Count == 0 || !Why().IsMatch(question) || !OfEstimate().IsMatch(question) || SaysCharge().IsMatch(question)
            || lines is not [{ Input.Charge: { Length: > 0 } charge, Estimates.Count: > 0 } line]
            || Amount().Matches(question) is not [var said] || Number(said.Groups[1].Value) != Number(charge)
            || line.Estimates.Any(e => !Values(e).Any() || Values(e).Any(v => Number(v) == Number(charge))))
        {
            return null;
        }

        var lower = line.Estimates.All(e => e.Amounts.GetValueOrDefault("allowed")?.Value is { } allowed && allowed == e.Amounts.GetValueOrDefault("feeSchedule")?.Value && Number(allowed) < Number(charge));
        List<WrittenSentence> says = [new($"{Dollars(charge)} is the charge entered for line {line.Id}, not its estimate.", []), .. Comes(line)];
        if (lower)
        {
            says.Add(new("Medicare allows the fee schedule amount here because it is lower than the charge.", []));
        }

        return Written(says, question);
    }

    private static IEnumerable<WrittenSentence> Comes(LineBodyResult line) =>
        ClaimAmounts.OfLine(line).Select(p => new WrittenSentence($"{(p.Payee is { } payee ? $"To the {payee}: " : "")}{p.Text}", []));

    // "Why does line 2 show $0?", where no amount of it is zero, or only what Medicare pays before the deductible is met.
    private static AnswerResponse? NotZero(string question, List<LineBodyResult> lines, IReadOnlyList<string> named)
    {
        if (named.Count == 0 || !Why().IsMatch(question) || !Zero().IsMatch(question)
            || lines.Exists(l => l.Estimates.Count == 0 || l.Estimates.Any(e => !Values(e).Any() || Settled(e).Any(v => Number(v) == 0))))
        {
            return null;
        }

        List<WrittenSentence> says = [.. lines.SelectMany(l => Comes(l).Select((s, n) => n == 0 ? s with { Text = $"Line {l.Id} is not $0.00. {s.Text}" } : s))];
        if (lines.Exists(l => l.Estimates.Any(e => Values(e).Any(v => Number(v) == 0))))
        {
            says.Add(new("Medicare's payment is $0.00 only while none of the yearly deductible is paid: the patient then pays the whole allowed amount.", []));
        }

        return Written(says, question);
    }

    // The amounts, without what Medicare pays before the yearly deductible is met.
    private static IEnumerable<string> Settled(EstimateBody estimate) =>
        estimate.Amounts.SelectMany(a => (a.Value.Scenarios ?? []).Where(s => a.Key != "medicarePayment" || s.Deductible != "notMet").Select(s => (string?)s.Value).Append(a.Value.Value)).OfType<string>();

    private static IEnumerable<string> Values(EstimateBody estimate) =>
        estimate.Amounts.Values.SelectMany(a => (a.Scenarios ?? []).Select(s => (string?)s.Value).Append(a.Value)).OfType<string>();

    // An item a hospital's or a surgical center's payment for another service already includes: why it shows nothing, and
    // that nobody else can be billed for it.
    private static AnswerResponse? Packaged(string question, PriceResponse result, List<LineBodyResult> lines, IReadOnlyList<string> named)
    {
        if ((named.Count == 0 && result.Lines.Count > 1) || OfAnotherMatter().IsMatch(question))
        {
            return null;
        }

        var (patient, others) = (Bills().IsMatch(question) && Patient().IsMatch(question), OthersBill().IsMatch(question));
        var why = Zero().IsMatch(question) || Unpaid().IsMatch(question) || (!patient && !others && Separately().IsMatch(question));
        if (!(patient || others || why) || lines.Select(Packager).Distinct().ToList() is not [{ } system])
        {
            return null;
        }

        var center = system == AscSystem.Setting;
        var into = result.Lines.Where(l => l.Estimates.Any(e => e.PaymentSystem == system && e.Amounts.GetValueOrDefault("allowed")?.Value is { } allowed && Number(allowed) > 0)).Select(l => l.Id).ToList();
        var (ids, plural) = (ClaimAmounts.Lines([.. lines.Select(l => l.Id)]), lines.Count > 1);
        var (them, facility) = (plural ? "them" : "it", center ? "surgical center" : "hospital");
        var payment = into.Count switch
        {
            0 => null,
            1 => $"Medicare's payment to the {facility} for line {into[0]}",
            _ => $"Medicare's payment to the {facility} for the other services on this claim",
        };
        var because = payment is null
            ? $"{ClaimAmounts.Capital(ids)} {(plural ? "show" : "shows")} $0.00 because Medicare never pays the {facility} for {them} alone: the payment for the service {(plural ? "they go" : "it goes")} with includes {them}, and no such service on this claim is paid."
            : $"{ClaimAmounts.Capital(ids)} {(plural ? "show" : "shows")} $0.00 because {payment} already includes {them}.";
        List<WrittenSentence> says = why || patient ? [new(because, center ? CenterPackaging : Packaging)] : [];
        if (patient || !others)
        {
            says.Add(center
                ? new($"The surgical center cannot bill the patient for {them}: it must accept Medicare's payment as payment in full.", CenterInFull)
                : new($"The hospital cannot bill the patient for {them}, and an Advance Beneficiary Notice does not change that.", NoCharge));
        }

        if (others || !patient)
        {
            var no = says.Count == 0 && YesOrNo().IsMatch(question) ? "No. " : "";
            says.Add(center
                ? new($"{no}{(says.Count > 0 ? "" : $"{ClaimAmounts.Capital(payment ?? "Medicare's payment to the surgical center for the procedure")} covers {ids}. ")}The doctor can bill only for their own professional service.", CenterInFull)
                : new($"{no}For items given to a hospital outpatient during the visit, Medicare pays only the hospital{(says.Count > 0 ? "" : $", and {payment ?? "its payment for the service they go with"} already includes {ids}")}. The doctor can bill only for their own professional service.", OnlyHospital));
        }

        return Written(says, null);
    }

    // The payment system whose payment for other services covers the line, where nobody else is paid for it.
    private static string? Packager(LineBodyResult line)
    {
        var packaged = line.Estimates.Where(e => e is { Payee: "facility", PaymentSystem: "opps" or AscSystem.Setting }
            && Denials.Of(e) is null && e.Amounts.GetValueOrDefault("allowed") is { Value: null }
            && e.Amounts.GetValueOrDefault("patientResponsibility")?.Value is { } patient && Number(patient) == 0).ToList();
        return packaged.Count > 0 && line.Estimates.All(e => e.Amounts.GetValueOrDefault("allowed")?.Value is null) ? packaged[0].PaymentSystem : null;
    }

    // When the supplier of a DMEPOS item must have its written order: before delivery for those on CMS's list, and otherwise
    // before the claim.
    private static AnswerResponse? WrittenOrder(string question, List<LineBodyResult> lines)
    {
        if (!Order().IsMatch(question) || !Needed().IsMatch(question) || OfTheOrderItself().IsMatch(question) || lines.Exists(l => l.Estimates.Count == 0))
        {
            return null;
        }

        if (lines.TrueForAll(l => l.Estimates.All(e => e.PaymentSystem != "dmepos")))
        {
            // Asked of a hospital's item, a model answered with the rule for DMEPOS.
            return !SaysWritten().IsMatch(question) ? null : Written(
            [
                new($"The written order Medicare requires for DMEPOS does not apply to {ClaimAmounts.Lines([.. lines.Select(l => l.Id)])}: Medicare does not pay {(lines.Count == 1 ? "it" : "them")} as DMEPOS here.", Orders),
                new("Other services can need an order of their own. Most diagnostic tests, for example, must be ordered by the practitioner treating the patient.", TestOrders),
            ], null);
        }

        if (lines.Exists(l => l.Estimates.Any(e => e.PaymentSystem != "dmepos")))
        {
            return null;
        }

        // The line's own fact is what is read from the list, so a date the list does not reach is answered with the rule.
        var list = GeneralAnswers.OrdersBeforeDelivery;
        var delivery = Delivery().IsMatch(question);
        WrittenSentence always = new("Medicare pays for DMEPOS only with a written order (a prescription) from the treating practitioner.", Orders);
        if (lines.Exists(l => l.Estimates.Any(e => e.Facts.DateOfService < list.Effective)))
        {
            return Written([
                always,
                new("For most items, the supplier must have it before it sends the claim. For power mobility devices and the other items on CMS's list for orders before delivery, it must have it before delivery.", OrdersFirst),
            ], null);
        }

        var first = lines.Where(l => list.Codes.Contains(l.Input.Code.Trim().ToUpperInvariant())).Select(l => l.Id).ToList();
        var later = lines.Select(l => l.Id).Except(first, StringComparer.Ordinal).ToList();
        var since = list.Effective.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        var says = new List<WrittenSentence>();
        if (first.Count > 0)
        {
            says.Add(new($"{(delivery && later.Count == 0 && YesOrNo().IsMatch(question) ? "Yes. " : "")}{ClaimAmounts.Capital(ClaimAmounts.Lines(first))} {(first.Count == 1 ? "is" : "are")} on CMS's list of items that need a written order before delivery, in effect since {since}. Items on it also need a face-to-face visit in the 6 months before the order.", OrdersFirst));
        }

        if (later.Count > 0)
        {
            says.Add(new($"{(delivery && first.Count == 0 && YesOrNo().IsMatch(question) ? "No. " : "")}{ClaimAmounts.Capital(ClaimAmounts.Lines(later))} {(later.Count == 1 ? "is" : "are")} not on CMS's list of items that need a written order before delivery, in effect since {since}.", OrderList));
            says.Add(new($"The supplier must still have the written order before it sends the claim{(first.Count == 0 ? "" : $" for {ClaimAmounts.Lines(later)}")}.", Orders));
        }

        return Written(delivery ? [.. says, always] : [always, .. says], null);
    }

    /// <param name="question">A question whose second part, if any, is not answered here.</param>
    private static AnswerResponse Written(IReadOnlyList<WrittenSentence> says, string? question) =>
        GeneralAnswers.Of(question is not null && Questions.AsksMore(question) ? [.. says, new("Ask the rest of the question on its own.", [])] : says);

    private static decimal Number(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string Dollars(string value) => ClaimAmounts.Dollars(Number(value));

    [GeneratedRegex(@"\$\s?([0-9][0-9,]*(?:\.[0-9]{1,2})?)")]
    private static partial Regex Amount();

    [GeneratedRegex(@"\b(?:allow(?:ed|s)?|amount|cost|estimated?|paid|pay(?:ment|s)?|price[ds]?|rate|reimburse\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OfEstimate();

    [GeneratedRegex(@"\bcharg(?:e[ds]?|ing)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SaysCharge();

    [GeneratedRegex(@"\b(?:DMEPOS|prescriptions?|WOPD|written)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SaysWritten();

    [GeneratedRegex(@"\b(?:below|less|lower|under)\b[^.?!]*\bfee\s+schedule\b", RegexOptions.IgnoreCase)]
    private static partial Regex Less();

    [GeneratedRegex(@"\b(?:paid|pay(?:ment|s)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Pays();

    [GeneratedRegex(@"\ballow(?:ed|s)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Allows();

    [GeneratedRegex(@"^\W*why\b", RegexOptions.IgnoreCase)]
    private static partial Regex Why();

    [GeneratedRegex(@"\$\s?0(?:\.00?)?(?![.,]?[0-9])|\bzero\b", RegexOptions.IgnoreCase)]
    private static partial Regex Zero();

    // "Why is line 2 not paid?", "Why is there no payment for line 2?"
    [GeneratedRegex(@"\b(?:bundled|packaged|unpaid)\b|\b(?:not|n['’]t)\s+(?:\w+\s+){0,2}(?:paid|pay|priced|reimbursed?)\b|\bno\s+(?:\w+\s+)?(?:amount|payment|price|reimbursement)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Unpaid();

    [GeneratedRegex(@"\b(?:bill(?:ed|ing|s)?|charged?|charg(?:es|ing)|collect(?:ed|s)?|owes?|pays?|paid|responsible|liable)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Bills();

    [GeneratedRegex(@"\b(?:beneficiary|patient)s?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Patient();

    [GeneratedRegex(@"\b(?:separate(?:ly)?|on\s+its\s+own)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Separately();

    // Someone other than the facility billing Medicare, or being paid by it.
    [GeneratedRegex(@"\b(?:clinicians?|doctors?|pharmac(?:y|ies)|physicians?|practitioners?|practices?|surgeons?|suppliers?)\b[^.?!]*\b(?:bill(?:ed|s)?|charge[ds]?|claim|paid|pay(?:ment|s)?|report(?:ed|s)?|submit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OthersBill();

    // What the packaging of an item does not answer.
    [GeneratedRegex(@"\b(?:appeal\w*|authoriz\w+|cover(?:age|ed|s)|diagnos\w+|document\w*|how\s+(?:much|often)|instead|modifiers?|necessary|necessity|next|other\s+(?:insur\w+|payer)|place\s+of\s+service|revenue|secondary|units?|wrong|years?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OfAnotherMatter();

    [GeneratedRegex(@"(?:^|[,;]\s*(?:and\s+)?|\band\s+)\W*(?:are|can|could|did|do|does|is|may|must|should|will)\b", RegexOptions.IgnoreCase)]
    private static partial Regex YesOrNo();

    [GeneratedRegex(@"(?<!\bin\s)\border(?:s|ed)?\b(?!\s+(?:of|to)\b)|\bprescri(?:bed|ptions?)\b|\bWOPD\b", RegexOptions.IgnoreCase)]
    private static partial Regex Order();

    [GeneratedRegex(@"\b(?:after|before|ha(?:s|ve)\s+to|must|necessary|need(?:ed|s)?|prior|requires?|required|when|without)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Needed();

    [GeneratedRegex(@"\b(?:deliver(?:ed|ing|s|y)?|dispens\w+|ship(?:ped|ping|s)?|WOPD)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Delivery();

    // What an order says, who signs it and how long it lasts are other rules; so are prior authorization and replacement.
    [GeneratedRegex(@"\b(?:authoriz\w+|contain\w*|dates?|dated|diagnos\w+|electronic\w*|elements?|expir\w*|how\s+(?:long|many|often)|includ\w+|modifiers?|new\s+(?:order|prescription)|renew\w*|replac\w+|say|sign\w*(?!\s+(?:(?:an?|the)\s+)?(?:written\s+)?(?:order|prescription)\b[^.?!]*\b(?:deliver|ship))|telehealth|verbal|who|whose)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OfTheOrderItself();
}
