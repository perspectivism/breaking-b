using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>A code in CMS's OPPS addendum B for a quarter (PS-OPPS).</summary>
/// <param name="Indicator">The OPPS status indicator (addendum D1).</param>
/// <param name="Apc">The Ambulatory Payment Classification (APC) that pays the code when it is paid separately.</param>
/// <param name="Rate">The national unadjusted rate; null where CMS lists none.</param>
/// <param name="Copayment">The national unadjusted copayment; null where the minimum applies or CMS lists none.</param>
/// <param name="MinimumCopayment">The minimum unadjusted copayment, 20 percent of the rate.</param>
/// <param name="AdjustedCopayment">The copayment the Inflation Reduction Act lowers, for a drug that has one.</param>
public sealed record OppsRate(string Indicator, string? Apc, decimal? Rate, decimal? Copayment, decimal? MinimumCopayment, decimal? AdjustedCopayment, FileRow Row);

/// <summary>A payment group in CMS's OPPS addendum A for a quarter.</summary>
public sealed record OppsApc(string Apc, string Title, string Indicator, decimal? Rate, decimal? Copayment, decimal? MinimumCopayment, decimal? AdjustedCopayment, FileRow Row)
{
    /// <summary>A New Technology APC, as its title names it, which the quality reporting reduction does not apply to.</summary>
    public bool NewTechnology => Title.StartsWith("New Technology", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One quarter's addendum B.</summary>
public sealed record OppsRelease(FrozenDictionary<string, OppsRate> Codes)
{
    public OppsRate? Find(string code) => Codes.GetValueOrDefault(code);
}

/// <summary>A comprehensive code's rank for choosing the primary one on a claim (addendum J): 1 is chosen first.</summary>
public sealed record OppsRank(decimal Rank, FileRow Row);

/// <summary>A pair of codes that moves the primary comprehensive code to a higher APC (addendum J).</summary>
public sealed record OppsComplexity(string Apc, FileRow Row);

/// <summary>A code's composite APC assignment as addendum M writes it: one APC, "8005 or 8006", or "5041, 5045".</summary>
public sealed record OppsComposite(string Assignment, FileRow Row)
{
    /// <summary>The APCs named.</summary>
    public IReadOnlyList<string> Apcs => [.. Assignment.Split([",", " or "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}

/// <summary>One year's final rule addenda J, M and R.</summary>
/// <param name="RemedyOffset">The hospitals, by CCN, that the 340B remedy offset applies to (addendum R).</param>
public sealed record OppsRule(
    FrozenDictionary<string, OppsRank> Ranks,
    FrozenDictionary<(string Primary, string Secondary), OppsComplexity> Complexity,
    FrozenDictionary<string, OppsComposite> Composites,
    FrozenDictionary<string, FileRow> RemedyOffset);

/// <summary>A hospital in a final rule's impact file, with the wage index the rule applies to it.</summary>
/// <param name="Ccn">Its CMS Certification Number.</param>
/// <param name="Cbsa">Its core-based statistical area, or a two-digit state code for the state's rural areas.</param>
/// <param name="RuralSch">Whether it is a rural sole community or essential access community hospital.</param>
/// <param name="Cmhc">Whether it is a community mental health center.</param>
public sealed record OppsHospital(string Ccn, string Name, string Cbsa, bool RuralSch, decimal WageIndex, bool Cmhc, FileRow Row);

/// <summary>A provider's latest record in the outpatient Provider Specific File.</summary>
/// <param name="ProviderType">The provider type code (Medicare Claims Processing Manual, chapter 4, 50.1).</param>
/// <param name="Quality">The hospital quality indicator: "1" met or not required, null (blank) not met.</param>
public sealed record OppsProvider(string Ccn, string? Npi, DateOnly Effective, DateOnly? Termination, string? ProviderType, string? Quality, FileRow Row)
{
    /// <summary>Whether the record is in effect on a day.</summary>
    public bool InEffect(DateOnly day) => Effective <= day && (Termination is not { } last || day <= last);
}
