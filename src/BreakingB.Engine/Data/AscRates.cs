using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>A code on CMS's ASC lists (PS-ASC): addendum AA for surgical procedures, BB for ancillary services.</summary>
/// <param name="Indicator">The ASC payment indicator (addendum DD1).</param>
/// <param name="Marks">CMS's asterisks beside the code: none, office_based_temporary, preventive or non_opioid.</param>
/// <param name="Rate">The national unadjusted rate; null where the indicator pays nothing separately.</param>
/// <param name="Discounted">Whether the multiple procedure discount applies: surgical procedures only.</param>
/// <param name="IraCopayment">The copayment the Inflation Reduction Act lowers, for a drug that has one.</param>
public sealed record AscRate(bool Surgical, string Indicator, string Marks, decimal? Rate, bool Discounted, decimal? IraCopayment, FileRow Row)
{
    public const string Preventive = "preventive";
    public const string NonOpioid = "non_opioid";
}

/// <summary>One quarter's ASC addenda.</summary>
public sealed record AscRelease(FrozenDictionary<string, AscRate> Rates)
{
    public AscRate? Find(string code) => Rates.GetValueOrDefault(code);
}

/// <summary>One area's ASC wage index.</summary>
/// <param name="Area">A core-based statistical area (CBSA) code, or a two-digit state code for the state's rural areas.</param>
public sealed record AscWageIndex(string Area, string Name, decimal Value, FileRow Row);
