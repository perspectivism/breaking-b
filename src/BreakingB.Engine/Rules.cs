using System.Collections.Frozen;

namespace BreakingB.Engine;

public enum RuleStatus
{
    Implemented,
    NotImplemented,
    Partial,
}

public enum RuleEvidence
{
    /// <summary>Compared with an independent official amount.</summary>
    Verified,
    Unverified,

    /// <summary>Compared only where licensed files are present; results are not published.</summary>
    LicensedTier,
}

/// <param name="Section">Where in the document.</param>
public sealed record RuleSource(OfficialSource Document, string? Section);

/// <summary>A family of payment rules, and how far this version applies it (TST-10).</summary>
/// <param name="System">The payment system, or <c>common</c>.</param>
public sealed record RuleDefinition(
    string Id, string System, string Name, RuleStatus Status, string? Limits, RuleEvidence Evidence, IReadOnlyList<RuleSource> Sources);

/// <summary>Every rule the engine applies or knows it does not, built in from data/rules/rules.json.</summary>
public static class RuleCatalog
{
    public static FrozenDictionary<string, RuleDefinition> All { get; } = Load();

    private static FrozenDictionary<string, RuleDefinition> Load()
    {
        var file = EmbeddedData.Read<RuleFile>("rules.json");
        return file.Rules
            .Select(r => new RuleDefinition(r.Id, r.System, r.Name, r.Status, r.Limits, r.Evidence, [.. r.Sources.Select(s => new RuleSource(file.Sources[s.Document], s.Section))]))
            .ToFrozenDictionary(r => r.Id);
    }

    private sealed record RuleFile(Dictionary<string, OfficialSource> Sources, List<Entry> Rules);

    private sealed record Entry(string Id, string System, string Name, RuleStatus Status, string? Limits, RuleEvidence Evidence, List<Citation> Sources);

    private sealed record Citation(string Document, string? Section);
}

/// <summary>The rules that apply in every payment system.</summary>
public static class CommonRules
{
    public const string Coinsurance = "common.coinsurance";
    public const string CoverageModifiers = "common.coverage-modifiers";
    public const string Deductible = "common.deductible";
    public const string PreventiveServices = "common.preventive-services";
    public const string Sequestration = "common.sequestration";
    public const string SuppliedRate = "common.supplied-rate";
    public const string Validity = "common.validity";

    /// <summary>The step that holds a coinsurance to its limit, by its name: the limits are rules of the payment systems.</summary>
    public const string LimitedCoinsurance = "Coinsurance after its limit";

    /// <summary>What earlier lines of the month left of a coinsurance limit, by its step's name.</summary>
    public const string LimitLeft = "Most left for the line";
}
