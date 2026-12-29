using System.Reflection;
using BreakingB.Ingestion.Download;

namespace BreakingB.Ingestion.Sources;

/// <param name="Origin">Where it came from: null for the build, otherwise <c>foundry</c>, <c>manual</c> or <c>mapping_pack</c>.</param>
public sealed record ActiveDefinition(SourceDefinition Definition, string? Origin, string? OriginDetail, string? ApprovedBy);

/// <summary>A definition waiting for an Admin's decision (ADM-05), with its YAML to review.</summary>
public sealed class WaitingDefinition
{
    public required Guid Id { get; init; }

    public required string Dataset { get; init; }

    public required int Version { get; init; }

    /// <summary>manual, mapping_pack or foundry.</summary>
    public required string Origin { get; init; }

    public required string Detail { get; init; }

    public required string CreatedBy { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string Yaml { get; init; }

    /// <summary>The held release it was last tried on (ING-17), if any.</summary>
    public string? TrialRelease { get; init; }

    /// <summary>Whether that trial passed; null while it waits for ingestion.</summary>
    public bool? TrialPassed { get; init; }

    /// <summary>What the trial found.</summary>
    public string? TrialDetail { get; init; }
}

/// <summary>The definitions built in, and where releases may come from.</summary>
public static class Definitions
{
    public static IReadOnlyList<SourceDefinition> BuiltIn { get; } = LoadBuiltIn();

    /// <summary>
    /// The hosts releases come from (ING-02): CMS, with its data site for the provider taxonomy crosswalk (EDI-01), the
    /// Medicare contractors whose fees are read (PS-09), and the Census Bureau, whose ZIP code areas by county place a ZIP
    /// code in a CBSA (PS-06).
    /// </summary>
    public static OfficialHosts Hosts { get; } = new(["data.cms.gov", "medicare.fcso.com", "www.census.gov", "www.cms.gov", "www.federalregister.gov", "www.govinfo.gov", "www2.census.gov"]);

    private static List<SourceDefinition> LoadBuiltIn()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var definitions = new List<SourceDefinition>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("sources/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            definitions.Add(SourceDefinition.Read(reader.ReadToEnd()));
        }

        return definitions;
    }
}
