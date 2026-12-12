using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>What CMS publishes for a clinical laboratory test (PS-CLFS).</summary>
/// <param name="Effective">The first date of service the row applies to.</param>
/// <param name="Indicator">N for a national rate; L for a test the contractor prices, whose rate is zero.</param>
/// <param name="Rate">For one test.</param>
public sealed record LabRate(DateOnly Effective, string Indicator, decimal Rate, FileRow Row)
{
    public bool National => Indicator == "N";
}

/// <summary>One quarter's clinical laboratory fee schedule.</summary>
/// <param name="Rates">By code and modifier, empty for none.</param>
public sealed record LabRelease(FrozenDictionary<(string Code, string Modifier), LabRate> Rates)
{
    private readonly FrozenSet<string> _codes = Rates.Keys.Select(k => k.Code).ToFrozenSet();

    public bool Lists(string code) => _codes.Contains(code);

    public LabRate? Find(string code, string modifier = "") => Rates.GetValueOrDefault((code, modifier));
}
