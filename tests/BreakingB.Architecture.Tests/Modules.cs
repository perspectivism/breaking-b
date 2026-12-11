using System.Xml.Linq;

namespace BreakingB.Architecture.Tests;

/// <summary>The dependency rules in docs/specification/architecture.md (ARC-01).</summary>
internal static class Modules
{
    public const string Prefix = "BreakingB.";

    /// <summary>The modules each module may reference directly.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Allowed = new Dictionary<string, string[]>
    {
        ["Admin"] = ["Database"],
        ["Ai"] = ["Admin", "Catalog", "Database", "Pricing"],
        ["Api"] = ["Admin", "Ai", "Bulk", "Catalog", "Database", "Identity", "Ingestion", "Mcp", "Pricing"],
        ["Bulk"] = ["Admin", "Catalog", "Database", "Pricing"],
        ["Catalog"] = ["Database", "Engine"],
        ["Database"] = [],
        ["Engine"] = [],
        ["Identity"] = [],
        ["Ingestion"] = ["Admin", "Catalog", "Database"],
        ["Mcp"] = ["Ai", "Catalog", "Identity", "Ingestion", "Pricing"],
        ["Pricing"] = ["Catalog", "Database", "Engine"],
        ["Worker"] = ["Admin", "Ai", "Bulk", "Catalog", "Database", "Ingestion", "Pricing"],
    };

    /// <summary>
    /// The modules whose types <paramref name="module"/> may use: those it may reference, and the
    /// engine, whose inputs and results pass through the modules above it.
    /// </summary>
    public static HashSet<string> Usable(string module)
    {
        var usable = Allowed[module].ToHashSet();
        usable.UnionWith(Reachable(module).Where(m => m == "Engine"));
        return usable;
    }

    /// <summary>Every module reachable from <paramref name="module"/>.</summary>
    public static HashSet<string> Reachable(string module)
    {
        var found = new HashSet<string>();
        var pending = new Stack<string>(Allowed[module]);
        while (pending.TryPop(out var next))
        {
            if (found.Add(next))
            {
                Array.ForEach(Allowed[next], pending.Push);
            }
        }

        return found;
    }

    public static string SourceRoot { get; } = FindSourceRoot();

    /// <summary>The referenced project or package names in a project file.</summary>
    public static IEnumerable<string> References(string module, string element) =>
        XDocument.Load(Path.Combine(SourceRoot, Prefix + module, $"{Prefix}{module}.csproj"))
            .Descendants(element)
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')));

    private static string FindSourceRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "BreakingB.slnx")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("BreakingB.slnx not found above the test assembly.");
        }

        return Path.Combine(directory.FullName, "src");
    }
}
