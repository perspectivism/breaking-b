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

    private sealed record AnswerFile(IReadOnlyDictionary<string, Source> Sources, IReadOnlyList<Written> Answers);

    private static readonly AnswerFile File = Load();

    /// <summary>The questions, by ID.</summary>
    public static readonly IReadOnlyDictionary<string, string> Questions = File.Answers.ToDictionary(a => a.Id, a => a.Question, StringComparer.Ordinal);

    public static AnswerResponse Of(string id)
    {
        var answer = File.Answers.Single(a => a.Id == id);
        return new AnswerResponse
        {
            Label = Label,
            Answer = [.. answer.Sentences.Select(s => new AnswerSentence(s.Text, s.Sources.Count > 0 ? "fact" : "notice", s.Sources))],
            Citations = [.. answer.Sentences.SelectMany(s => s.Sources).Distinct(StringComparer.Ordinal).Select(s => Citation(s, s))],
            NoSource = false,
            PromptVersion = Version,
        };
    }

    /// <summary>Every sentence a CMS page states, for a question typed in other words: each is cited as that page.</summary>
    public static IEnumerable<(string Question, WrittenSentence Sentence)> Sourced =>
        File.Answers.SelectMany(a => a.Sentences.Where(s => s.Sources.Count > 0).Select(s => (a.Question, s)));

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
