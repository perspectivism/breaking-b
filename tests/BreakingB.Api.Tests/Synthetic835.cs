using System.Globalization;

namespace BreakingB.Api.Tests;

/// <summary>An adjustment for a synthetic remittance line: group code, reason code and amount.</summary>
public sealed record Adjustment(string Group, string Reason, decimal Amount);

/// <summary>
/// SYNTHETIC 835 remittance files (EDI-05, EDI-11, RCN-04), built here from scratch from the rules docs/bulk-and-edi.md
/// cites; nothing is copied from a guide, vendor or example file. Names are obviously fictional, identifiers start with
/// TEST, and every service line is HCPCS Level II. Segments the reader does not use (TRN, N1, NM1, REF) are included to
/// show they are skipped.
/// </summary>
public static class Synthetic835
{
    public const string Implementation = "005010X221A1";

    /// <summary>A whole file: the envelopes around one transaction's payment, the claims, and any provider-level adjustments.</summary>
    public static string File(decimal totalPayment, IEnumerable<string> claims, IEnumerable<string>? providerAdjustments = null, Delimiters? delimiters = null, string version = Implementation, string paid = "20261210")
    {
        var segments = new List<string>
        {
            $"ST*835*0001*{version}",
            $"BPR*I*{Money(totalPayment)}*C*CHK************{paid}",
            "TRN*1*TEST0001*1000000000",
            "N1*PR*SYNTHETIC PAYER",
            $"N1*PE*SYNTHETIC TEST CLINIC*XX*{Synthetic837.FakeNpi}",
            "LX*1",
        };
        segments.AddRange(claims);
        segments.AddRange(providerAdjustments ?? []);
        segments.Add($"SE*{segments.Count + 1}*0001");
        return Synthetic837.Envelope([$"GS*HP*TESTPAYER*TESTRECEIVER*20261210*1200*1*X*{version}", .. segments, "GE*1*1"], delimiters);
    }

    /// <summary>A claim: its control number, status code, charge, payment and patient responsibility, with a made-up patient.</summary>
    public static IEnumerable<string> Claim(string controlNumber, decimal charge, decimal payment, decimal patient = 0, string status = "1", IEnumerable<Adjustment>? adjustments = null) =>
    [
        $"CLP*{controlNumber}*{status}*{Money(charge)}*{Money(payment)}*{Money(patient)}*MB*TESTICN0001",
        .. Cas(adjustments ?? []),
        "NM1*QC*1*TESTPATIENT*ALPHA****MI*TEST0000001",
    ];

    /// <summary>
    /// A service line: the code paid, with modifiers; its charge and payment; its date; its adjustments; the allowed
    /// amount when given; and the code or units submitted when Medicare changed them.
    /// </summary>
    public static IEnumerable<string> Line(
        string code, decimal charge, decimal payment, decimal? allowed, IEnumerable<Adjustment> adjustments, string modifiers = "", string date = "20260801",
        string units = "", string original = "", string originalUnits = "", string remark = "")
    {
        var composite = "HC:" + code + (modifiers.Length == 0 ? string.Empty : ":" + modifiers);
        var tail = original.Length > 0 || originalUnits.Length > 0 ? $"*{(original.Length == 0 ? string.Empty : "HC:" + original)}*{originalUnits}" : string.Empty;
        return
        [
            $"SVC*{composite}*{Money(charge)}*{Money(payment)}**{units}{tail}".TrimEnd('*'),
            $"DTM*472*{date}",
            .. Cas(adjustments),
            "REF*6R*TESTLINE1",
            .. allowed is { } a ? new[] { $"AMT*B6*{Money(a)}" } : [],
            .. remark.Length > 0 ? new[] { $"LQ*HE*{remark}" } : [],
        ];
    }

    /// <summary>A provider-level adjustment: its reason code, a made-up reference, and its amount.</summary>
    public static string ProviderAdjustment(string reason, decimal amount) => $"PLB*TESTPROVIDER*20261231*{reason}:TESTREF0001*{Money(amount)}";

    private static IEnumerable<string> Cas(IEnumerable<Adjustment> adjustments) =>
        adjustments.GroupBy(a => a.Group).Select(g => $"CAS*{g.Key}*" + string.Join("*", g.Select(a => $"{a.Reason}*{Money(a.Amount)}*")).TrimEnd('*'));

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
