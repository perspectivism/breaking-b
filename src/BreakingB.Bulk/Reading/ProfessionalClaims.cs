using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Reading;

/// <summary>
/// Reads the pricing inputs of 837 professional claims (EDI-01) and of 837 institutional outpatient claims, types of bill
/// 13x and 85x (EDI-02), with EDI-06, EDI-07 and EDI-12, and skips every other segment. Each segment, element and qualifier
/// value used here is listed with its public source in docs/bulk-and-edi.md (EDI-04, EDI-13); S1 to S16 name those
/// sources.
/// </summary>
public static partial class ProfessionalClaims
{
    /// <summary>The professional implementation this reader supports (S1 Table 4, GS08).</summary>
    public const string Implementation = "005010X222A1";

    /// <summary>The institutional implementation this reader supports (S9 Table 3, GS08).</summary>
    public const string Institutional = "005010X223A2";

    /// <summary>
    /// The type of bill's facility type and bill classification, as CLM05-1 holds them (S14 form locator 4; S15; S16):
    /// a hospital (1), outpatient (3).
    /// </summary>
    public const string OutpatientHospital = "13";

    /// <summary>The claim filing indicators of Original Medicare: Part A, whose contractors also take hospital outpatient claims, and Part B.</summary>
    internal static readonly IReadOnlySet<string> OriginalMedicare = new HashSet<string>(StringComparer.Ordinal) { "MA", "MB" };

    /// <summary>A special facility (8), critical access hospital (5) (S8 chapter 4, section 250.2; S14 form locator 4).</summary>
    public const string CriticalAccessHospital = "85";

    /// <summary>
    /// What the revenue codes of a clinician's service start with on a critical access hospital's claim: "096X, 097X, or
    /// 098X" (chapter 4, section 250.2). Its other lines are the hospital's own services, paid at cost unless the equipment fee schedule pays for them.
    /// </summary>
    private static bool IsClinicians(string revenueCode) => revenueCode.StartsWith("096", StringComparison.Ordinal)
        || revenueCode.StartsWith("097", StringComparison.Ordinal) || revenueCode.StartsWith("098", StringComparison.Ordinal);

    /// <summary>
    /// Reads the file and yields each claim as soon as it ends, so no more than one claim is held. Envelope problems
    /// throw <see cref="UploadRejectedException"/>; a claim with an unusable value is yielded as skipped. Claim files sent
    /// one after another are read as one upload, so one 835 can answer them all (RCN-01): each interchange has its own
    /// envelope, claims are numbered through all of them, and a problem names its file from the second on.
    /// </summary>
    public static async IAsyncEnumerable<ReadItem> ReadAsync(TextReader reader, UploadLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var x12 = await X12Segments.OpenAsync(reader, limits, cancellationToken);
        await using var items = ReadAsync(x12, limits, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            try
            {
                if (!await items.MoveNextAsync())
                {
                    yield break;
                }
            }
            catch (UploadRejectedException e) when (x12.File > 1 && !e.Together)
            {
                throw new UploadRejectedException($"File {x12.File}: {e.Message}");
            }

            yield return items.Current;
        }
    }

    private static async IAsyncEnumerable<ReadItem> ReadAsync(X12Segments x12, UploadLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        X12Envelope Envelope() => new(x12.Header, "837", [Implementation, Institutional], Unsupported, "The transaction is not an 837 claim.", oneGroup: true);
        var envelope = Envelope();
        string? kind = null;
        var claim = 0;
        var before = 0;
        var file = 1;
        string? residenceState = null;
        string? patientZip = null;
        string? billingZip = null;
        string? entity = null;
        ClaimDraft? draft = null;

        // Who the claims are for and from, held only in memory (EDI-14, BULK-05).
        string? patient = null;
        string? birthDate = null;
        string? provider = null;

        // Who pays the claims that follow, and in which turn, as the subscriber's level says (S1 Table 14).
        string? payer = null;
        string? turn = null;

        // Whether the claims that follow are for a patient who is not the subscriber, which Medicare's never are (S1 Table 6).
        var dependent = false;

        while (await x12.NextAsync(cancellationToken) is { } segment)
        {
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
                    if (segment.Id == "GS" && (kind ??= envelope.Implementation) != envelope.Implementation)
                    {
                        throw new UploadRejectedException("Professional (837P) and institutional (837I) claims cannot go in one job. Add each kind on its own.");
                    }

                    if (envelope.Ended && await x12.NextInterchangeAsync(cancellationToken))
                    {
                        // Another interchange: nothing said in the one before holds for it. In another file, its claims are
                        // counted from 1 again.
                        envelope = Envelope();
                        (file, before) = x12.File == file ? (file, before) : (x12.File, claim);
                        (residenceState, patientZip, billingZip, entity, patient, birthDate, provider, payer, turn, dependent) = (null, null, null, null, null, null, null, null, null, false);
                    }

                    break;
                case "HL":
                    // A new level: the claims that follow belong to it (EDI-12). A patient's level (HL03 23) is under its
                    // subscriber's, whose insurer pays its claims.
                    if (draft is not null)
                    {
                        yield return draft.Finish(limits);
                        draft = null;
                    }

                    residenceState = null;
                    patientZip = null;
                    patient = null;
                    birthDate = null;
                    entity = null;
                    dependent = segment[3] == "23";
                    if (!dependent)
                    {
                        payer = null;
                        turn = null;
                    }

                    break;
                case "SBR" when draft is null:
                    // The subscriber's own: one inside a claim is another insurer's (2320).
                    (turn, payer) = (segment[1], segment[9]);
                    break;
                case "NM1":
                    entity = segment[1];
                    if (entity == "85")
                    {
                        // A new billing provider: the last one's address and identifier never stand in for its own. Its
                        // National Provider Identifier, ten digits, is NM109 with qualifier XX (S13 item 33A; S2 Figure 3).
                        billingZip = null;
                        provider = segment[8] == "XX" && segment[9].Length == 10 && segment[9].All(char.IsAsciiDigit) ? segment[9] : null;
                    }
                    else if (entity == "IL" && draft is null)
                    {
                        // The subscriber's Medicare Beneficiary Identifier: NM109 with qualifier MI, in the format S1
                        // Table 16 gives. Anything else links nothing.
                        patient = segment[8] == "MI" && Beneficiary().IsMatch(segment[9]) ? segment[9] : null;
                    }

                    break;
                case "DMG" when entity == "IL" && draft is null:
                    // The subscriber's birth date, DMG02 as CCYYMMDD after D8 (S1 Table 17; S2 Figure 3; S13 item 11A).
                    birthDate = segment[1] == "D8" && segment[2].Length == 8 && segment[2].All(char.IsAsciiDigit) ? segment[2] : null;
                    break;
                case "N4" when entity == "IL" && draft is null:
                    // The subscriber's state and ZIP code, where the patient lives (S2 section 6, Table 3 and Table 9;
                    // S6 section 10 and section 160.1).
                    residenceState = segment[2];
                    patientZip = PostalCode(segment[3]);
                    break;
                case "N4" when entity == "85" && draft is null:
                    // The billing provider's postal code (S1 Table 12; S2 Figure 3).
                    billingZip = PostalCode(segment[3]);
                    break;
                case "N4" when draft is not null:
                    // An address in the claim: of the service facility (NM101 77) or the ambulance pickup point
                    // (NM101 PW), for the claim before its first line and for the line after it (S11). Others are skipped.
                    draft.Address(entity, segment);
                    break;
                case "CLM":
                    if (draft is not null)
                    {
                        yield return draft.Finish(limits);
                    }

                    if (++claim > limits.MostClaims)
                    {
                        throw new UploadRejectedException(file > 1 ? $"The files together have more than {limits.MostClaims} claims." : $"The file has more than {limits.MostClaims} claims.") { Together = file > 1 };
                    }

                    draft = new ClaimDraft(claim, file > 1 ? $"file {file}, claim {claim - before}" : $"claim {claim}", segment, residenceState, patientZip, billingZip, new ClaimParties(patient, birthDate, provider), envelope.Implementation == Institutional, file, payer, turn, dependent);
                    entity = null;
                    break;
                case "LX":
                    draft?.StartLine(segment);
                    entity = null;
                    break;
                case "SV1":
                    draft?.Service(segment);
                    break;
                case "SV2":
                    draft?.InstitutionalService(segment);
                    break;
                case "DTP":
                    draft?.Date(segment);
                    break;
                case "PRV" when draft is not null && entity == "82":
                    // The rendering provider's taxonomy, for the claim (2310B) or a line (2420A) (S11; S13 item 24J).
                    draft.Taxonomy(segment);
                    break;
            }
        }

        if (draft is not null || !envelope.Ended)
        {
            throw new UploadRejectedException("The file is cut off: it ends before its interchange trailer (IEA). Export or download it again, then add the whole file.");
        }
    }

    /// <summary>Why a file of another implementation is refused (EDI-07).</summary>
    private static string Unsupported(string version) => version switch
    {
        "005010X221A1" => "This is an 835 remittance file: attach it to the job of the 837 file it answers.",
        _ => $"This EDI file holds no claims Breaking B can read. Add the 837 file itself, not a report or acknowledgment about it: professional ({Implementation}) or institutional ({ProfessionalClaims.Institutional}).",
    };

    /// <summary>One claim while its segments are read.</summary>
    private sealed class ClaimDraft
    {
        private readonly List<LineDraft> _lines = [];
        private readonly int number;
        private readonly string place;
        private readonly Segment clm;
        private readonly string? residenceState;
        private readonly string? patientZip;
        private readonly string? billingZip;
        private readonly ClaimParties parties;
        private readonly bool institutional;
        private readonly int file;
        private readonly bool secondary;
        private string? _skip;
        private bool _otherInsurer;
        private bool _serviceGiven;
        private string? _serviceZip;
        private string? _pickupZip;
        private string? _taxonomy;

        public ClaimDraft(int number, string place, Segment clm, string? residenceState, string? patientZip, string? billingZip, ClaimParties parties, bool institutional, int file, string? payer, string? turn, bool dependent)
        {
            (this.number, this.place, this.clm, this.residenceState, this.patientZip, this.billingZip, this.parties, this.institutional, this.file) =
                (number, place, clm, residenceState, patientZip, billingZip, parties, institutional, file);

            // A practice's export and a clearinghouse's file hold every insurer's claims. The claim filing indicator of
            // Medicare Part B is MB and of Part A MA; only Original Medicare's prices are known here (S1 Table 14; S19,
            // CLP06). A claim that gives none is read as Medicare's.
            if (!string.IsNullOrEmpty(payer) && !OriginalMedicare.Contains(payer))
            {
                _otherInsurer = true;
                Skip("The claim is for another insurer, not Original Medicare (claim filing indicator, SBR09), so Breaking B has no prices for it. A Medicare Advantage plan pays by its own contract.");
            }
            else if (dependent)
            {
                // For Medicare the subscriber is always the patient, so a file of its claims has no patient level (S1 Table 6).
                _otherInsurer = string.IsNullOrEmpty(payer);
                Skip(_otherInsurer
                    ? "The claim is for a dependent of the person insured (patient level, 2000C). Medicare has no dependents, so it is for another insurer and Breaking B has no prices for it."
                    : "The claim says Medicare pays it, yet names a patient who is not the person insured (patient level, 2000C). For Medicare they are always the same person. Give the patient at the subscriber level (2000B).");
            }

            secondary = turn is "S" or "T";

            // The type of bill is CLM05-1, its facility type and bill classification, with the frequency in CLM05-3 (S15;
            // S16; S14 form locator 4). Only a hospital outpatient bill, 13x, and a critical access hospital's, 85x, are
            // priced (EDI-02), and only an original claim of any kind (FrequencyProblem).
            if (institutional && clm.Part(5, 1) is not (OutpatientHospital or CriticalAccessHospital))
            {
                Skip(clm.Part(5, 1).Length == 2 && clm.Part(5, 1).All(char.IsAsciiDigit)
                    ? "The claim's type of bill is not 13x, a hospital outpatient bill, or 85x, a critical access hospital's. Breaking B prices only those institutional claims; inpatient and other institutional bills cannot be priced yet."
                    : "The claim has a malformed or missing type of bill.");
            }

            var frequency = FrequencyProblem(clm.Part(5, 3), institutional);
            if (frequency is not null)
            {
                Skip(frequency);
            }
        }

        /// <summary>
        /// CLM05-3, the claim frequency code, says whether a claim is new or changes one sent before: 7 replaces an
        /// earlier claim, 8 cancels one, and 0 is a bill for services Medicare does not cover (S8 section 60.1.3, and the
        /// consistency edits for institutional claims under section 80.3.2). Only original claims are priced, so a
        /// corrected claim is never counted twice and a cancelled one never counted at all (EDI-07). An 837P claim must be
        /// 1 (S2 Table 18). An institutional bill is 1, or 2, 3 or 4 for the first, a continuing or the last of a series of
        /// bills for one stay or course of treatment (S8 section 50.2.3, and those edits). The edits say 3 and 4 are not
        /// valid on prospective payment system bills; Breaking B does not check that (open item 101).
        /// </summary>
        private static string? FrequencyProblem(string frequency, bool institutional) => (frequency, institutional) switch
        {
            ("1", _) or ("2" or "3" or "4", true) => null,
            ("7", _) => "The claim replaces an earlier claim (claim frequency code 7). Only original claims are priced, so that a corrected claim is not counted twice. To price it, send it as an original claim (code 1).",
            ("8", _) => "The claim cancels an earlier claim (claim frequency code 8), so there is nothing to price.",
            ("0", true) => "The claim is a no-payment bill (claim frequency code 0), for services Medicare does not cover, so there is nothing to price.",
            (_, true) => "The claim's frequency code is missing or not one Breaking B prices. Only an original bill (code 1) or one bill of a series (2, 3 or 4) is priced.",
            _ => "The claim's frequency code is missing or not one Breaking B prices. Only original claims (code 1) are priced.",
        };

        private string ServiceName => institutional ? "institutional service (SV2)" : "professional service (SV1)";

        /// <summary>
        /// An address after CLM: before the first line it is the claim's (2310C, 2310E), after it the line's (2420C,
        /// 2420G). Its ZIP code must be valid (S11), so a claim whose service facility or pickup ZIP code is unusable is
        /// skipped rather than priced somewhere else.
        /// </summary>
        public void Address(string? entity, Segment n4)
        {
            // An 837I names a service facility for the claim only (2310E, S9 Table 18), and no pickup point.
            if (entity is not ("77" or "PW") || (institutional && (entity != "77" || _lines.Count > 0)))
            {
                return;
            }

            var zip = PostalCode(n4[3]);
            if (zip is null)
            {
                Skip(entity == "77" ? "A service facility address has no usable ZIP code." : "An ambulance pickup address has no usable ZIP code.");
                return;
            }

            if (_lines.Count == 0 && entity == "77")
            {
                (_serviceGiven, _serviceZip) = (true, zip);
            }
            else if (_lines.Count == 0)
            {
                _pickupZip = zip;
            }
            else if (entity == "77")
            {
                _lines[^1].ServiceZip = zip;
            }
            else
            {
                _lines[^1].PickupZip = zip;
            }
        }

        private string Position => $"{place}, segment {clm.Number}";

        public void StartLine(Segment lx)
        {
            if (_lines.Count > 0 && _lines[^1].Fields is null)
            {
                Skip($"Service line {_lines.Count} has no {ServiceName}.");
            }

            _lines.Add(new LineDraft(lx.Number));
        }

        public void Service(Segment sv1)
        {
            if (institutional)
            {
                Skip("An institutional claim has a professional service (SV1).");
                return;
            }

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

            var code = sv1.Part(1, 2).ToUpperInvariant();
            var modifiers = Enumerable.Range(3, 4).Select(p => sv1.Part(1, p).ToUpperInvariant()).ToList();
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

            // SV103 says whether SV104 counts units (UN) or anesthesia minutes (MJ): MJ on a line with an anesthesia
            // modifier, "Otherwise, must be UN" (S1 Table 35). Whether the code is paid that way is checked with the
            // catalogs (JobLines).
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

            var minutes = sv1[3] == "MJ";

            // "For mileage HCPCS billed on the ASC X12 837 professional transaction ... contractors shall automatically
            // default to “0.1” units when the total mileage units are missing" (Claims Processing Manual, chapter 15,
            // 30.1.2).
            if (units is null && !minutes && AmbulanceSystem.IsMileage(code))
            {
                units = "0.1";
            }

            // A place of service is given for each service (S12 item 24B), in SV105 for the line or CLM05-1 for the
            // claim (S11, S13): the line's, else the claim's.
            var place = sv1[5].Length > 0 ? sv1[5] : clm.Part(5, 1);
            line.Fields = new LineFields
            {
                Code = code,
                Modifiers = modifiers,
                Units = units,
                CountsMinutes = minutes,
                Charge = charge,
                PlaceOfService = place.Length == 0 ? null : place,
            };
        }

        /// <summary>An 837I service line (S9 Table 23; S15; S16).</summary>
        public void InstitutionalService(Segment sv2)
        {
            if (!institutional)
            {
                Skip("A professional claim has an institutional service (SV2).");
                return;
            }

            if (_lines.Count == 0 || _lines[^1].Fields is not null)
            {
                Skip("An institutional service (SV2) does not follow a line counter (LX).");
                return;
            }

            var line = _lines[^1];

            // SV201 is the revenue code, four digits (S14 form locator 42; S16). It is checked, not kept: only on a critical
            // access hospital's claim does it decide a price, by saying whose service the line is.
            if (sv2[1].Length != 4 || !sv2[1].All(char.IsAsciiDigit))
            {
                Skip($"Service line {_lines.Count} has a malformed or missing revenue code.");
                return;
            }

            var criticalAccess = clm.Part(5, 1) == CriticalAccessHospital;
            var setting = criticalAccess ? CriticalAccess.Setting : OppsSystem.Setting;

            // A revenue code without a HCPCS code is an uncoded line, whose cost CMS packages into the claim's separately
            // paid services (S17 sections 10.7.1 and 61.1). It is read, not kept, and changes no estimate.
            if (sv2[2].Length == 0)
            {
                line.Uncoded = true;
                line.Fields = new LineFields { Code = string.Empty, Setting = setting };
                return;
            }

            // SV202 holds the qualifier, HC for a HCPCS code or HP for a HIPPS rate code, the code, and up to four
            // modifiers in their positions (S9 Table 23; S14 form locator 44; S16).
            if (sv2.Part(2, 1) is not ("HC" or "HP"))
            {
                Skip($"Service line {_lines.Count} gives neither a HCPCS code nor a HIPPS rate code.");
                return;
            }

            var code = sv2.Part(2, 2).ToUpperInvariant();
            var modifiers = Enumerable.Range(3, 4).Select(p => sv2.Part(2, p).ToUpperInvariant()).ToList();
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

            // SV203 is the line charge, more than 0 with at most two decimal places (S9 Table 23; S16); a zero charge is
            // read anyway so its review flags it, and a line without one is priced (CHG-02).
            var charge = sv2[3].Length == 0 ? null : sv2[3];
            if (charge is not null && !InputShapes.Money.Matches(charge))
            {
                Skip($"Service line {_lines.Count} has a malformed charge.");
                return;
            }

            // SV204 counts units (UN) or days (DA) (S15); SV205 is the count, more than 0, at most 999,999.9, with at most
            // one decimal place (S9 Table 23; S16).
            var units = sv2[5].Length == 0 ? null : sv2[5];
            if (units is not null && (!decimal.TryParse(units, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var count)
                || count is <= 0 or > 999_999.9m || decimal.Round(count, 1) != count))
            {
                Skip($"Service line {_lines.Count} has a malformed unit count.");
                return;
            }

            if (sv2[4] is not ("UN" or "DA" or ""))
            {
                Skip($"Service line {_lines.Count} counts its units in a way the sources do not describe.");
                return;
            }

            line.Days = sv2[4] == "DA";
            line.Hipps = sv2.Part(2, 1) == "HP";
            line.Fields = new LineFields
            {
                Code = code,
                Modifiers = modifiers,
                Units = units,
                Charge = charge,
                Setting = setting,
                PaidAtCost = criticalAccess && !IsClinicians(sv2[1]) ? true : null,
            };
        }

        /// <summary>
        /// The rendering provider's taxonomy code: PRV01 PE, PRV02 PXC, PRV03 the code, up to 50 characters (S11 edits
        /// 2310B.PRV and 2420A.PRV), before the first line for the claim and after a line for that line. Only an 837P
        /// names a rendering provider; any other PRV is not read.
        /// </summary>
        public void Taxonomy(Segment prv)
        {
            if (institutional || prv[1] != "PE" || prv[2] != "PXC" || prv[3].Length is 0 or > 50)
            {
                return;
            }

            if (_lines.Count == 0)
            {
                _taxonomy = prv[3];
            }
            else
            {
                _lines[^1].Taxonomy = prv[3];
            }
        }

        public void Date(Segment dtp)
        {
            // The line's date of service: DTP with qualifier 472 in the line's loop (S1 Table 40; S2 Figure 3).
            if (_lines.Count == 0 || _lines[^1].Fields is null || dtp[1] != "472")
            {
                return;
            }

            // D8 is one date, CCYYMMDD; RD8 a range, CCYYMMDD-CCYYMMDD, whose first date is not after the second (S11).
            // A range is priced on its first date, the line's date of service for Medicare (S8 section 70.1; S6
            // section 210), with the units counting the services in it (S12 item 24A). An outpatient bill has one date
            // for each line (S14 form locator 45), so an 837I line takes no range.
            var line = _lines[^1];
            if (institutional && dtp[2] != "D8")
            {
                Skip($"Service line {_lines.Count} has a date range; an outpatient bill gives one date of service for each line.");
                return;
            }

            var dates = dtp[2] switch
            {
                "D8" => [dtp[3]],
                "RD8" => dtp[3].Split('-'),
                _ => [],
            };
            var days = dates.Select(d => DateOnly.TryParseExact(d, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null).ToList();
            if (days.Count != (dtp[2] == "RD8" ? 2 : 1) || days.Any(d => d is null) || days[0] > days[^1])
            {
                Skip($"Service line {_lines.Count} has a malformed date of service.");
                return;
            }

            line.Day = days[0];
            line.Covers = days[^1]!.Value.DayNumber - days[0]!.Value.DayNumber + 1;
        }

        public ReadItem Finish(UploadLimits limits)
        {
            var coded = _lines.Count(l => !l.Uncoded);
            if (_skip is null && coded == 0)
            {
                Skip(_lines.Count == 0 ? "The claim has no service lines." : "The claim has no service line with a HCPCS code.");
            }

            if (_skip is null && coded > limits.MostLinesPerClaim)
            {
                Skip($"The claim has more than {limits.MostLinesPerClaim} service lines, the most Breaking B prices together.");
            }

            foreach (var (line, i) in _lines.Select((l, i) => (l, i + 1)))
            {
                if (_skip is null && line.Fields is null)
                {
                    Skip($"Service line {i} has no {ServiceName}.");
                }
                else if (_skip is null && line.Day is null && !line.Uncoded)
                {
                    Skip($"Service line {i} has no date of service.");
                }
            }

            var controlNumber = clm[1].Length == 0 ? null : clm[1][..Math.Min(clm[1].Length, 38)];
            if (_skip is { } why)
            {
                return new SkippedClaim(number, Position, why) { Institutional = institutional, ControlNumber = controlNumber, File = file, OtherInsurer = _otherInsurer };
            }

            // The service facility address is sent where the service was performed somewhere other than the billing
            // provider's address (S7), so without one the billing provider's ZIP code is where it was performed
            // (ADR 0027). Which ZIP code prices each line is decided once its payment system is known (JobLines).
            var places = new ClaimPlaces(
                residenceState is { } state && InputShapes.State.Matches(state) ? InputShapes.State.Normalize(state) : null,
                patientZip,
                _serviceGiven ? _serviceZip : billingZip,
                !_serviceGiven,
                _pickupZip);
            // An uncoded line is left out; the others keep their place in the file as their number.
            return new ReadClaim(number, Position, controlNumber, [.. _lines.Select((l, i) => (Line: l, Number: i + 1)).Where(l => !l.Line.Uncoded).Select(l => l.Line.Read(l.Number, _taxonomy)).Select(l => secondary ? l with { Fields = l.Fields with { MedicareSecondary = true } } : l)], places, parties)
            {
                Institutional = institutional,
                File = file,
            };
        }

        private void Skip(string reason) => _skip ??= reason;
    }

    /// <summary>
    /// A Medicare Beneficiary Identifier: 11 positions, C A AN N A AN N A A N N, where C is 1 to 9, A a letter other than
    /// S, L, O, I, B and Z, N a digit, and AN either (S1 Table 16).
    /// </summary>
    [GeneratedRegex("^[1-9][AC-HJKMNP-RT-Y][AC-HJKMNP-RT-Y0-9][0-9][AC-HJKMNP-RT-Y][AC-HJKMNP-RT-Y0-9][0-9][AC-HJKMNP-RT-Y]{2}[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Beneficiary();

    /// <summary>A five- or nine-digit postal code; 9998 stands for a +4 not known, so the five digits are kept (S1 Table 12).</summary>
    private static string? PostalCode(string text) => CsvClaims.Zip(text) is { } zip && zip.Length == 9 && zip.EndsWith("9998", StringComparison.Ordinal) ? zip[..5] : CsvClaims.Zip(text);

    private sealed class LineDraft(long segment)
    {
        public long Segment => segment;

        public LineFields? Fields { get; set; }

        public DateOnly? Day { get; set; }

        /// <summary>The days the line's dates cover.</summary>
        public int? Covers { get; set; }

        /// <summary>An 837I line that counts days (S15).</summary>
        public bool Days { get; set; }

        /// <summary>An 837I line with a revenue code and no HCPCS code, whose cost the OPPS packages; never kept.</summary>
        public bool Uncoded { get; set; }

        /// <summary>An 837I line with a HIPPS rate code (S9 Table 23), which no payment system here prices.</summary>
        public bool Hipps { get; set; }

        /// <summary>The line's own service facility ZIP code (2420C).</summary>
        public string? ServiceZip { get; set; }

        /// <summary>The line's own ambulance pickup ZIP code (2420G).</summary>
        public string? PickupZip { get; set; }

        /// <summary>The line's own rendering provider's taxonomy (2420A).</summary>
        public string? Taxonomy { get; set; }

        /// <param name="claimTaxonomy">The claim's rendering provider's taxonomy (2310B), for a line that names none of its own.</param>
        public ReadLine Read(int number, string? claimTaxonomy)
        {
            var fields = Fields! with { DateOfService = Day, Days = Fields!.Setting is null ? Covers : null, Setting = Fields!.Setting ?? PlacesOfService.Setting(Fields.PlaceOfService, Day, Fields.Modifiers) };
            var flag = Hipps ? new LineFlag(ReasonCodes.NotImplementedInRelease, "The line gives a HIPPS rate code, which this version does not price.")
                : Days ? new LineFlag(ReasonCodes.NotImplementedInRelease, "The line counts days, which this version does not price on an outpatient bill.")
                : null;
            var places = ServiceZip is null && PickupZip is null ? null : new LinePlaces(ServiceZip, PickupZip);
            return new ReadLine(number, Days ? fields with { Units = null } : fields, flag, places) { Taxonomy = Taxonomy ?? claimTaxonomy };
        }
    }
}
