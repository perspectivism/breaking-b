using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace BreakingB.Catalog;

/// <summary>The terms the application explains (GLOS-01), built in from data/glossary. The build checks that file.</summary>
public sealed class Glossary
{
    public static Glossary BuiltIn { get; } = Load();

    public int Version { get; init; }

    public IReadOnlyList<GlossaryTerm> Terms { get; private init; } = [];

    private static Glossary Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("glossary.yaml")!;
        using var reader = new StreamReader(stream);
        var file = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build().Deserialize<GlossaryFile>(reader);
        return new Glossary
        {
            Version = file.Version,
            Terms = [.. file.Terms.Select(t => new GlossaryTerm(t.Term, t.FullName, t.Definition, t.Explanation, [.. t.Sources.Select(c => Cite(file, c))]))],
        };
    }

    private static GlossarySource Cite(GlossaryFile file, Citation citation)
    {
        var document = file.Sources[citation.Document];
        return new GlossarySource(document.Title, new Uri(document.Url), citation.Section, document.Retrieved);
    }

    private sealed class GlossaryFile
    {
        public int Version { get; init; }

        public Dictionary<string, Document> Sources { get; init; } = [];

        public List<Entry> Terms { get; init; } = [];
    }

    private sealed class Document
    {
        public string Title { get; init; } = string.Empty;

        public string Url { get; init; } = string.Empty;

        public string Retrieved { get; init; } = string.Empty;
    }

    private sealed class Entry
    {
        public string Term { get; init; } = string.Empty;

        public string? FullName { get; init; }

        public string Definition { get; init; } = string.Empty;

        public string Explanation { get; init; } = string.Empty;

        public List<Citation> Sources { get; init; } = [];
    }

    private sealed class Citation
    {
        public string Document { get; init; } = string.Empty;

        public string? Section { get; init; }
    }
}

/// <param name="FullName">What an abbreviation stands for.</param>
/// <param name="Definition">One sentence.</param>
public sealed record GlossaryTerm(string Term, string? FullName, string Definition, string Explanation, IReadOnlyList<GlossarySource> Sources);

/// <param name="Section">Where in the document, as it numbers its sections.</param>
/// <param name="Retrieved">The day it was read, as YYYY-MM-DD.</param>
public sealed record GlossarySource(string Title, Uri Url, string? Section, string Retrieved);
