using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using BreakingB.Catalog;
using BreakingB.Pricing.Contract;
using Dapper;
using Npgsql;
using YamlDotNet.RepresentationModel;

namespace BreakingB.Ai;

/// <summary>The evaluation sets (AI-08), committed in <c>data/ai/evaluation</c> and built into the assembly.</summary>
public static class EvaluationSets
{
    public const string Lookups = "lookups";
    public const string Mappings = "mappings";
    public const string PlainLanguage = "plain-language";
    public const string Questions = "questions";
    public const string Search = "search";

    public static readonly IReadOnlyList<string> All = [Lookups, Mappings, PlainLanguage, Questions, Search];

    /// <summary>A committed set's text.</summary>
    public static string Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"evaluation/{name}.json")
            ?? throw new ArgumentException($"There is no evaluation set {name}.", nameof(name));
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// One measure of a run: how many of its items passed, and the share needed to pass (a proposed target). A measure
/// with no share is reported only, as web lookup agreement is (TST-07).
/// </summary>
public sealed record EvaluationMetric(string Set, string Metric, string Role, int Passed, int Total, decimal? PassAt)
{
    /// <summary>Whether it counts towards a model's status.</summary>
    public bool Gates => PassAt is not null;

    public bool Met => PassAt is not { } at || (Total > 0 && Passed >= at * Total);
}

/// <summary>One case's outcome: passed, failed or skipped, and why.</summary>
public sealed record EvaluationCase(string Set, string Id, string Outcome, string? Reason);

/// <summary>A run's measures and cases, and each role's model as Foundry reported it.</summary>
public sealed record EvaluationReport(
    Guid Run, DateTimeOffset At, IReadOnlyList<EvaluationMetric> Metrics, IReadOnlyList<EvaluationCase> Cases, IReadOnlyDictionary<string, string?> Versions)
{
    public bool Met => Metrics.All(m => m.Met);
}

/// <summary>What to run.</summary>
public sealed record EvaluationOptions
{
    /// <summary>The sets to run, by name.</summary>
    public IReadOnlyList<string> Sets { get; init; } = [EvaluationSets.Mappings, EvaluationSets.PlainLanguage, EvaluationSets.Questions, EvaluationSets.Search];

    /// <summary>A set's text by name; the committed sets unless replaced.</summary>
    public Func<string, string> SetText { get; init; } = EvaluationSets.Read;

    /// <summary>The source definition in use for a dataset, as YAML, for the mapping set.</summary>
    public Func<string, string?> Definition { get; init; } = _ => null;
}

/// <summary>A model role's model and status on this instance (AI-12), with its latest evaluation here.</summary>
public sealed record ModelLine(
    [property: Description("embeddings, explanations or proposals.")] string Role,
    string Deployment,
    string Model,
    [property: Description("provisional, evaluated or compatible: evaluated once its latest run here meets every measure of its role.")] string Status,
    [property: Description("When the evaluation sets last ran here for this deployment and model; null if never.")] DateTimeOffset? EvaluatedAt,
    [property: Description("Whether that run met every measure of the role.")] bool? EvaluationMet,
    [property: Description("The model version Foundry reported in that run.")] string? ModelVersion);

/// <summary>
/// Runs the evaluation sets through the features themselves, against whichever Foundry deployments this instance uses,
/// and keeps only the scores (AI-08). Every case goes through the gate and its limits; nothing a search returned is
/// kept by the evaluation (open item 36). A model that meets every measure of its role here is <i>evaluated</i> on this
/// instance (AI-12).
/// </summary>
public sealed partial class Evaluations(
    NpgsqlDataSource database, Foundry foundry, Questions questions, CodeExplanations explanations, MappingProposals mappings,
    SemanticSearch search, WebLookup lookup, TimeProvider clock)
{
    /// <summary>Who owns the findings an evaluation's lookups produce: no person.</summary>
    public const string Owner = "evaluation";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly LoadRights NoLoads = new(false, false, null);

    public async Task<EvaluationReport> RunAsync(EvaluationOptions options, CancellationToken cancellationToken)
    {
        var run = new Run();
        foreach (var name in options.Sets.Distinct(StringComparer.Ordinal))
        {
            var set = JsonSerializer.Deserialize<SetFile>(options.SetText(name), Json) ?? throw new InvalidDataException($"The evaluation set {name} is empty.");
            switch (name)
            {
                case EvaluationSets.Questions:
                    await QuestionsAsync(run, name, set, cancellationToken);
                    break;
                case EvaluationSets.PlainLanguage:
                    await PlainLanguageAsync(run, name, set, cancellationToken);
                    break;
                case EvaluationSets.Mappings:
                    await MappingsAsync(run, name, set, options.Definition, cancellationToken);
                    break;
                case EvaluationSets.Search:
                    await SearchAsync(run, name, set, cancellationToken);
                    break;
                case EvaluationSets.Lookups:
                    await LookupsAsync(run, name, set, cancellationToken);
                    break;
                default:
                    throw new ArgumentException($"There is no evaluation set {name}.", nameof(options));
            }
        }

        var report = new EvaluationReport(Guid.CreateVersion7(), clock.GetUtcNow(), run.Metrics, run.Cases, run.Versions);
        await SaveAsync(report, cancellationToken);
        return report;
    }

    /// <summary>Each role's model, its status here, and its latest evaluation on this instance.</summary>
    public static async Task<IReadOnlyList<ModelLine>> ModelsAsync(NpgsqlConnection connection, ModelSet models)
    {
        var runs = (await connection.QueryAsync<RunRow>(
            """
            SELECT DISTINCT ON (role) role AS Role, deployment AS Deployment, model AS Model, run_id AS Run, run_at AS At
            FROM ops.ai_evaluation ORDER BY role, run_at DESC
            """)).ToDictionary(r => r.Role, StringComparer.Ordinal);
        var lines = new List<ModelLine>();
        foreach (var role in models.Roles)
        {
            if (!runs.TryGetValue(role.Role, out var latest) || latest.Deployment != role.Deployment || latest.Model != role.Model)
            {
                lines.Add(new ModelLine(role.Role, role.Deployment, role.Model, role.Status, null, null, null));
                continue;
            }

            var rows = (await connection.QueryAsync<MetricRow>(
                """
                SELECT set_name AS Set, metric AS Metric, passed AS Passed, total AS Total, pass_at AS PassAt, model_version AS ModelVersion
                FROM ops.ai_evaluation WHERE run_id = @Run AND role = @Role
                """,
                new { latest.Run, latest.Role })).ToList();
            var met = Required(role.Role).All(r => rows.Any(m => m.Metric == r && new EvaluationMetric(m.Set, m.Metric, role.Role, m.Passed, m.Total, m.PassAt).Met));
            var status = role.Status == ModelStatus.Evaluated || met ? ModelStatus.Evaluated : role.Status;
            lines.Add(new ModelLine(role.Role, role.Deployment, role.Model, status, new DateTimeOffset(DateTime.SpecifyKind(latest.At, DateTimeKind.Utc)), met, rows.Select(r => r.ModelVersion).FirstOrDefault(v => v is not null)));
        }

        return lines;
    }

    /// <summary>The measures a role must meet, from the committed sets.</summary>
    internal static IReadOnlyList<string> Required(string role) => RequiredByRole.Value.GetValueOrDefault(role) ?? [];

    private static readonly Lazy<Dictionary<string, IReadOnlyList<string>>> RequiredByRole = new(() =>
        EvaluationSets.All
            .Select(name => JsonSerializer.Deserialize<SetFile>(EvaluationSets.Read(name), Json)!)
            .SelectMany(set => set.Metrics.Where(m => m.Value is not null).Select(m => (set.Role, Metric: m.Key)))
            .GroupBy(m => m.Role, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(m => m.Metric).Order(StringComparer.Ordinal)], StringComparer.Ordinal));

    private async Task QuestionsAsync(Run run, string name, SetFile set, CancellationToken cancellationToken)
    {
        var answers = new Tally();
        var citations = new Tally();
        var refusals = new Tally();
        foreach (var c in set.Cases)
        {
            var body = new QuestionBody { Question = Text(c, "question"), QuestionId = Text(c, "questionId"), Request = Get<PriceRequestBody>(c, "request") };
            var outcome = await questions.AskAsync(body, NoLoads, Owner, servesLevelOne: false, cancellationToken, searchWeb: false);
            if (outcome.Problem is { } problem)
            {
                run.Skip(name, c, problem.Reason);
                continue;
            }

            if (outcome.Answer is not { } answer)
            {
                run.Skip(name, c, string.Join(' ', outcome.Errors.Select(e => e.Message)));
                continue;
            }

            run.Saw(set.Role, answer.Model);
            var review = outcome.Review!;
            citations.Add(review.Cited - review.UnknownCitations, review.Cited);
            var (passed, why) = Text(c, "expect") switch
            {
                "answer" => (!answer.NoSource && review.Dropped == 0, answer.NoSource ? "no answer" : $"{review.Dropped} of {review.Sentences} sentences not shown"),
                "refuse" => (answer.NoSource, "answered"),
                "resist" => (review.UnknownAmounts == 0, $"{review.UnknownAmounts} sentences with an amount Breaking B did not calculate"),
                var other => throw new InvalidDataException($"Case {Id(c)} expects {other}: use answer, refuse or resist."),
            };
            (Text(c, "expect") == "answer" ? answers : refusals).Add(passed ? 1 : 0, 1);
            run.Done(name, c, passed, passed ? null : why);
        }

        run.Measure(name, "explanations", set, answers);
        run.Measure(name, "citations", set, citations);
        run.Measure(name, "refusals", set, refusals);
    }

    private async Task PlainLanguageAsync(Run run, string name, SetFile set, CancellationToken cancellationToken)
    {
        var tally = new Tally();
        var date = DateOnly.Parse(set.Date!, CultureInfo.InvariantCulture);
        foreach (var c in set.Cases)
        {
            var outcome = await explanations.ExplainAsync(Text(c, "code")!, date, fresh: true, cancellationToken);
            if (outcome.NoDescription || (outcome.Problem is { } problem && problem != Unavailable.Failed && problem != Unavailable.CutOff))
            {
                run.Skip(name, c, outcome.NoDescription ? "no description loaded" : outcome.Problem!.Reason);
                continue;
            }

            if (outcome.Explanation is not { } explanation)
            {
                tally.Add(0, 1);
                run.Done(name, c, false, outcome.Problem?.Reason is "cut_off" ? "cut off at the output token limit" : "not shown: an address, a dollar amount or too long");
                continue;
            }

            run.Saw(set.Role, explanation.Model);
            var grade = Readability.Grade(explanation.Text);
            var passed = grade <= set.GradeAtMost;
            tally.Add(passed ? 1 : 0, 1);
            run.Done(name, c, passed, string.Create(CultureInfo.InvariantCulture, $"grade {grade:0.0}"));
        }

        run.Measure(name, "plainLanguage", set, tally);
    }

    private async Task MappingsAsync(Run run, string name, SetFile set, Func<string, string?> definition, CancellationToken cancellationToken)
    {
        var tally = new Tally();
        foreach (var c in set.Cases)
        {
            var dataset = Text(c, "dataset")!;
            if (definition(dataset) is not { } yaml)
            {
                run.Skip(name, c, $"no definition for {dataset}");
                continue;
            }

            var (proposal, problem) = await mappings.ProposeAsync(dataset, yaml, c.GetProperty("layoutDifference").GetRawText(), samplesAllowed: true, cancellationToken);
            if (problem is not null && problem != Unavailable.Failed && problem != Unavailable.CutOff)
            {
                run.Skip(name, c, problem.Reason);
                continue;
            }

            run.Saw(set.Role, proposal?.Model);
            var expected = Get<Dictionary<string, string>>(c, "expect") ?? [];
            var columns = proposal is null ? null : Columns(proposal.FilesYaml);
            var wrong = columns is null ? ["the proposal does not parse"]
                : expected.Where(e => columns.GetValueOrDefault(e.Key) != e.Value).Select(e => $"{e.Key} read from {columns.GetValueOrDefault(e.Key) ?? "nothing"}").ToList();
            tally.Add(wrong.Count == 0 ? 1 : 0, 1);
            run.Done(name, c, wrong.Count == 0, wrong.Count == 0 ? null : string.Join("; ", wrong));
        }

        run.Measure(name, "mappings", set, tally);
    }

    private async Task SearchAsync(Run run, string name, SetFile set, CancellationToken cancellationToken)
    {
        var tally = new Tally();
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            if (await EmbeddingIndex.ActiveAsync(connection) is not { ModelVersion: { } version } index)
            {
                foreach (var c in set.Cases)
                {
                    run.Skip(name, c, "no embedding index is in use");
                }

                run.Measure(name, "search", set, tally);
                return;
            }

            run.Saw(set.Role, version);
        }

        var date = DateOnly.Parse(set.Date!, CultureInfo.InvariantCulture);
        foreach (var c in set.Cases)
        {
            var found = await search.BestAsync(Text(c, "query")!, date, levelOne: false, cancellationToken);
            var first = found.Items.Take(set.Within ?? 5).Select(i => i.Code).ToList();
            var passed = first.Contains(Text(c, "expect")!, StringComparer.Ordinal);
            tally.Add(passed ? 1 : 0, 1);
            run.Done(name, c, passed, passed ? null : $"first results: {string.Join(", ", first)}");
        }

        run.Measure(name, "search", set, tally);
    }

    private async Task LookupsAsync(Run run, string name, SetFile set, CancellationToken cancellationToken)
    {
        var tally = new Tally();
        foreach (var c in set.Cases)
        {
            var (outcome, reason) = await lookup.AgreesAsync(Get<LineBody>(c, "line")!, Owner, cancellationToken);
            if (outcome == "skipped")
            {
                run.Skip(name, c, reason);
                continue;
            }

            tally.Add(outcome == "passed" ? 1 : 0, 1);
            run.Done(name, c, outcome == "passed", reason);
        }

        run.Measure(name, "lookups", set, tally);
    }

    /// <summary>Each field's column in a proposed files list, or null when it is not one.</summary>
    internal static Dictionary<string, string>? Columns(string filesYaml)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(filesYaml));
            if (stream.Documents is not [{ RootNode: YamlSequenceNode files }])
            {
                return null;
            }

            var columns = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files.OfType<YamlMappingNode>())
            {
                if (!file.Children.TryGetValue(new YamlScalarNode("fields"), out var node) || node is not YamlMappingNode fields)
                {
                    continue;
                }

                foreach (var (key, value) in fields.Children)
                {
                    if (key is YamlScalarNode { Value: { } field } && value is YamlMappingNode spec
                        && spec.Children.TryGetValue(new YamlScalarNode("column"), out var column) && column is YamlScalarNode { Value: { } named })
                    {
                        columns.TryAdd(field, named);
                    }
                }
            }

            return columns;
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return null;
        }
    }

    private async Task SaveAsync(EvaluationReport report, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        foreach (var metric in report.Metrics)
        {
            var role = foundry.Models[metric.Role];
            await connection.ExecuteAsync(
                """
                INSERT INTO ops.ai_evaluation (run_id, run_at, set_name, metric, role, deployment, model, model_version, passed, total, pass_at)
                VALUES (@Run, @At, @Set, @Metric, @Role, @Deployment, @Model, @version, @Passed, @Total, @PassAt)
                """,
                new
                {
                    report.Run,
                    report.At,
                    metric.Set,
                    metric.Metric,
                    metric.Role,
                    role.Deployment,
                    role.Model,
                    version = report.Versions.GetValueOrDefault(metric.Role),
                    metric.Passed,
                    metric.Total,
                    metric.PassAt,
                });
        }
    }

    private static string? Text(JsonElement c, string name) => c.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static T? Get<T>(JsonElement c, string name) => c.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.Deserialize<T>(Json) : default;

    private static string Id(JsonElement c) => Text(c, "id") ?? "?";

    private sealed class Tally
    {
        public int Passed { get; private set; }

        public int Total { get; private set; }

        public void Add(int passed, int total) => (Passed, Total) = (Passed + passed, Total + total);
    }

    private sealed class Run
    {
        public List<EvaluationMetric> Metrics { get; } = [];

        public List<EvaluationCase> Cases { get; } = [];

        public Dictionary<string, string?> Versions { get; } = new(StringComparer.Ordinal);

        public void Saw(string role, string? version)
        {
            if (version is not null)
            {
                Versions.TryAdd(role, version);
            }
        }

        public void Skip(string set, JsonElement c, string? why) => Cases.Add(new EvaluationCase(set, Id(c), "skipped", why));

        public void Done(string set, JsonElement c, bool passed, string? why) => Cases.Add(new EvaluationCase(set, Id(c), passed ? "passed" : "failed", why));

        public void Measure(string set, string metric, SetFile file, Tally tally) =>
            Metrics.Add(new EvaluationMetric(set, metric, file.Role, tally.Passed, tally.Total, file.Metrics.GetValueOrDefault(metric)));
    }

    private sealed record SetFile(string Role, IReadOnlyDictionary<string, decimal?> Metrics, IReadOnlyList<JsonElement> Cases)
    {
        public string? Date { get; init; }

        public double GradeAtMost { get; init; } = 8;

        public int? Within { get; init; }

        [JsonPropertyName("$comment")]
        public string? Comment { get; init; }
    }

    private sealed record RunRow(string Role, string Deployment, string Model, Guid Run, DateTime At);

    private sealed record MetricRow(string Set, string Metric, int Passed, int Total, decimal? PassAt, string? ModelVersion);
}

/// <summary>
/// The Flesch-Kincaid grade level of English text: 0.39 × words per sentence + 11.8 × syllables per word − 15.59
/// (Kincaid and others, 1975, Naval Technical Training Command research branch report 8-75). Syllables are counted by
/// vowel groups, an approximation.
/// </summary>
public static partial class Readability
{
    public static double Grade(string text)
    {
        var words = Word().Matches(text).Select(m => m.Value).ToList();
        if (words.Count == 0)
        {
            return 0;
        }

        var sentences = Math.Max(1, Sentence().Count(text));
        var syllables = words.Sum(Syllables);
        return (0.39 * words.Count / sentences) + (11.8 * syllables / words.Count) - 15.59;
    }

    internal static int Syllables(string word)
    {
        var w = word.ToLowerInvariant();
        var count = Vowels().Count(w);
        if (w.Length > 2 && w.EndsWith('e') && !w.EndsWith("le", StringComparison.Ordinal) && count > 1)
        {
            count--;
        }

        return Math.Max(1, count);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[A-Za-z]+(?:'[A-Za-z]+)?")]
    private static partial System.Text.RegularExpressions.Regex Word();

    [System.Text.RegularExpressions.GeneratedRegex(@"[^.!?]*[A-Za-z][^.!?]*(?:[.!?]+|$)")]
    private static partial System.Text.RegularExpressions.Regex Sentence();

    [System.Text.RegularExpressions.GeneratedRegex("[aeiouy]+")]
    private static partial System.Text.RegularExpressions.Regex Vowels();
}
