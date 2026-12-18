using System.Globalization;
using System.Reflection;
using BreakingB.Ingestion.Sources;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.Converters;
using YamlDotNet.Serialization.NamingConventions;

namespace BreakingB.Ingestion.Documents;

/// <summary>The documents that answers can cite (DOC-01), from data/documents.</summary>
public sealed class DocumentList
{
    public static DocumentList BuiltIn { get; } = Load();

    /// <summary>Raised with every change, so that each document is read again.</summary>
    public required int Version { get; init; }

    public required TermsRule Terms { get; init; }

    public required List<DocumentDefinition> Documents { get; init; }

    public static DocumentList Parse(string yaml)
    {
        var list = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .WithTypeConverter(new DateOnlyConverter(CultureInfo.InvariantCulture, false, "yyyy-MM-dd"))
            .WithEnforceRequiredMembers()
            .WithEnforceNullability()
            .Build()
            .Deserialize<DocumentList>(yaml);
        foreach (var document in list.Documents)
        {
            var fromArchive = document is { Dataset: not null, Member: not null, Url: null };
            if (!fromArchive && document is not { Dataset: null, Member: null, Url: not null })
            {
                throw new InvalidDataException($"{document.Id} needs either a url, or a dataset and a member.");
            }

            if (document is { Part: not null } and not { Url: not null, Sections: false })
            {
                throw new InvalidDataException($"{document.Id}: a part is of a web page, which has a url and no numbered sections.");
            }

            if (document.Review is { } review && (document.Sections ? review is not { Revisions: not null, Sha256: null } : review is not { Revisions: null, Except.Count: 0, Sha256: not null }))
            {
                throw new InvalidDataException($"{document.Id}: a review of sections lists revisions, and any other gives a checksum.");
            }
        }

        return list;
    }

    private static DocumentList Load()
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("documents.yaml")!);
        return Parse(reader.ReadToEnd());
    }
}

public sealed class DocumentDefinition
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    /// <summary>Where a document of its own is.</summary>
    public string? Url { get; init; }

    /// <summary>For a document inside a dataset's newest release.</summary>
    public string? Dataset { get; init; }

    /// <summary>Pattern for the document's whole name in that release.</summary>
    public string? Member { get; init; }

    /// <summary>Whether it has numbered sections, each with its own revision, as CMS manuals do.</summary>
    public bool Sections { get; init; }

    /// <summary>For a web page: a CSS selector for the part that is the document, without the site around it.</summary>
    public string? Part { get; init; }

    public ReviewRule? Review { get; init; }

    /// <summary>Whether the passage is free of Level I content (DOC-02). Whatever is not surely free counts as holding it.</summary>
    internal bool IsFree(Chunk chunk, string sha256) =>
        Review is { } review
        && (Sections
            ? chunk is { Section: { } section, Revision: { } revision } && review.Covers(section, revision)
            : sha256 == review.Sha256)
        && !LevelOneScan.Finds($"{chunk.Heading}\n{chunk.Text}");
}

/// <summary>A search of the document for Level I content, and exactly what was searched.</summary>
public sealed class ReviewRule
{
    public required DateOnly On { get; init; }

    /// <summary>
    /// For numbered sections: the revisions that were searched. Every change has a number of its own,
    /// so a section changed later, whenever CMS issued the change, has one that is not listed.
    /// </summary>
    public string? Revisions { get; init; }

    /// <summary>For numbered sections: those that hold some, with what is under them.</summary>
    public List<string> Except { get; init; } = [];

    /// <summary>For any other document: the file that was searched, which held none.</summary>
    public string? Sha256 { get; init; }

    internal bool Covers(string section, string revision) =>
        Revisions!.Split(' ').Contains(revision) && !Except.Any(e => section == e || section.StartsWith(e + ".", StringComparison.Ordinal));
}
