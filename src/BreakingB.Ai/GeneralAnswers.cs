using System.Reflection;
using System.Text.Json;

namespace BreakingB.Ai;

/// <summary>A sentence of a written answer, with the CMS pages that state it; none when it is about Breaking B itself.</summary>
internal sealed record WrittenSentence(string Text, IReadOnlyList<string> Sources);

/// <summary>
/// The general questions of Ask about this price (AI-01), answered in Breaking B's own words from
/// <c>data/ai/general-answers.json</c>, each sentence with the CMS page that states it. No model writes them and nothing is
/// sent for them, so they are the same every time, also for results from an upload (BULK-08) and while AI cannot answer.
/// </summary>
internal static class GeneralAnswers
{
    public const string Label = "Breaking B's answer";

    /// <summary>What a written answer says in place of a prompt version.</summary>
    public const string Version = "written";

    private sealed record Source(string Title, string? Section, int? Page, string Url, DateOnly Retrieved);

    private sealed record Written(string Id, string Question, IReadOnlyList<WrittenSentence> Sentences);

    private sealed record Statement(string Question, IReadOnlyList<WrittenSentence> Sentences);

    /// <summary>The items CMS lists as needing a written order before delivery, from a date on.</summary>
    internal sealed record OrderList(DateOnly Effective, string Source, HashSet<string> Codes);

    private sealed record AnswerFile(
        IReadOnlyDictionary<string, Source> Sources, IReadOnlyList<Written> Answers, IReadOnlyList<Statement> Statements, OrderList OrdersBeforeDelivery);

    private static readonly AnswerFile File = Load();

    /// <summary>The questions, by ID.</summary>
    public static readonly IReadOnlyDictionary<string, string> Questions = File.Answers.ToDictionary(a => a.Id, a => a.Question, StringComparer.Ordinal);

    /// <summary>CMS's list of the items that need a written order before delivery (42 CFR 410.38(d)(1)(ii)).</summary>
    public static OrderList OrdersBeforeDelivery => File.OrdersBeforeDelivery;

    public static AnswerResponse Of(string id) => Of(File.Answers.Single(a => a.Id == id).Sentences);

    /// <summary>An answer of these sentences, each with the sources that state it.</summary>
    public static AnswerResponse Of(IReadOnlyList<WrittenSentence> sentences) => new()
    {
        Label = Label,
        Answer = [.. sentences.Select(s => new AnswerSentence(s.Text, s.Sources.Count > 0 ? "fact" : "notice", s.Sources))],
        Citations = [.. sentences.SelectMany(s => s.Sources).Distinct(StringComparer.Ordinal).Select(s => Citation(s, s))],
        NoSource = false,
        PromptVersion = Version,
    };

    /// <summary>Every sentence a CMS page or a regulation states, for a question typed in other words: each is cited as that source.</summary>
    public static IEnumerable<(string Question, WrittenSentence Sentence)> Sourced =>
        File.Answers.Select(a => (a.Question, a.Sentences)).Concat(File.Statements.Select(s => (s.Question, s.Sentences)))
            .SelectMany(a => a.Sentences.Where(s => s.Sources.Count > 0).Select(s => (a.Question, s)));

    public static CitationBody Citation(string source, string id)
    {
        var s = File.Sources[source];
        return new CitationBody
        {
            Id = id,
            Kind = "document",
            Title = s.Title,
            Section = s.Section is null ? null : $"section {s.Section}",
            FirstPage = s.Page,
            LastPage = s.Page,
            Url = s.Page is { } page ? $"{s.Url}#page={page}" : s.Url,
        };
    }

    private static AnswerFile Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("general-answers.json")!;
        return JsonSerializer.Deserialize<AnswerFile>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("general-answers.json is empty.");
    }
}
