using System.Reflection;
using BreakingB.Ingestion.Download;

namespace BreakingB.Ingestion.Sources;

/// <param name="Origin">Where it came from: null for the build, otherwise <c>foundry</c>, <c>manual</c> or <c>mapping_pack</c>.</param>
public sealed record ActiveDefinition(SourceDefinition Definition, string? Origin, string? OriginDetail, string? ApprovedBy);

/// <summary>The definitions built in, and where releases may come from.</summary>
public static class Definitions
{
    public static IReadOnlyList<SourceDefinition> BuiltIn { get; } = LoadBuiltIn();

    /// <summary>The hosts releases come from (ING-02).</summary>
    public static OfficialHosts Hosts { get; } = new(["www.cms.gov"]);

    private static List<SourceDefinition> LoadBuiltIn()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var definitions = new List<SourceDefinition>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("sources/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            definitions.Add(SourceDefinition.Parse(reader.ReadToEnd()));
        }

        return definitions;
    }
}
