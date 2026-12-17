using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>One thing a changed passage may mean for the rules, for an Admin to review (AI-06).</summary>
public sealed record PolicyFinding(
    [property: Description("The changed passage, with its place in the document.")] PolicyPassage Passage,
    [property: Description("A rule from GET /api/v1/rule-coverage, or null when none fits.")] string? Rule,
    [property: Description("mayAffect, noEffect or unclear.")] string Effect,
    [property: Description("What changed, in the model's words: a proposal, never applied.")] string Change,
    [property: Description("A regression test to write; its expected values come from CMS sources, never from here.")] string? Test);

public sealed record PolicyPassage(int Ordinal, string? Section, string? Heading, int FirstPage, int LastPage, string Url);

public sealed record PolicyAnalysisBody(
    Guid Id,
    string Document,
    string Title,
    Guid DocumentVersionId,
    Guid? PreviousVersionId,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    string? Model,
    string PromptVersion,
    [property: Description("Changed passages sent; at most 8 a run.")] int Passages,
    [property: Description("Changed passages not sent: with Level I content, or beyond the 8.")] int PassagesLeftOut,
    string Summary,
    IReadOnlyList<PolicyFinding> Findings,
    DateTimeOffset? DismissedAt,
    string? DismissedBy);

/// <summary>A document Breaking B keeps, and whether its newest version changed passages that can be analyzed.</summary>
public sealed record DocumentBody(string Id, string Title, Guid? VersionId, DateTimeOffset? RetrievedAt, bool HasPrevious, int ChangedPassages);

/// <summary>
/// Policy change analysis (AI-06): Foundry reads the passages of a CMS document that changed since its previous version,
/// with the list of rules Breaking B applies, and says which rules they may affect and what test to write. The result is
/// kept for review and never changes a rule, an amount or a test.
/// </summary>
public sealed partial class PolicyAnalyses(NpgsqlDataSource database, Gate gate, TimeProvider clock)
{
    public const string Feature = "policy_analysis";
    public const string PromptVersion = "policy-analysis-1";

    /// <summary>The most changed passages one run sends.</summary>
    public const int MostPassages = 8;

    private const int Longest = 1000;

    private static readonly string[] Effects = ["mayAffect", "noEffect", "unclear"];

    private const string Instructions =
        """
        You review passages of a CMS document that changed since its previous version, for Breaking B, which estimates
        Medicare Part B payments with the rules listed. For each passage, say whether the change may affect one of the
        listed rules (mayAffect), does not (noEffect), or is unclear. Name a rule only by an ID from the list, or null.
        Describe the change in one or two plain sentences, and, when it may affect a rule, the regression test a person
        should write, without expected amounts. Summarize the whole change in at most three sentences. Never write a web
        address. These are proposals for review; nothing you say is applied.
        """;

    private static readonly AiSchema Schema = new("policy_analysis", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["summary", "findings"],
          "properties": {
            "summary": { "type": "string" },
            "findings": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["passage", "rule", "effect", "change", "test"],
                "properties": {
                  "passage": { "type": "string" },
                  "rule": { "type": ["string", "null"] },
                  "effect": { "type": "string", "enum": ["mayAffect", "noEffect", "unclear"] },
                  "change": { "type": "string" },
                  "test": { "type": ["string", "null"] }
                }
              }
            }
          }
        }
        """));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Documents and how many passages of their newest version changed.</summary>
    public async Task<IReadOnlyList<DocumentBody>> DocumentsAsync()
    {
        await using var connection = await database.OpenConnectionAsync();
        var rows = await connection.QueryAsync<DocumentRow>(
            """
            SELECT d.id, d.title, v.id AS VersionId, v.retrieved_at AS RetrievedAt, p.id IS NOT NULL AS HasPrevious,
              (SELECT count(*)::int FROM search.document_chunk c
               WHERE c.version_id = v.id AND p.id IS NOT NULL
                 AND NOT EXISTS (SELECT FROM search.document_chunk o WHERE o.version_id = p.id AND o.text IS NOT DISTINCT FROM c.text AND c.text IS NOT NULL)) AS ChangedPassages
            FROM release.document d
              LEFT JOIN release.document_version v ON v.document_id = d.id AND v.replaced_at IS NULL
              LEFT JOIN LATERAL (SELECT id FROM release.document_version x WHERE x.document_id = d.id AND x.replaced_at IS NOT NULL ORDER BY x.replaced_at DESC LIMIT 1) p ON true
            ORDER BY d.id
            """);
        return [.. rows.Select(r => new DocumentBody(r.Id, r.Title, r.VersionId, r.RetrievedAt is { } at ? Utc(at) : null, r.HasPrevious, r.ChangedPassages))];
    }

    /// <summary>Analyses, newest first.</summary>
    public async Task<IReadOnlyList<PolicyAnalysisBody>> ListAsync()
    {
        await using var connection = await database.OpenConnectionAsync();
        var rows = await connection.QueryAsync<Row>(
            """
            SELECT a.id, v.document_id AS Document, d.title, a.document_version_id AS DocumentVersionId, a.previous_version_id AS PreviousVersionId,
              a.created_at AS CreatedAt, a.created_by AS CreatedBy, a.model_version AS Model, a.prompt_version AS PromptVersion,
              a.passages, a.passages_left_out AS PassagesLeftOut, a.summary, a.findings::text AS Findings, a.dismissed_at AS DismissedAt, a.dismissed_by AS DismissedBy
            FROM ops.policy_analysis a JOIN release.document_version v ON v.id = a.document_version_id JOIN release.document d ON d.id = v.document_id
            ORDER BY a.created_at DESC, a.id DESC
            """);
        return [.. rows.Select(r => new PolicyAnalysisBody(
            r.Id, r.Document, r.Title, r.DocumentVersionId, r.PreviousVersionId, Utc(r.CreatedAt), r.CreatedBy, r.Model, r.PromptVersion,
            r.Passages, r.PassagesLeftOut, r.Summary, JsonSerializer.Deserialize<List<PolicyFinding>>(r.Findings, Json) ?? [],
            r.DismissedAt is { } at ? Utc(at) : null, r.DismissedBy))];
    }

    /// <summary>
    /// Analyzes the newest version of a document against the one it replaced. Throws <see cref="InvalidDataException"/>
    /// when there is nothing to analyze.
    /// </summary>
    public async Task<(PolicyAnalysisBody? Analysis, Unavailable? Problem)> AnalyzeAsync(string document, string actor, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var versions = await connection.QuerySingleOrDefaultAsync<(Guid Current, Guid? Previous)?>(
            """
            SELECT v.id, (SELECT x.id FROM release.document_version x WHERE x.document_id = v.document_id AND x.replaced_at IS NOT NULL ORDER BY x.replaced_at DESC LIMIT 1)
            FROM release.document_version v WHERE v.document_id = @document AND v.replaced_at IS NULL
            """,
            new { document }) ?? throw new InvalidDataException("Breaking B keeps no version of that document.");
        if (versions.Previous is not { } previous)
        {
            throw new InvalidDataException("The document has no earlier version, so nothing changed.");
        }

        var changed = (await connection.QueryAsync<ChangedRow>(
            $"""
            SELECT c.ordinal, c.section, c.heading, c.first_page AS FirstPage, c.last_page AS LastPage, v.url, c.text, c.level_one AS LevelOne, {DocumentSearch.Sendable} AS Sendable
            FROM search.document_chunk c JOIN release.document_version v ON v.id = c.version_id
            WHERE c.version_id = @current
              AND NOT EXISTS (SELECT FROM search.document_chunk o WHERE o.version_id = @previous AND o.text IS NOT DISTINCT FROM c.text AND c.text IS NOT NULL)
            ORDER BY c.ordinal
            """,
            new { current = versions.Current, previous, levelOne = false })).ToList();

        // Passages that may hold Level I content are not sent: the proposals kept from them have no removal of their own
        // (DOC-02). Nor are those with a dental code without the ADA license (CPT-11).
        var sendable = changed.Where(c => c.Sendable && DocumentSearch.IsCms(c.Url)).Take(MostPassages).ToList();
        if (sendable.Count == 0)
        {
            throw new InvalidDataException("No changed passage can be sent: none changed, or each may hold CPT content.");
        }

        var ids = sendable.Select((c, i) => (Id: $"P{i + 1}", Row: c)).ToDictionary(p => p.Id, p => p.Row);
        var rules = RuleCatalog.All.Values.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => new { r.Id, r.System, r.Name }).ToList();
        var request = new AiRequest(
            Feature, ModelRoles.Proposals, PromptVersion, Instructions,
            [
                new AiPart("passages", JsonSerializer.Serialize(ids.Select(p => new { id = p.Key, section = p.Value.Section, heading = p.Value.Heading, text = p.Value.Text }), Json)) { Document = true },
                new AiPart("rules", JsonSerializer.Serialize(rules, Json)),
            ])
        {
            Schema = Schema,
        };
        var outcome = await gate.AskAsync(request, cancellationToken);
        if (outcome.Problem is { } problem)
        {
            return (null, problem);
        }

        Reply? reply;
        try
        {
            reply = JsonSerializer.Deserialize<Reply>(outcome.Reply!.Text, Json);
        }
        catch (JsonException)
        {
            reply = null;
        }

        if (reply is null || Clean(reply.Summary) is not { } summary)
        {
            return (null, Unavailable.Failed);
        }

        // Only what Breaking B can check is kept: passages it sent, rules it has, and no addresses.
        var findings = (reply.Findings ?? [])
            .Where(f => f.Passage is not null && ids.ContainsKey(f.Passage) && Effects.Contains(f.Effect) && Clean(f.Change) is not null)
            .Select(f =>
            {
                var row = ids[f.Passage!];
                return new PolicyFinding(
                    new PolicyPassage(row.Ordinal, row.Section, row.Heading, row.FirstPage, row.LastPage, row.Url.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? $"{row.Url}#page={row.FirstPage}" : row.Url),
                    f.Rule is not null && RuleCatalog.All.ContainsKey(f.Rule) ? f.Rule : null,
                    f.Effect!,
                    Clean(f.Change)!,
                    Clean(f.Test));
            })
            .ToList();
        var id = await connection.QuerySingleAsync<Guid>(
            """
            WITH saved AS (
              INSERT INTO ops.policy_analysis (document_version_id, previous_version_id, created_by, created_at, model_version, prompt_version, passages, passages_left_out, summary, findings)
              VALUES (@current, @previous, @actor, @now, @model, @PromptVersion, @sent, @left, @summary, @findings::jsonb) RETURNING id),
            audited AS (
              INSERT INTO ops.audit_entry (actor, action, subject) SELECT @actor, 'analyze policy change', @document || ' ' || id FROM saved)
            SELECT id FROM saved
            """,
            new
            {
                current = versions.Current,
                previous,
                actor,
                now = clock.GetUtcNow(),
                model = outcome.Reply!.Model,
                PromptVersion,
                sent = sendable.Count,
                left = changed.Count - sendable.Count,
                summary,
                findings = JsonSerializer.Serialize(findings, Json),
                document,
            });
        return ((await ListAsync()).Single(a => a.Id == id), null);
    }

    /// <summary>Marks an analysis as reviewed and set aside. Throws <see cref="InvalidDataException"/> when there is none open.</summary>
    public async Task DismissAsync(Guid id, string actor)
    {
        await using var connection = await database.OpenConnectionAsync();
        var done = await connection.ExecuteAsync(
            """
            WITH dismissed AS (
              UPDATE ops.policy_analysis SET dismissed_by = @actor, dismissed_at = @now WHERE id = @id AND dismissed_at IS NULL RETURNING id)
            INSERT INTO ops.audit_entry (actor, action, subject) SELECT @actor, 'dismiss policy analysis', id::text FROM dismissed
            """,
            new { id, actor, now = clock.GetUtcNow() });
        if (done == 0)
        {
            throw new InvalidDataException("There is no open analysis with that ID.");
        }
    }

    /// <summary>Model text Breaking B shows: whitespace collapsed, no address, not too long; otherwise null.</summary>
    private static string? Clean(string? text)
    {
        var cleaned = text is null ? "" : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length is > 0 and <= Longest && !Address().IsMatch(cleaned) ? cleaned : null;
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    [GeneratedRegex(@"(?:https?://|www\.)\S+|\b[\w-]+(?:\.[\w-]+)*\.(?:gov|com|org|net|edu|io|us)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    private sealed record DocumentRow(string Id, string Title, Guid? VersionId, DateTime? RetrievedAt, bool HasPrevious, int ChangedPassages);

    private sealed record ChangedRow(int Ordinal, string? Section, string? Heading, int FirstPage, int LastPage, string Url, string? Text, string LevelOne, bool Sendable);

    private sealed record Row(
        Guid Id, string Document, string Title, Guid DocumentVersionId, Guid? PreviousVersionId, DateTime CreatedAt, string CreatedBy, string? Model,
        string PromptVersion, int Passages, int PassagesLeftOut, string Summary, string Findings, DateTime? DismissedAt, string? DismissedBy);

    private sealed record Reply(string? Summary, IReadOnlyList<Finding>? Findings);

    private sealed record Finding(string? Passage, string? Rule, string? Effect, string? Change, string? Test);
}
