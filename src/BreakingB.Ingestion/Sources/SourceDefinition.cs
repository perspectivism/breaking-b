using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace BreakingB.Ingestion.Sources;

/// <summary>Where a dataset's releases are listed and how to recognize them (ING-11).</summary>
public sealed class SourceDefinition
{
    public required string Dataset { get; init; }

    public required string Title { get; init; }

    public required List<string> LandingPages { get; init; }

    /// <summary>Set when the landing page links a page for each release, which links the file.</summary>
    public string? ReleasePage { get; init; }

    public required LinkRule Links { get; init; }

    /// <summary>Such as <c>/license/ama?file=&lt;path&gt;</c> (ING-21).</summary>
    public List<string> LicensePages { get; init; } = [];

    /// <summary>Reads a definition; an unknown, missing or malformed field throws <see cref="InvalidDataException"/>.</summary>
    public static SourceDefinition Parse(string yaml)
    {
        SourceDefinition definition;
        try
        {
            definition = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .WithEnforceRequiredMembers()
                .Build()
                .Deserialize<SourceDefinition>(yaml) ?? throw new InvalidDataException("The source definition is empty.");
            definition.Check();
        }
        catch (Exception e) when (e is YamlException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException($"The source definition is not valid: {e.Message}", e);
        }

        return definition;
    }

    /// <summary>Definitions can come from outside the build (ING-15), so a pattern must never run away.</summary>
    internal static Regex Pattern(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private void Check()
    {
        if (LandingPages.Count == 0 || !LandingPages.All(p => Uri.IsWellFormedUriString(p, UriKind.Absolute)))
        {
            throw new InvalidDataException("landingPages must list at least one address, and only addresses.");
        }

        var groups = Pattern(Links.Text).GetGroupNames();
        if (!groups.Contains("year"))
        {
            throw new InvalidDataException("links.text has no (?<year>) group.");
        }

        foreach (var pattern in new[] { Links.Exclude, Links.Published, ReleasePage }.OfType<string>())
        {
            _ = Pattern(pattern);
        }

        if (LicensePages.Any(p => !p.StartsWith('/') || !p.EndsWith("=<path>", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("A license page must look like /page?name=<path>.");
        }
    }
}

/// <summary>Case-insensitive patterns for a release's link.</summary>
public sealed class LinkRule
{
    /// <summary>The whole link text. The <c>year</c> group is required.</summary>
    public required string Text { get; init; }

    /// <summary>Found in the link's address or the text around it: not a release, such as a preliminary file.</summary>
    public string? Exclude { get; init; }

    /// <summary>The publication date in the text around the link, as a <c>date</c> group (month/day/year).</summary>
    public string? Published { get; init; }
}
