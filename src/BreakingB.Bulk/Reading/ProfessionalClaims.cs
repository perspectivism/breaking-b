using System.Globalization;
using System.Runtime.CompilerServices;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Reading;

/// <summary>
/// Reads the pricing inputs of 837 professional claims (EDI-01, EDI-06, EDI-07, EDI-12) and skips every other
/// segment. Each segment, element and qualifier value used here is listed with its public source in
/// docs/bulk-and-edi.md (EDI-04, EDI-13); S1 to S6 name those sources.
/// </summary>
public static class ProfessionalClaims
{
    /// <summary>The implementation this reader supports (S1 Table 4, GS08).</summary>
    public const string Implementation = "005010X222A1";

    /// <summary>
    /// Reads the file and yields each claim as soon as it ends, so no more than one claim is held. Envelope problems
    /// throw <see cref="UploadRejectedException"/>; a claim with an unusable value is yielded as skipped.
    /// </summary>
    public static async IAsyncEnumerable<ReadItem> ReadAsync(TextReader reader, UploadLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var x12 = await X12Segments.OpenAsync(reader, limits, cancellationToken);
        var envelope = new Envelope(x12.Header);
        var claim = 0;
        string? residenceState = null;
        string? billingZip = null;
        string? entity = null;
        ClaimDraft? draft = null;

        while (await x12.NextAsync(cancellationToken) is { } segment)
        {
            if (envelope.Ended)
            {
                throw new UploadRejectedException($"Segment {segment.Number} follows the interchange trailer (IEA); a file holds one interchange.");
            }

            envelope.Count(segment);
            if (segment.Id is not ("ST" or "SE" or "GS" or "GE" or "IEA"))
            {
                envelope.RequireTransaction(segment);
            }

            switch (segment.Id)
            {
                case "ST" or "SE" or "GS" or "GE" or "IEA":
                    if (draft is not null && segment.Id is "SE")
                    {
                        yield return draft.Finish(limits);
                        draft = null;
                    }

                    if (draft is not null)
                    {
                        throw new UploadRejectedException($"Segment {segment.Number} ends a transaction inside a claim.");
                    }

                    envelope.Check(segment);
                    break;
                case "HL":
                    // A new level: the claims that follow belong to it (EDI-12). The patient's level is never sent to
                    // Medicare, so the subscriber's state is the patient's (S1 Table 6).
                    if (draft is not null)
                    {
                        yield return draft.Finish(limits);
                        draft = null;
                    }

                    residenceState = null;
                    entity = null;
                    break;
                case "NM1":
                    entity = segment[1];
                    if (entity == "85")
                    {
                        // A new billing provider: the last one's address never stands in for its own.
                        billingZip = null;
                    }

                    break;
                case "N4" when entity == "IL" && draft is null:
                    // The subscriber's state (S2 section 6, Table 3 and Table 9; S6 section 10 and section 160.1).
                    residenceState = segment[2];
                    break;
                case "N4" when entity == "85" && draft is null:
                    // The billing provider's postal code (S1 Table 12; S2 Figure 3).
                    billingZip = PostalCode(segment[3]);
                    break;
                case "N4" when draft is not null:
                    // Another address in the claim, which may be where the service was performed. The sources read do
                    // not say how to tell that loop apart, so the claim's lines take no ZIP code from the file (S7).
                    draft.OtherAddress = true;
                    break;
                case "CLM":
                    if (draft is not null)
                    {
                        yield return draft.Finish(limits);
                    }

                    if (++claim > limits.MostClaims)
                    {
                        throw new UploadRejectedException($"The file has more than {limits.MostClaims} claims.");
                    }

                    draft = new ClaimDraft(claim, segment, residenceState, billingZip);
                    entity = null;
                    break;
                case "LX":
                    draft?.StartLine(segment);
                    entity = null;
                    break;
                case "SV1":
                    draft?.Service(segment);
                    break;
                case "DTP":
                    draft?.Date(segment);
                    break;
            }
        }

        if (draft is not null || !envelope.Ended)
        {
            throw new UploadRejectedException("The file ends before its interchange trailer (IEA).");
        }
    }

    /// <summary>The envelope checks of EDI-07 level 1 (S1 sections 6 and 7.2; S3).</summary>
    private sealed class Envelope(Segment header)
    {
        private readonly HashSet<string> _transactionNumbers = [];
        private string? _group;
        private string? _version;
        private int _groups;
        private int _transactions;
        private string? _transaction;
        private long _segmentsInTransaction;

        public bool Ended { get; private set; }

        public void Count(Segment segment)
        {
            if (_transaction is not null)
            {
                _segmentsInTransaction++;
            }
        }

        public void RequireTransaction(Segment segment)
        {
            if (_transaction is null)
            {
                throw new UploadRejectedException($"Segment {segment.Number} is outside a transaction (ST to SE).");
            }
        }

        public void Check(Segment segment)
        {
            switch (segment.Id)
            {
                case "GS":
                    if (_group is not null || _groups > 0)
                    {
                        throw new UploadRejectedException("The file has more than one functional group (GS); Medicare takes one per interchange.");
                    }

                    if (segment[8] != Implementation)
                    {
                        throw new UploadRejectedException(Unsupported(segment[8]));
                    }

                    _group = segment[6];
                    _version = segment[8];
                    _groups++;
                    break;
                case "ST":
                    if (_group is null || _transaction is not null)
                    {
                        throw new UploadRejectedException($"Segment {segment.Number} starts a transaction (ST) outside a functional group or inside another transaction.");
                    }

                    if (segment[1] != "837")
                    {
                        throw new UploadRejectedException("The transaction is not an 837 claim.");
                    }

                    if (segment[3] != _version)
                    {
                        throw new UploadRejectedException("The transaction header (ST) and its functional group header (GS) name different implementations.");
                    }

                    if (segment[2].Length is < 4 or > 9 || !_transactionNumbers.Add(segment[2]))
                    {
                        throw new UploadRejectedException("A transaction control number (ST02) is missing, of the wrong length or used twice.");
                    }

                    _transaction = segment[2];
                    _segmentsInTransaction = 1;
                    _transactions++;
                    break;
                case "SE":
                    if (_transaction is null || segment[2] != _transaction)
                    {
                        throw new UploadRejectedException("A transaction trailer (SE) does not match its header (ST).");
                    }

                    if (!long.TryParse(segment[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count != _segmentsInTransaction)
                    {
                        throw new UploadRejectedException("A transaction trailer (SE) does not count the transaction's segments.");
                    }

                    _transaction = null;
                    break;
                case "GE":
                    if (_group is null || _transaction is not null || segment[2] != _group || segment[1] != _transactions.ToString(CultureInfo.InvariantCulture))
                    {
                        throw new UploadRejectedException("The functional group trailer (GE) does not match its header (GS) or its number of transactions.");
                    }

                    _group = null;
                    break;
                case "IEA":
                    if (_group is not null || segment[2] != header[13] || segment[1] != _groups.ToString(CultureInfo.InvariantCulture))
                    {
                        throw new UploadRejectedException("The interchange trailer (IEA) does not match its header (ISA) or its number of functional groups.");
                    }

                    if (_groups == 0)
                    {
                        throw new UploadRejectedException("The interchange holds no functional group.");
                    }

                    Ended = true;
                    break;
            }
        }

        private static string Unsupported(string version) => version switch
        {
            "005010X223A2" => "This is an 837 institutional file. Breaking B reads 837 professional files; institutional claims arrive in release R3.",
            "005010X221A1" => "This is an 835 remittance file. Breaking B reads 835 files from release R4, with an 837.",
            _ => $"The file is not an 837 professional file of implementation {Implementation}.",
        };
    }

    /// <summary>One claim while its segments are read.</summary>
    private sealed class ClaimDraft(int number, Segment clm, string? residenceState, string? billingZip)
    {
        /// <summary>Whether the claim holds an address after its CLM segment.</summary>
        public bool OtherAddress { get; set; }

        private readonly List<LineDraft> _lines = [];
        private string? _skip;

        private string Position => $"claim {number}, segment {clm.Number}";

        public void StartLine(Segment lx)
        {
            if (_lines.Count > 0 && _lines[^1].Fields is null)
            {
                Skip($"Service line {_lines.Count} has no professional service (SV1).");
            }

            _lines.Add(new LineDraft(lx.Number));
        }

        public void Service(Segment sv1)
        {
            if (_lines.Count == 0 || _lines[^1].Fields is not null)
            {
                Skip("A professional service (SV1) does not follow a line counter (LX).");
                return;
            }

            var line = _lines[^1];

            // SV101 holds the qualifier, the code and up to four modifiers in their positions (S1 Table 35; S2 Figure 3).
            if (sv1.Part(1, 1) != "HC")
            {
                Skip($"Service line {_lines.Count} does not give a HCPCS code (its qualifier is not HC).");
                return;
            }

            var code = sv1.Part(1, 2);
            var modifiers = Enumerable.Range(3, 4).Select(p => sv1.Part(1, p)).ToList();
            while (modifiers.Count > 0 && modifiers[^1].Length == 0)
            {
                modifiers.RemoveAt(modifiers.Count - 1);
            }

            if (code.Length != 5 || !code.All(char.IsAsciiLetterOrDigit))
            {
                Skip($"Service line {_lines.Count} has a malformed procedure code.");
                return;
            }

            if (modifiers.Any(m => m.Length != 2 || !m.All(char.IsAsciiLetterOrDigit)))
            {
                Skip($"Service line {_lines.Count} has a malformed or missing modifier before a later one.");
                return;
            }

            // SV102 is the line charge, with at most two decimal places and at most 99,999.99 (S1 Table 35, section 7.2).
            // S1 requires more than 0; a zero charge is read anyway so its review flags it (CHG-02), and a line without
            // one is priced (CHG-02).
            var charge = sv1[2].Length == 0 ? null : sv1[2];
            if (charge is not null && (!InputShapes.Money.Matches(charge) || decimal.Parse(charge, CultureInfo.InvariantCulture) > 99_999.99m))
            {
                Skip($"Service line {_lines.Count} has a malformed charge.");
                return;
            }

            // SV103 says whether SV104 counts units (UN) or anesthesia minutes (MJ) (S1 Table 35).
            var units = sv1[4].Length == 0 ? null : sv1[4];
            if (units is not null && (!decimal.TryParse(units, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var count) || count is <= 0 or > 9_999.9m))
            {
                Skip($"Service line {_lines.Count} has a malformed unit count.");
                return;
            }

            if (sv1[3] is not ("UN" or "MJ" or ""))
            {
                Skip($"Service line {_lines.Count} counts its units in a way the sources do not describe.");
                return;
            }

            line.Minutes = sv1[3] == "MJ";

            // SV105 is the line's place of service (S1 Table 21 keys a claim rule on its values). Without one, the
            // claim's facility code is shown (CLM05-1; only an example in S2 Figure 3 places it, open items).
            var place = sv1[5].Length > 0 ? sv1[5] : clm.Part(5, 1);

            // Which place wins when the two differ is in no source read, so a line whose places differ, or either is
            // the patient's home, never takes the billing provider's ZIP code (EDI-12).
            line.PlacesAgree = (sv1[5].Length == 0 || sv1[5] == clm.Part(5, 1)) && place != "12" && clm.Part(5, 1) != "12";
            line.Fields = new LineFields
            {
                Code = code,
                Modifiers = modifiers,
                Units = units,
                Charge = charge,
                PlaceOfService = place.Length == 0 ? null : place,
            };
        }

        public void Date(Segment dtp)
        {
            // The line's date of service: DTP with qualifier 472 in the line's loop (S1 Table 40; S2 Figure 3).
            if (_lines.Count == 0 || _lines[^1].Fields is null || dtp[1] != "472")
            {
                return;
            }

            var line = _lines[^1];
            if (dtp[2] == "D8" && DateOnly.TryParseExact(dtp[3], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                line.Day = day;
            }
            else if (dtp[2] == "D8")
            {
                Skip($"Service line {_lines.Count} has a malformed date of service.");
            }
            else
            {
                // A range's format is in no source read (docs/bulk-and-edi.md, open items): the user enters the date.
                line.Range = true;
            }
        }

        public ReadItem Finish(UploadLimits limits)
        {
            if (_skip is null && _lines.Count == 0)
            {
                Skip("The claim has no service lines.");
            }

            if (_skip is null && _lines.Count > limits.MostLinesPerClaim)
            {
                Skip($"The claim has more than {limits.MostLinesPerClaim} service lines, the most Breaking B prices together.");
            }

            foreach (var (line, i) in _lines.Select((l, i) => (l, i + 1)))
            {
                if (_skip is null && line.Fields is null)
                {
                    Skip($"Service line {i} has no professional service (SV1).");
                }
                else if (_skip is null && line.Day is null && !line.Range)
                {
                    Skip($"Service line {i} has no date of service.");
                }
            }

            if (_skip is { } why)
            {
                return new SkippedClaim(number, Position, why);
            }

            var controlNumber = clm[1].Length == 0 ? null : clm[1][..Math.Min(clm[1].Length, 38)];
            // The service facility is sent only where the service was performed somewhere other than the billing
            // provider's address (S7), so without one the billing provider's ZIP code prices the line; never for a
            // service in the patient's home (place of service 12), nor where the claim's and line's places differ.
            return new ReadClaim(
                number,
                Position,
                controlNumber,
                [.. _lines.Select((l, i) => l.Read(i + 1)).Select(l => OtherAddress || !_lines[l.Number - 1].PlacesAgree ? l : l with { Fields = l.Fields with { Zip = billingZip } })],
                residenceState is { } state && InputShapes.State.Matches(state) ? InputShapes.State.Normalize(state) : null,
                Professional: true);
        }

        private void Skip(string reason) => _skip ??= reason;
    }

    /// <summary>A five- or nine-digit postal code; 9998 stands for a +4 not known, so the five digits are kept (S1 Table 12).</summary>
    private static string? PostalCode(string text) => CsvClaims.Zip(text) is { } zip && zip.Length == 9 && zip.EndsWith("9998", StringComparison.Ordinal) ? zip[..5] : CsvClaims.Zip(text);

    private sealed class LineDraft(long segment)
    {
        public long Segment => segment;

        public LineFields? Fields { get; set; }

        public DateOnly? Day { get; set; }

        public bool Range { get; set; }

        public bool Minutes { get; set; }

        /// <summary>Whether the line's and the claim's places of service agree, and neither is the patient's home.</summary>
        public bool PlacesAgree { get; set; }

        public ReadLine Read(int number)
        {
            var fields = Fields! with { DateOfService = Day };
            var flag = Range ? new LineFlag(ReasonCodes.MissingInput, "The date of service is a range, which Breaking B does not read. Enter the date of service.")
                : Minutes ? new LineFlag(ReasonCodes.NotImplementedInRelease, "The line counts anesthesia minutes, which this version does not price.")
                : null;
            return new ReadLine(number, Minutes ? fields with { Units = null } : fields, flag);
        }
    }
}
