namespace BreakingB.Engine;

/// <summary>An amount or percentage that the law or CMS sets for a time.</summary>
/// <param name="Until">The day it no longer applies, when one is set.</param>
/// <param name="Published">The day its source was published, where that is later than anyone would price from.</param>
public sealed record PolicyParameter(string Name, DateOnly From, DateOnly? Until, DateOnly? Published, decimal Value, OfficialSource Source)
{
    public bool AppliesOn(DateOnly day) => From <= day && (Until is null || day < Until);
}

/// <summary>
/// The amounts and percentages behind cost sharing (ADJ-05, ADJ-06), built in from data/rules/policy.json, with those read
/// from Medicare's own notices before them (ADR 0078). The first that applies on a day is the one used.
/// </summary>
public sealed record Policy(IReadOnlyList<PolicyParameter> Parameters)
{
    public const string Coinsurance = "coinsurance";
    public const string CriticalAccessShare = "critical-access-share";
    public const string Deductible = "deductible";
    public const string InsulinCoinsurance = "insulin-coinsurance";
    public const string LabCostSharing = "clfs-cost-sharing";
    public const string LabMileageRate = "clfs-mileage-rate";
    public const string Sequestration = "sequestration";

    public static Policy BuiltIn { get; } = Load();

    public IEnumerable<DateOnly> Changes => Parameters.SelectMany(p => p.Until is { } until ? new[] { p.From, until } : [p.From]);

    public PolicyParameter? Find(string name, DateOnly day) => Parameters.FirstOrDefault(p => p.Name == name && p.AppliesOn(day));

    /// <summary>These, after what was loaded: a loaded amount is used on its days, and a built-in one where none is loaded.</summary>
    public Policy After(IReadOnlyList<PolicyParameter> loaded) => loaded.Count == 0 ? this : new([.. loaded, .. Parameters]);

    /// <summary>What had been published by a day (ING-19).</summary>
    public Policy PublishedBy(DateOnly cutoff) => new([.. Parameters.Where(p => p.Published is null || p.Published <= cutoff)]);

    private static Policy Load()
    {
        var file = EmbeddedData.Read<PolicyFile>("policy.json");
        return new Policy([.. file.Parameters.Select(p => new PolicyParameter(p.Name, p.From, p.Until, p.Published, p.Value, file.Sources[p.Source]))]);
    }

    private sealed record PolicyFile(int Version, Dictionary<string, OfficialSource> Sources, List<Entry> Parameters);

    private sealed record Entry(string Name, DateOnly From, DateOnly? Until, DateOnly? Published, decimal Value, string Source);
}
