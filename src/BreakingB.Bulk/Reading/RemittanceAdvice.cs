using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BreakingB.Bulk.Reading;

/// <summary>An adjustment as the remittance reports it: group code, reason code, amount and quantity (RCN-03).</summary>
public sealed record RemittanceAdjustment(string Group, string Reason, decimal Amount, decimal? Quantity);

/// <summary>
/// A remittance service line, with only the fields reconciliation uses (RCN-04, ADR 0009): what was paid for, what was
/// submitted when Medicare changed it, the amounts, the dates and the adjustment and remark codes.
/// </summary>
public sealed record RemittanceLine
{
    /// <summary>Its place in the remittance claim, from 1.</summary>
    public required int Number { get; init; }

    /// <summary>HC (HCPCS), HP (HIPPS), N4 (national drug code) or NU (revenue code), as reported.</summary>
    public required string Qualifier { get; init; }

    /// <summary>The code Medicare adjudicated.</summary>
    public required string Code { get; init; }

    public IReadOnlyList<string> Modifiers { get; init; } = [];

    public required decimal Charge { get; init; }

    /// <summary>What Medicare paid the provider for the line.</summary>
    public required decimal Payment { get; init; }

    public decimal? UnitsPaid { get; init; }

    /// <summary>The qualifier, code and modifiers submitted, reported only when Medicare changed them.</summary>
    public string? OriginalQualifier { get; init; }

    public string? OriginalCode { get; init; }

    public IReadOnlyList<string>? OriginalModifiers { get; init; }

    /// <summary>The units submitted, reported only when Medicare paid a different number.</summary>
    public decimal? OriginalUnits { get; init; }

    /// <summary>The date of service, or the first day of a service period.</summary>
    public DateOnly? From { get; init; }

    /// <summary>The last day of a service period; the same as <see cref="From"/> for one date.</summary>
    public DateOnly? Through { get; init; }

    /// <summary>The Medicare allowed amount, when reported.</summary>
    public decimal? Allowed { get; init; }

    public IReadOnlyList<RemittanceAdjustment> Adjustments { get; init; } = [];

    public IReadOnlyList<string> Remarks { get; init; } = [];

    /// <summary>The qualifier, code and modifiers as the claim gave them: the original ones when reported, else the adjudicated ones.</summary>
    [JsonIgnore]
    public (string Qualifier, string Code, IReadOnlyList<string> Modifiers) Submitted =>
        OriginalCode is { } code ? (OriginalQualifier!, code, OriginalModifiers ?? []) : (Qualifier, Code, Modifiers);
}

/// <summary>Something read from an 835 file, in file order.</summary>
public abstract record RemittanceItem;

/// <summary>
/// A remittance claim. Its control number is the patient control number the 837 claim gave, used only to match it, and
/// treated as PHI (BULK-05).
/// </summary>
public sealed record RemittanceClaim(
    int Claim,
    string Position,
    string ControlNumber,
    string Status,
    decimal Charge,
    decimal Payment,
    decimal? PatientResponsibility,
    IReadOnlyList<RemittanceAdjustment> Adjustments,
    IReadOnlyList<string> Remarks,
    IReadOnlyList<RemittanceLine> Lines) : RemittanceItem
{
    /// <summary>The claim status code of a payment taken back: "reversal of previous payment" (S28). Its amounts are negative.</summary>
    public const string Reversal = "22";

    /// <summary>The day of the check or transfer the claim is in, which orders a payment, its reversal and its correction; null when the file gives none.</summary>
    public DateOnly? Paid { get; init; }

    /// <summary>The claim filing indicator, CLP06 (S19: MA or MB for Medicare); null when the file gives none.</summary>
    public string? Payer { get; init; }

    /// <summary>Whether the file says another payer than Original Medicare paid the claim: its prices are not known here.</summary>
    [JsonIgnore]
    public bool AnotherPayer => Payer is { } payer && !ProfessionalClaims.OriginalMedicare.Contains(payer);

    /// <summary>
    /// Whether Medicare denied the claim as a whole: it has no service lines, and its own adjustments, the provider's to
    /// write off or the patient's to pay and none of them the deductible or coinsurance, take the whole charge. The reader
    /// keeps a claim without lines only then.
    /// </summary>
    [JsonIgnore]
    public bool DeniedWhole => Lines.Count == 0;
}

/// <summary>
/// A remittance claim that cannot be used: its position and why, with no value from it in either (EDI-07).
/// </summary>
public sealed record RemittanceSkipped(int Claim, string Position, string Reason) : RemittanceItem
{
    /// <summary>
    /// Its control number, where that could be read, so the claim it answers says so (RCN-02). Stored apart, as every
    /// claim's is, and treated as PHI (BULK-05).
    /// </summary>
    [JsonIgnore]
    public string? ControlNumber { get; init; }
}

/// <summary>
/// One transaction's total payment and provider-level adjustments, which are shown apart and never allocated to claims
/// (RCN-02). The provider's identifier and each adjustment's reference are not kept.
/// </summary>
public sealed record RemittancePayment(int Transaction, decimal TotalPayment, IReadOnlyList<ProviderAdjustment> ProviderAdjustments) : RemittanceItem;

/// <summary>A provider-level adjustment: the fiscal period date, the reason code and the amount, as reported.</summary>
public sealed record ProviderAdjustment(DateOnly FiscalPeriod, string Reason, decimal Amount);

/// <summary>
/// Reads the fields payment reconciliation uses from an 835 remittance file (RCN-01, RCN-04), with the same envelope
/// checks, limits and streaming as the 837 reader, and skips every other segment. Each segment, element and qualifier
/// value used here is listed with its public CMS source in docs/bulk-and-edi.md (EDI-04, EDI-13); S18 to S24 name them.
/// </summary>
public static partial class RemittanceAdvice
{
    /// <summary>The 835 implementation CMS's companion guide names for Medicare (S18, GS08).</summary>
    public const string Implementation = "005010X221A1";

    /// <summary>
    /// The most lines a remittance claim may hold: no claim it answers has more, since an 837I claim has at most 449
    /// (S9 Table 23) and an 837P claim at most 50 (S1).
    /// </summary>
    public const int MostLinesPerClaim = 449;

    /// <summary>The most provider-level adjustments one file may hold, a design value.</summary>
    public const int MostProviderAdjustments = 10_000;

    /// <summary>
    /// The most transactions, each a payment, one file may hold, a design value: their payments are kept together for
    /// the file, so a file of nothing else cannot fill memory or one stored value (EDI-10).
    /// </summary>
    public const int MostTransactions = 10_000;

    /// <summary>
    /// The most adjustments and remark codes one claim may hold, its lines' included, a design value: a claim with more
    /// is skipped, so one claim cannot fill memory (EDI-10).
    /// </summary>
    public const int MostEntriesPerClaim = 10_000;

    /// <summary>The claim status codes CMS's 835 layout lists for Medicare (S19, CLP02); shown as reported, and only a reversal is interpreted.</summary>
    private static readonly HashSet<string> Statuses = ["1", "2", "3", "4", "19", "20", "21", "22", "23"];

    /// <summary>The code qualifiers that apply to Medicare (S18, SVC01-1 and SVC06-1).</summary>
    private static readonly HashSet<string> Qualifiers = ["HC", "HP", "N4", "NU"];

    /// <summary>
    /// Reads the file and yields each claim as soon as it ends, so no more than one claim is held. Envelope problems
    /// throw <see cref="UploadRejectedException"/>; a claim with an unusable value is yielded as skipped.
    /// </summary>
    public static async IAsyncEnumerable<RemittanceItem> ReadAsync(TextReader reader, UploadLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var x12 = await X12Segments.OpenAsync(reader, limits, cancellationToken, oneFile: true);
        X12Envelope Envelope() => new(x12.Header, "835", [Implementation], Unsupported, "The transaction is not an 835 remittance.", oneGroup: false);
        var envelope = Envelope();
        var claim = 0;
        var transaction = 0;
        var adjustments = 0;
        ClaimDraft? draft = null;
        decimal? total = null;
        DateOnly? paid = null;
        List<ProviderAdjustment> provider = [];

        while (await x12.NextAsync(cancellationToken) is { } segment)
        {
            envelope.Count(segment);
            if (segment.Id is not ("ST" or "SE" or "GS" or "GE" or "IEA"))
            {
                envelope.RequireTransaction(segment);
            }

            // A claim ends at the next claim, header number, provider adjustment or transaction trailer (S19).
            if (draft is not null && segment.Id is "CLP" or "LX" or "PLB" or "SE")
            {
                yield return draft.Finish();
                draft = null;
            }

            switch (segment.Id)
            {
                case "ST" or "SE" or "GS" or "GE" or "IEA":
                    if (segment.Id is "SE")
                    {
                        // The transaction's total payment, BPR02, is required (S19).
                        yield return new RemittancePayment(
                            transaction, total ?? throw new UploadRejectedException($"Transaction {transaction} has no total payment amount (BPR02)."), provider);
                        total = null;
                        paid = null;
                        provider = [];
                    }

                    envelope.Check(segment);
                    if (segment.Id is "ST" && ++transaction > MostTransactions)
                    {
                        throw new UploadRejectedException($"The file has more than {MostTransactions} transactions (ST).");
                    }

                    // Clearinghouses put several payments in one file, each an interchange of its own, as the 837 reader
                    // takes them too.
                    if (envelope.Ended && await x12.NextInterchangeAsync(cancellationToken))
                    {
                        envelope = Envelope();
                    }

                    break;
                case "BPR":
                    // The total actual provider payment, and the check issue or transfer date (S19, BPR02 and BPR16).
                    total = Money(segment[2]);
                    paid = Day(segment[16], out var day) ? day : null;
                    break;
                case "CLP":
                    if (++claim > limits.MostClaims)
                    {
                        throw new UploadRejectedException($"The file has more than {limits.MostClaims} claims.");
                    }

                    draft = new ClaimDraft(claim, segment, paid);
                    break;
                case "MOA":
                    // Claim payment remark codes, MOA03 to MOA07 (S19; S20 section 60.3).
                    draft?.Remarks(segment);
                    break;
                case "CAS":
                    draft?.Adjustment(segment);
                    break;
                case "SVC":
                    draft?.Service(segment);
                    break;
                case "DTM":
                    draft?.Date(segment);
                    break;
                case "AMT":
                    draft?.Amount(segment);
                    break;
                case "LQ":
                    draft?.Remark(segment);
                    break;
                case "PLB":
                    // Provider-level adjustments: PLB02 the fiscal period date, then up to six pairs of PLB03 (its
                    // first component the reason code) and PLB04 the amount (S19; S21 section 40.5.2, Table 3).
                    // PLB01, the provider, and the second component of each identifier, which may hold a claim's or
                    // beneficiary's number, are never kept (S21).
                    foreach (var adjustment in ProviderAdjustments(segment))
                    {
                        if (++adjustments > MostProviderAdjustments)
                        {
                            throw new UploadRejectedException($"The file has more than {MostProviderAdjustments} provider-level adjustments.");
                        }

                        provider.Add(adjustment);
                    }

                    break;
            }
        }

        if (draft is not null || !envelope.Ended)
        {
            throw new UploadRejectedException("The file is cut off: it ends before its interchange trailer (IEA). Export or download it again, then add the whole file.");
        }
    }

    private static string Unsupported(string version) => version switch
    {
        ProfessionalClaims.Implementation or ProfessionalClaims.Institutional => "This is an 837 claim file: upload it as a job, then attach its 835 to the job.",
        _ => $"The file is not an 835 remittance of implementation {Implementation}.",
    };

    private static IEnumerable<ProviderAdjustment> ProviderAdjustments(Segment plb)
    {
        if (!Day(plb[2], out var period))
        {
            throw new UploadRejectedException($"Provider-level adjustment segment {plb.Number} has no fiscal period date as CCYYMMDD.");
        }

        for (var pair = 0; pair < 6; pair++)
        {
            var at = 3 + (2 * pair);
            if (plb[at].Length == 0)
            {
                yield break;
            }

            var reason = plb.Part(at, 1);
            if (!ReasonCode().IsMatch(reason) || reason.Length != 2 || Money(plb[at + 1]) is not { } amount)
            {
                throw new UploadRejectedException($"Provider-level adjustment segment {plb.Number} has an adjustment without a two-character reason code and an amount.");
            }

            yield return new ProviderAdjustment(period, reason, amount);
        }
    }

    /// <summary>
    /// An amount: an optional minus sign, digits and at most two decimal places, at most 18 characters (S19 data element
    /// type R). Null when it is not one.
    /// </summary>
    private static decimal? Money(string text) =>
        text.Length is > 0 and <= 18 && MoneyShape().IsMatch(text) && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>A count of units: digits with at most three decimal places, at most 15 characters (S19).</summary>
    private static decimal? Quantity(string text) =>
        text.Length is > 0 and <= 15 && QuantityShape().IsMatch(text) && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static bool Day(string text, out DateOnly day) =>
        DateOnly.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    [GeneratedRegex(@"^-?(\d+(\.\d{0,2})?|\.\d{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex MoneyShape();

    [GeneratedRegex(@"^-?(\d+(\.\d{0,3})?|\.\d{1,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex QuantityShape();

    /// <summary>An adjustment reason, remark or group code: one to five letters and digits.</summary>
    [GeneratedRegex("^[A-Z0-9]{1,5}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCode();

    /// <summary>A procedure code or modifier as reported: letters and digits.</summary>
    [GeneratedRegex("^[A-Z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeShape();

    /// <summary>One remittance claim while its segments are read.</summary>
    private sealed class ClaimDraft
    {
        private readonly int _number;
        private readonly Segment _clp;
        private readonly DateOnly? _paid;
        private readonly List<RemittanceAdjustment> _adjustments = [];
        private readonly List<string> _remarks = [];
        private readonly List<LineDraft> _lines = [];
        private int _entries;
        private string? _skip;

        public ClaimDraft(int number, Segment clp, DateOnly? paid)
        {
            _number = number;
            _clp = clp;
            _paid = paid;
            if (clp[1].Length is 0 or > 38)
            {
                Skip("The claim has no patient control number (CLP01) of at most 38 characters.");
            }
            else if (!Statuses.Contains(clp[2]))
            {
                Skip("The claim status code (CLP02) is not one CMS's 835 layout lists.");
            }
            else if (Money(clp[3]) is null || Money(clp[4]) is null || (clp[5].Length > 0 && Money(clp[5]) is null))
            {
                Skip("The claim's charge, payment or patient responsibility (CLP03 to CLP05) is not an amount.");
            }
        }

        private string Position => $"remittance claim {_number}, segment {_clp.Number}";

        private LineDraft? Line => _lines.Count == 0 ? null : _lines[^1];

        public void Remarks(Segment moa)
        {
            if (Line is not null)
            {
                return;
            }

            for (var at = 3; at <= 7; at++)
            {
                if (moa[at].Length > 0)
                {
                    Remark(moa[at]);
                }
            }
        }

        public void Adjustment(Segment cas)
        {
            // CAS01 the group code, then up to six adjustments of reason (CAS02), amount (CAS03) and quantity (CAS04),
            // for the claim before its first service line, for the line after it (S19; S21 section 40.5.2).
            var group = cas[1];
            if (!ReasonCode().IsMatch(group) || group.Length != 2)
            {
                Skip($"Adjustment segment {cas.Number} has no two-letter group code (CAS01).");
                return;
            }

            for (var i = 0; i < 6; i++)
            {
                var at = 2 + (3 * i);
                if (cas[at].Length == 0)
                {
                    if (i == 0)
                    {
                        Skip($"Adjustment segment {cas.Number} has no adjustment.");
                    }

                    return;
                }

                var amount = Money(cas[at + 1]);
                var quantity = cas[at + 2].Length == 0 ? null : Quantity(cas[at + 2]);
                if (!ReasonCode().IsMatch(cas[at]) || amount is null || (cas[at + 2].Length > 0 && quantity is null))
                {
                    Skip($"Adjustment segment {cas.Number} has an adjustment without a reason code and an amount.");
                    return;
                }

                if (Full())
                {
                    return;
                }

                (Line?.Adjustments ?? _adjustments).Add(new RemittanceAdjustment(group, cas[at], amount.Value, quantity));
            }
        }

        public void Service(Segment svc)
        {
            if (_lines.Count >= MostLinesPerClaim)
            {
                Skip($"The claim has more than {MostLinesPerClaim} service lines.");
                return;
            }

            var line = new LineDraft(_lines.Count + 1);
            _lines.Add(line);
            var adjudicated = Composite(svc, 1);
            var original = svc[6].Length == 0 ? null : Composite(svc, 6);
            var charge = Money(svc[2]);
            var payment = Money(svc[3]);
            var paid = svc[5].Length == 0 ? null : Quantity(svc[5]);
            var units = svc[7].Length == 0 ? null : Quantity(svc[7]);
            if (adjudicated is null || (svc[6].Length > 0 && original is null))
            {
                Skip($"Service line {line.Number} has no code qualifier HC, HP, N4 or NU with a code and two-character modifiers (SVC01, SVC06).");
            }
            else if (charge is null || payment is null)
            {
                Skip($"Service line {line.Number} has no charge or payment amount (SVC02, SVC03).");
            }
            else if ((svc[5].Length > 0 && paid is null) || (svc[7].Length > 0 && units is null))
            {
                Skip($"Service line {line.Number} has units that are not a number (SVC05, SVC07).");
            }
            else
            {
                line.Fields = new RemittanceLine
                {
                    Number = line.Number,
                    Qualifier = adjudicated.Value.Qualifier,
                    Code = adjudicated.Value.Code,
                    Modifiers = adjudicated.Value.Modifiers,
                    Charge = charge.Value,
                    Payment = payment.Value,
                    UnitsPaid = paid,
                    OriginalQualifier = original?.Qualifier,
                    OriginalCode = original?.Code,
                    OriginalModifiers = original?.Modifiers,
                    OriginalUnits = units,
                };
            }
        }

        public void Date(Segment dtm)
        {
            // A line's date of service (472), or the first (150) and last (151) days of its service period (S19; S21
            // section 50.4). Claim dates are not used.
            if (Line is not { } line)
            {
                return;
            }

            if (dtm[1] is not ("472" or "150" or "151"))
            {
                return;
            }

            if (!Day(dtm[2], out var day))
            {
                Skip($"Service line {line.Number} has a date (DTM02) that is not CCYYMMDD.");
                return;
            }

            switch (dtm[1])
            {
                case "472":
                    line.From = line.Through = day;
                    break;
                case "150":
                    line.From = day;
                    break;
                default:
                    line.Through = day;
                    break;
            }
        }

        public void Amount(Segment amt)
        {
            // The line's Medicare allowed amount, AMT01 B6 (S22 requirement 8297.1; S18). Other amounts are not used.
            if (Line is not { } line || amt[1] != "B6")
            {
                return;
            }

            if (Money(amt[2]) is not { } allowed)
            {
                Skip($"Service line {line.Number} has an allowed amount (AMT02) that is not an amount.");
                return;
            }

            line.Allowed = allowed;
        }

        public void Remark(Segment lq)
        {
            // A line's remark code, LQ01 HE (S18; S20 section 60.3).
            if (Line is not { } line || lq[1] != "HE")
            {
                return;
            }

            if (!ReasonCode().IsMatch(lq[2]))
            {
                Skip($"Service line {line.Number} has a remark code (LQ02) that is not one to five letters and digits.");
                return;
            }

            if (!Full())
            {
                line.Remarks.Add(lq[2]);
            }
        }

        public RemittanceItem Finish()
        {
            // A claim denied as a whole has no lines: its own adjustments take the whole charge.
            if (_skip is null && _lines.Count == 0 && !(Money(_clp[3]) is > 0 and { } charge && Money(_clp[4]) == 0 && _adjustments.Sum(a => a.Amount) == charge
                && _adjustments.All(a => a.Group is "CO" or "PR" && !(a.Group == "PR" && a.Reason is "1" or "2"))))
            {
                Skip("The claim has no service lines.");
            }

            foreach (var line in _lines)
            {
                if (_skip is null && line.From is { } from && line.Through is { } through && from > through)
                {
                    Skip($"Service line {line.Number}'s service period ends before it starts.");
                }
            }

            if (_skip is { } why)
            {
                return new RemittanceSkipped(_number, Position, why) { ControlNumber = _clp[1].Length is > 0 and <= 38 ? _clp[1] : null };
            }

            return new RemittanceClaim(
                _number,
                Position,
                _clp[1],
                _clp[2],
                Money(_clp[3])!.Value,
                Money(_clp[4])!.Value,
                _clp[5].Length == 0 ? null : Money(_clp[5]),
                _adjustments,
                _remarks,
                [.. _lines.Select(l => l.Read())])
            {
                Paid = _paid,
                Payer = _clp[6].Length == 0 ? null : _clp[6],
            };
        }

        private void Remark(string code)
        {
            if (!ReasonCode().IsMatch(code))
            {
                Skip("A claim remark code (MOA03 to MOA07) is not one to five letters and digits.");
                return;
            }

            if (!Full())
            {
                _remarks.Add(code);
            }
        }

        /// <summary>Counts one more adjustment or remark code; true, with the claim skipped, past <see cref="MostEntriesPerClaim"/>.</summary>
        private bool Full()
        {
            if (++_entries <= MostEntriesPerClaim)
            {
                return false;
            }

            Skip($"The claim has more than {MostEntriesPerClaim} adjustments and remark codes.");
            return true;
        }

        private void Skip(string reason) => _skip ??= reason;

        /// <summary>A procedure composite: its qualifier, code and up to four modifiers in their positions (S19; S18).</summary>
        private static (string Qualifier, string Code, IReadOnlyList<string> Modifiers)? Composite(Segment svc, int position)
        {
            var qualifier = svc.Part(position, 1);
            var code = svc.Part(position, 2);
            if (!Qualifiers.Contains(qualifier) || code.Length is 0 or > 48 || !CodeShape().IsMatch(code))
            {
                return null;
            }

            List<string> modifiers = [];
            for (var part = 3; part <= 6; part++)
            {
                var modifier = svc.Part(position, part);
                if (modifier.Length == 0)
                {
                    continue;
                }

                if (modifier.Length != 2 || !CodeShape().IsMatch(modifier))
                {
                    return null;
                }

                modifiers.Add(modifier);
            }

            return (qualifier, code, modifiers);
        }
    }

    private sealed class LineDraft(int number)
    {
        public int Number => number;

        public RemittanceLine? Fields { get; set; }

        public DateOnly? From { get; set; }

        public DateOnly? Through { get; set; }

        public decimal? Allowed { get; set; }

        public List<RemittanceAdjustment> Adjustments { get; } = [];

        public List<string> Remarks { get; } = [];

        public RemittanceLine Read() => Fields! with
        {
            From = From ?? Through,
            Through = Through ?? From,
            Allowed = Allowed,
            Adjustments = Adjustments,
            Remarks = Remarks,
        };
    }
}
