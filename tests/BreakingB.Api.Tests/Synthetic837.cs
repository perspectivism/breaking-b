using System.Globalization;
using System.Text;

namespace BreakingB.Api.Tests;

/// <summary>The delimiters a file's interchange header (ISA) sets, and what follows each segment.</summary>
public sealed record Delimiters(char Element = '*', char Component = ':', char Repetition = '^', char Terminator = '~', string LineBreak = "");

/// <summary>
/// SYNTHETIC 837P and 837I files (EDI-05, EDI-11), built here from scratch from the rules docs/bulk-and-edi.md cites; nothing
/// is copied from a guide, vendor or example file. Names are obviously fictional, member IDs start with TEST, the
/// provider number fails its check digit, and every service line is HCPCS Level II. Segments are written with * and
/// : and translated to the delimiters asked for.
/// </summary>
public static class Synthetic837
{
    public const string Implementation = "005010X222A1";

    /// <summary>The 837I implementation Medicare takes (S9 Table 3).</summary>
    public const string Institutional = "005010X223A2";

    /// <summary>A billing provider ZIP code, made up, in the test world's state.</summary>
    public static readonly string BillingZip = TestWorld.Zip;

    /// <summary>Made-up ZIP codes for a claim's service facility and pickup point, and for a line's own.</summary>
    public static readonly string FacilityZip = 21.ToString("D5", CultureInfo.InvariantCulture);

    /// <inheritdoc cref="FacilityZip"/>
    public static readonly string LineFacilityZip = 22.ToString("D5", CultureInfo.InvariantCulture);

    /// <inheritdoc cref="FacilityZip"/>
    public static readonly string PickupZip = TestWorld.PickupZip;

    /// <inheritdoc cref="FacilityZip"/>
    public static readonly string LinePickupZip = 32.ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>A ten-digit provider number whose last digit is deliberately not its check digit, so it is no one's.</summary>
    public static readonly string FakeNpi = TestWorld.GeneralNpi;

    /// <summary>The provider levels before the first claim: submitter, billing provider with its address, subscriber in state XX.</summary>
    public static IEnumerable<string> Parties(string billingZip = "", string subscriberState = TestWorld.State, string? patientZip = null) =>
    [
        "BHT*0019*00*TEST0001*20261210*1200*CH",
        "NM1*41*2*SYNTHETIC SUBMITTER*****46*TEST01",
        "HL*1**20*1",
        $"NM1*85*2*SYNTHETIC TEST CLINIC*****XX*{FakeNpi}",
        "N3*1 SYNTHETIC WAY",
        $"N4*TESTTOWN*{TestWorld.State}*{(billingZip.Length == 0 ? BillingZip : billingZip)}",
        "HL*2*1*22*0",
        "SBR*P*18*******MB",
        "NM1*IL*1*TESTPATIENT*ALPHA****MI*TEST0000001",
        "N3*2 SYNTHETIC WAY",
        $"N4*TESTTOWN*{subscriberState}*{patientZip ?? BillingZip}",
    ];

    /// <summary>A subscriber level for the claims after it: a made-up patient living at the ZIP code given, which may be empty.</summary>
    public static IEnumerable<string> Subscriber(int level, string state, string zip) =>
    [
        $"HL*{level}*1*22*0",
        "SBR*P*18*******MB",
        $"NM1*IL*1*TESTPATIENT*LEVEL{level}****MI*TEST{level:D7}",
        "N3*2 SYNTHETIC WAY",
        $"N4*TESTTOWN*{state}*{zip}",
    ];

    /// <summary>
    /// Medicare Beneficiary Identifiers in the format CMS's companion guide gives (S1 Table 16), so claims can be linked
    /// (EDI-14): the first is the example CMS publishes, the others are made up to the format. None is anyone's in these
    /// tests.
    /// </summary>
    public static readonly string[] Beneficiaries = ["1EG4TE5MK73", "2EG4TE5MK73", "3EG4TE5MK73"];

    /// <summary>A subscriber level with a beneficiary identifier and a birth date (CCYYMMDD), living at the test world's ZIP code.</summary>
    public static IEnumerable<string> Member(int level, string beneficiary, string birthDate) =>
    [
        $"HL*{level}*1*22*0",
        "SBR*P*18*******MB",
        $"NM1*IL*1*TESTPATIENT*LEVEL{level}****MI*{beneficiary}",
        "N3*2 SYNTHETIC WAY",
        $"N4*TESTTOWN*{TestWorld.State}*{BillingZip}",
        $"DMG*D8*{birthDate}*U",
    ];

    /// <summary>An address loop after CLM: its entity code (77 service facility, PW pickup point, 45 drop-off point) and ZIP code.</summary>
    public static IEnumerable<string> Address(string entity, string zip) =>
    [
        $"NM1*{entity}*2*SYNTHETIC PLACE",
        "N3*3 SYNTHETIC WAY",
        $"N4*TESTTOWN*{TestWorld.State}*{zip}",
    ];

    /// <summary>
    /// A rendering provider with a taxonomy code (S11 edits 2310B.PRV and 2420A.PRV): before a claim's first line for the
    /// claim, after a line for that line.
    /// </summary>
    public static IEnumerable<string> Rendering(string taxonomy, string qualifier = "PE") =>
    [
        "NM1*82*1*SYNTHETIC*RENDERER",
        $"PRV*{qualifier}*PXC*{taxonomy}",
    ];

    /// <summary>A claim's CLM segment, with a control number, the facility code in CLM05-1 and the claim frequency in CLM05-3.</summary>
    public static string Claim(string controlNumber, string placeOfService = "11", string frequency = "1") => $"CLM*{controlNumber}*30***{placeOfService}:B:{frequency}*Y*A*Y*Y";

    /// <summary>One service line: its counter, its service and its date.</summary>
    public static IEnumerable<string> Line(int number, string code, string units = "3", string charge = "45", string modifiers = "", string date = "20260801", string unitBasis = "UN", string place = "") =>
    [
        $"LX*{number}",
        $"SV1*HC:{code}{(modifiers.Length == 0 ? string.Empty : ":" + modifiers)}*{charge}*{unitBasis}*{units}*{place}**1",
        $"DTP*472*D8*{date}",
    ];

    /// <summary>
    /// An 837I claim's CLM segment: a control number, and the type of bill's facility type and classification in CLM05-1
    /// with its frequency, 1 unless given, in CLM05-3 (S14 form locator 4; S15; S16).
    /// </summary>
    public static string InstitutionalClaim(string controlNumber, string typeOfBill = "13", string frequency = "1") => $"CLM*{controlNumber}*100***{typeOfBill}:A:{frequency}**A*Y*Y";

    /// <summary>
    /// One 837I service line: its counter, its revenue code, qualifier, code and modifiers, charge, unit basis and units
    /// (S9 Table 23; S15; S16), and its date.
    /// </summary>
    public static IEnumerable<string> OutpatientLine(
        int number, string code, string units = "1", string charge = "100", string modifiers = "", string date = "20260801", string unitBasis = "UN",
        string revenue = "0510", string qualifier = "HC", string dates = "D8") =>
    [
        $"LX*{number}",
        $"SV2*{revenue}*{qualifier}:{code}{(modifiers.Length == 0 ? string.Empty : ":" + modifiers)}*{charge}*{unitBasis}*{units}",
        $"DTP*472*{dates}*{date}",
    ];

    /// <summary>The parties and one 837I outpatient claim of one clinic visit.</summary>
    public static IEnumerable<string> OneVisitClaim() => [.. Parties(), InstitutionalClaim("TESTCLAIM1"), .. OutpatientLine(1, TestWorld.Visit)];

    /// <summary>The parties and one claim of one drug line.</summary>
    public static IEnumerable<string> OneDrugClaim() => [.. Parties(), Claim("TESTCLAIM1"), .. Line(1, TestWorld.Drug)];

    /// <summary>A whole file: the envelopes around the segments, with counts and control numbers that match.</summary>
    public static string File(IEnumerable<string> body, Delimiters? delimiters = null, string transaction = "0001", string version = Implementation)
    {
        var d = delimiters ?? new Delimiters();
        var segments = new List<string> { $"ST*837*{transaction}*{version}" };
        segments.AddRange(body);
        segments.Add($"SE*{segments.Count + 1}*{transaction}");
        return Envelope([$"GS*HC*TESTSENDER*TESTRECEIVER*20261210*1200*1*X*{version}", .. segments, "GE*1*1"], d);
    }

    /// <summary>
    /// A large file, written as it is read so it is never held in memory whole: claims of drug lines, each segment
    /// with its terminator, for measuring the reader at the upload limits (EDI-10).
    /// </summary>
    public static IEnumerable<string> Large(int claims, int linesPerClaim)
    {
        var d = new Delimiters();
        yield return Header(d) + d.Terminator;
        yield return "GS*HC*TESTSENDER*TESTRECEIVER*20261210*1200*1*X*" + Implementation + d.Terminator;
        yield return "ST*837*0001*" + Implementation + d.Terminator;
        var count = 1;
        foreach (var segment in Parties())
        {
            count++;
            yield return segment + d.Terminator;
        }

        for (var claim = 1; claim <= claims; claim++)
        {
            count++;
            yield return Claim("TEST" + claim.ToString("D8", CultureInfo.InvariantCulture)) + d.Terminator;
            for (var line = 1; line <= linesPerClaim; line++)
            {
                foreach (var segment in Line(line, TestWorld.Drug))
                {
                    count++;
                    yield return segment + d.Terminator;
                }
            }
        }

        yield return $"SE*{count + 1}*0001{d.Terminator}";
        yield return "GE*1*1" + d.Terminator;
        yield return "IEA*1*000000001" + d.Terminator;
    }

    /// <summary>The interchange around whatever segments are given, unchecked, for malformed files.</summary>
    public static string Envelope(IEnumerable<string> segments, Delimiters? delimiters = null)
    {
        var d = delimiters ?? new Delimiters();
        var text = new StringBuilder();
        text.Append(Header(d)).Append(d.Terminator).Append(d.LineBreak);
        foreach (var segment in segments.Append("IEA*1*000000001"))
        {
            text.Append(Translate(segment, d)).Append(d.Terminator).Append(d.LineBreak);
        }

        return text.ToString();
    }

    /// <summary>The interchange header: sixteen elements at their fixed sizes (S3, S4).</summary>
    public static string Header(Delimiters d)
    {
        string[] elements =
        [
            "ISA", "00", new(' ', 10), "00", new(' ', 10), "ZZ", "TESTSENDER".PadRight(15), "ZZ", "TESTRECEIVER".PadRight(15),
            "261210", "1200", d.Repetition.ToString(), "005" + "01", "000000001", "0", "T", d.Component.ToString(),
        ];
        return string.Join(d.Element, elements);
    }

    private static string Translate(string segment, Delimiters d) =>
        segment.Replace('*', '\u0001').Replace(':', '\u0002').Replace('\u0001', d.Element).Replace('\u0002', d.Component);

}
