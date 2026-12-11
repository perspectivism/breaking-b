using ArchUnitNET.Loader;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace BreakingB.Architecture.Tests;

[Trait("Req", "ARC-01")]
public sealed class DependencyTests
{
    private static readonly Dictionary<string, System.Reflection.Assembly> Assemblies =
        Modules.Allowed.Keys.ToDictionary(m => m, m => System.Reflection.Assembly.Load(Modules.Prefix + m));

    private static readonly ArchUnitNET.Domain.Architecture Code =
        new ArchLoader().LoadAssemblies([.. Assemblies.Values]).Build();

    public static TheoryData<string> AllModules => [.. Modules.Allowed.Keys];

    [Fact]
    public void Every_source_project_has_a_rule() =>
        Assert.Equal(
            Modules.Allowed.Keys.Order(),
            Directory.GetFiles(Modules.SourceRoot, "*.csproj", SearchOption.AllDirectories)
                .Select(f => Path.GetFileNameWithoutExtension(f)[Modules.Prefix.Length..]).Order());

    [Theory]
    [MemberData(nameof(AllModules))]
    public void Project_references_are_allowed(string module)
    {
        var actual = Modules.References(module, "ProjectReference").Select(r => r[Modules.Prefix.Length..]);
        Assert.Empty(actual.Except(Modules.Allowed[module]));
    }

    [Theory]
    [MemberData(nameof(AllModules))]
    public void Types_depend_only_on_allowed_modules(string module)
    {
        var usable = Modules.Usable(module);
        var forbidden = Assemblies.Where(a => a.Key != module && !usable.Contains(a.Key)).Select(a => a.Value).ToArray();
        if (forbidden.Length == 0)
        {
            return;
        }

        var rule = Types().That().ResideInAssembly(Assemblies[module])
            .Should().NotDependOnAny(Types().That().ResideInAssembly(forbidden[0], forbidden[1..]))
            .WithoutRequiringPositiveResults();
        Assert.True(rule.HasNoViolations(Code), string.Join('\n', rule.Evaluate(Code).Where(r => !r.Passed).Select(r => r.Description)));
    }

    // Sees what the type rules miss, such as top-level statements in Program.cs.
    [Theory]
    [MemberData(nameof(AllModules))]
    public void Compiled_references_are_allowed(string module)
    {
        var actual = Assemblies[module].GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => n.StartsWith(Modules.Prefix, StringComparison.Ordinal))
            .Select(n => n[Modules.Prefix.Length..]);
        Assert.Empty(actual.Except(Modules.Usable(module)));
    }

    // The API host sets up its connection through Database and nothing else (ADR 0032); its SQL stays in the modules.
    // Reads the assembly's type references, which include those in top-level statements.
    [Fact]
    public void Api_uses_only_the_connection_setup_from_Database()
    {
        using var api = Mono.Cecil.ModuleDefinition.ReadModule(Assemblies["Api"].Location);
        var used = api.GetTypeReferences()
            .Where(t => t.Scope.Name == Modules.Prefix + "Database")
            .Select(t => t.FullName)
            .Distinct();
        Assert.Equal(["BreakingB.Database.DatabaseSource"], used);
    }

    [Fact]
    [Trait("Req", "ENG-01")]
    public void Engine_uses_only_the_base_libraries()
    {
        Assert.Empty(Modules.References("Engine", "PackageReference"));
        Assert.Empty(Modules.References("Engine", "FrameworkReference"));
        Assert.All(Assemblies["Engine"].GetReferencedAssemblies(), a => Assert.StartsWith("System.", a.Name, StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Req", "DB-10")]
    [MemberData(nameof(AllModules))]
    public void Queries_are_in_one_folder_of_the_module(string module)
    {
        var folders = Directory.EnumerateFiles(Path.Combine(Modules.SourceRoot, Modules.Prefix + module), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f) is var text && (text.Contains("using Dapper;", StringComparison.Ordinal) || text.Contains("NpgsqlCommand(", StringComparison.Ordinal)))
            .Select(Path.GetDirectoryName).Distinct();
        Assert.True(folders.Count() <= 1, string.Join(", ", folders));
    }

    [Theory]
    [Trait("Req", "DB-10")]
    [MemberData(nameof(AllModules))]
    public void Data_access_is_hand_written_sql(string module) =>
        Assert.DoesNotContain(Assemblies[module].GetReferencedAssemblies(), a => a.Name!.Contains("EntityFramework", StringComparison.Ordinal));

    [Theory]
    [InlineData("Bulk", "Ai")] // Upload data has no path to a model (BULK-08).
    [InlineData("Ingestion", "Ai")] // Ingestion works without Foundry (AI-05).
    [Trait("Req", "AI-05")]
    [Trait("Req", "BULK-08")]
    public void Privacy_boundaries_hold(string from, string to) => Assert.DoesNotContain(to, Modules.Reachable(from));
}
