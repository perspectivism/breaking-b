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
    /// <summary>The device's part of the rate (addendum FF); null where CMS lists none, and in a release loaded without them.</summary>
    public AscDevicePart? Device { get; init; }

    public const string Preventive = "preventive";
    public const string NonOpioid = "non_opioid";
}

/// <summary>The device's part of a surgical procedure's national rate.</summary>
public sealed record AscDevicePart(decimal Amount, FileRow Row);

/// <summary>One quarter's ASC addenda.</summary>
public sealed record AscRelease(FrozenDictionary<string, AscRate> Rates)
{
    /// <summary>Whether addendum FF was read with it; a release loaded by an earlier version of Breaking B lacks it until it is read again.</summary>
    public bool ReadsDevices { get; init; } = true;

    public AscRate? Find(string code) => Rates.GetValueOrDefault(code);
}

/// <summary>A pass-through device and a procedure it is used in (chapter 14, 40.7).</summary>
/// <param name="Share">The share of the procedure's payment rate that is removed.</param>
public sealed record AscCodePair(string Device, string Procedure, decimal Share, DateOnly Effective, DateOnly LastDay, FileRow Row)
{
    public bool On(DateOnly day) => Effective <= day && day <= LastDay;
}

/// <summary>One quarter's pairs, in the file's order, which decides which pair a device counts for.</summary>
public sealed record AscCodePairs(IReadOnlyList<AscCodePair> Pairs);

/// <summary>One area's ASC wage index.</summary>
/// <param name="Area">A core-based statistical area (CBSA) code, or a two-digit state code for the state's rural areas.</param>
public sealed record AscWageIndex(string Area, string Name, decimal Value, FileRow Row);

/// <summary>A year's ASC wage index by CBSA, and the CBSA of each county in the crosswalk published with it (PS-06).</summary>
/// <param name="Counties">By state and county FIPS code; empty for a release read before the crosswalk was.</param>
public sealed record AscWageIndexRelease(FrozenDictionary<string, AscWageIndex> Areas, FrozenDictionary<string, CountyArea> Counties);

/// <summary>A county in CMS's county to CBSA crosswalk.</summary>
/// <param name="Fips">The state and county FIPS code.</param>
/// <param name="Area">The CBSA the county is in for the year, or the two-digit code of its state's rural area.</param>
public sealed record CountyArea(string Fips, string Name, string State, string Area, FileRow Row);

/// <summary>A county that part of a Census ZIP Code Tabulation Area (ZCTA) lies in (PS-06).</summary>
/// <param name="County">The state and county FIPS code.</param>
public sealed record ZctaCounty(string County, FileRow Row);
