using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>A code in CMS's OPPS addendum B for a quarter (PS-OPPS).</summary>
/// <param name="Indicator">The OPPS status indicator (addendum D1).</param>
/// <param name="Apc">The Ambulatory Payment Classification (APC) that pays the code when it is paid separately.</param>
/// <param name="Rate">The national unadjusted rate; null where CMS lists none.</param>
/// <param name="Copayment">The national unadjusted copayment; null where the minimum applies or CMS lists none.</param>
/// <param name="MinimumCopayment">The minimum unadjusted copayment, 20 percent of the rate.</param>
/// <param name="AdjustedCopayment">The copayment the Inflation Reduction Act lowers, for a drug that has one.</param>
public sealed record OppsRate(string Indicator, string? Apc, decimal? Rate, decimal? Copayment, decimal? MinimumCopayment, decimal? AdjustedCopayment, FileRow Row)
{
    /// <summary>
    /// Whether the addendum gives the service no copayment: a national one of zero, or none listed and a minimum of zero, as
    /// for a drug paid only because it is new (90 FR 53448, section V.A) and one that prevents HIV. The minimum is 20
    /// percent rounded to the cent, so a zero says nothing for a rate too low to have a cent of it.
    /// </summary>
    public bool NoCopayment => Copayment == 0 || (Copayment is null && MinimumCopayment == 0 && Rate >= 0.05m);
}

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
public sealed record OppsHospital(string Ccn, string Name, string Cbsa, bool RuralSch, decimal WageIndex, bool Cmhc, FileRow Row)
{
    /// <summary>The factor for the cost of living in Alaska and Hawaii, 1 elsewhere; null before 2027, when it starts.</summary>
    public decimal? CostOfLiving { get; init; }
}

/// <summary>A provider's latest record in the outpatient Provider Specific File.</summary>
/// <param name="ProviderType">The provider type code (Medicare Claims Processing Manual, chapter 4, 50.1).</param>
/// <param name="Quality">The hospital quality indicator: "1" met or not required, null (blank) not met.</param>
public sealed record OppsProvider(string Ccn, string? Npi, DateOnly Effective, DateOnly? Termination, string? ProviderType, string? Quality, FileRow Row)
{
    // Medicare Claims Processing Manual, chapter 4, 50.1: the provider types of hospitals the OPPS pays. Indian Health
    // Service hospitals (08) and critical access hospitals (37) are not paid under it (chapter 4, 10.1), and rural
    // emergency hospitals (24) are paid otherwise.
    private static readonly FrozenSet<string> Hospitals = FrozenSet.Create(StringComparer.Ordinal, "00", "02", "03", "04", "05", "07", "13", "14", "15", "16", "17", "21", "22");

    // CMS's OPPS Pricer's SCH_PROVIDER_TYPE: sole community and essential access community hospitals.
    private static readonly FrozenSet<string> SoleCommunity = FrozenSet.Create(StringComparer.Ordinal, "16", "17", "21", "22");

    /// <summary>Whether the record is in effect on a day.</summary>
    public bool InEffect(DateOnly day) => Effective <= day && (Termination is not { } last || day <= last);

    /// <summary>The provider type, "00" when blank.</summary>
    public string Type => ProviderType ?? "00";

    /// <summary>Whether it is a hospital the OPPS pays: one of the hospital provider types, not waived.</summary>
    public bool PaidUnderOpps => Waiver != "Y" && Hospitals.Contains(Type);

    /// <summary>
    /// Whether it is a rural sole community hospital, as CMS's OPPS Pricer decides it: a sole community or essential
    /// access community hospital whose actual, wage index or payment CBSA is a state's rural area, a two-digit code.
    /// </summary>
    public bool RuralSoleCommunity => SoleCommunity.Contains(Type) && RuralCbsa is not null;

    /// <summary>The first of its actual, wage index and payment CBSAs that is a state's rural area; null when none is.</summary>
    public string? RuralCbsa => new[] { CbsaActual, CbsaWage, PaymentCbsa }.Select(c => c?.Trim()).FirstOrDefault(c => c is { Length: 2 } && c != "00" && c.All(char.IsAsciiDigit));

    // What CMS's OPPS Pricer works the wage index of a hospital the impact file does not list out from (ADR 0044), as
    // the file writes it; null when blank.

    /// <summary>"Y" when the provider is not paid under the OPPS.</summary>
    public string? Waiver { get; init; }

    /// <summary>Blank, Y or D (reclassified), or 1 or 2 (a special wage index).</summary>
    public string? SpecialPayment { get; init; }

    /// <summary>The CBSA the provider is in, or its state's code when rural.</summary>
    public string? CbsaActual { get; init; }

    /// <summary>The CBSA it is reclassified to for its wage index.</summary>
    public string? CbsaWage { get; init; }

    /// <summary>The CBSA it is reclassified to for its standardized amount.</summary>
    public string? PaymentCbsa { get; init; }

    public decimal? SpecialWageIndex { get; init; }

    /// <summary>The Social Security Administration state code, which is also the state's rural CBSA.</summary>
    public string? StateCode { get; init; }

    /// <summary>The county's Federal Information Processing Standards (FIPS) code.</summary>
    public string? CountyCode { get; init; }

    /// <summary>"1" when the wage index decrease is capped against the supplemental wage index.</summary>
    public string? SupplementalFlag { get; init; }

    /// <summary>The prior year's wage index, which the cap works from.</summary>
    public decimal? SupplementalWageIndex { get; init; }
}

/// <summary>A wage index CMS lists for one hospital.</summary>
public sealed record OppsListedWageIndex(decimal WageIndex, FileRow Row);

/// <summary>A year's wage index lists for the OPPS, by CCN (ADR 0090).</summary>
/// <param name="Prior">The wage index each hospital had the year before. A hospital not listed has no cap on a decrease.</param>
/// <param name="Special">The special wage index of the hospitals the transitional exception covers, used as it is.</param>
public sealed record OppsWageIndexRelease(FrozenDictionary<string, OppsListedWageIndex> Prior, FrozenDictionary<string, OppsListedWageIndex> Special);

/// <summary>Hospitals' average (arithmetic mean) cost of a unit of a drug, from the claims an OPPS final rule's rates were set with.</summary>
public sealed record OppsDrugCost(decimal MeanUnitCost, FileRow Row);

/// <summary>A row of an inpatient final rule's wage index table (table 3): a CBSA, or a state's rural areas, in one state.</summary>
/// <param name="Cbsa">Five digits, or the state's two-digit code for its rural areas.</param>
/// <param name="WageIndex">The wage index, with the rural floor; null when the table leaves it blank.</param>
/// <param name="Reclassified">The wage index of hospitals reclassified to the area.</param>
/// <param name="ImputedFloor">On a state's rural row, the state's imputed floor.</param>
public sealed record IppsWageIndex(string Cbsa, string StateCode, decimal? WageIndex, decimal? Reclassified, decimal? ImputedFloor, FileRow Row);

/// <summary>A county's out-migration adjustment to the wage index (table 4A).</summary>
public sealed record IppsOutmigration(string County, decimal Adjustment, FileRow Row);

/// <summary>An inpatient final rule's wage index tables, for the OPPS calendar year of the fiscal year's number.</summary>
/// <param name="Counties">By FIPS code, without leading zeros, as CMS's OPPS Pricer reads it.</param>
public sealed record IppsWageIndexRelease(FrozenDictionary<(string Cbsa, string State), IppsWageIndex> Areas, FrozenDictionary<string, IppsOutmigration> Counties)
{
    /// <summary>A county code as the Pricer compares it: a number, so without leading zeros.</summary>
    public static string County(string code) => code.Trim().TrimStart('0') is { Length: > 0 } digits ? digits : "0";
}

/// <summary>A hospital enrolled in Medicare, as CMS's monthly hospital enrollments list it.</summary>
/// <param name="ProviderType">The enrollment's provider type code: 00-09 for a hospital.</param>
public sealed record HospitalEnrollment(string Ccn, string Name, string? DoingBusinessAs, string ProviderType, string? State, FileRow Row)
{
    /// <summary>The name a person knows it by.</summary>
    public string Shown => DoingBusinessAs ?? Name;
}
