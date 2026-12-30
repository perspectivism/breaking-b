using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

public sealed record ExplainCodeBody
{
    [Description("A HCPCS code.")]
    public string Code { get; init; } = string.Empty;

    [Description("The date of service whose description to explain; today when left out.")]
    public DateOnly? Date { get; init; }
}

/// <summary>A plain-language explanation beside the description it explains, whose source stays visible (AI-14, EXP-09).</summary>
public sealed record ExplainCodeResponse
{
    [Description("Always \"AI explanation\".")]
    public required string Label { get; init; }

    public required string Code { get; init; }

    public required string Text { get; init; }

    [Description("The description explained, unchanged.")]
    public required string Original { get; init; }

    [Description("long, medium or short.")]
    public required string OriginalType { get; init; }

    [Description("Who published the original: CMS; AMA for one from a CPT file an Admin uploaded; ADA for a dental code's.")]
    public required string OriginalPublisher { get; init; }

    [Description("Where the original came from.")]
    public required SourceBody Source { get; init; }

    [Description("True when the explanation was written earlier for this code, description and release.")]
    public required bool Cached { get; init; }

    public string? Model { get; init; }

    public required string PromptVersion { get; init; }
}

/// <summary>An explanation, or why there is none: no description loaded, or AI unavailable.</summary>
public sealed record ExplainOutcome(ExplainCodeResponse? Explanation, bool NoDescription, Unavailable? Problem);

/// <summary>
/// Explain in plain language (AI-14, ADR 0081). Foundry says what the service is and usually for, from the loaded
/// description and general medical knowledge; the result never replaces the description or becomes one (OBJ-06). Each explanation is kept per code, description, release and prompt version, so it is written once.
/// </summary>
public sealed partial class CodeExplanations(NpgsqlDataSource database, Gate gate, Foundry foundry, TimeProvider clock)
{
    public const string Feature = "explain_code";
    public const string PromptVersion = "explain-code-2";
    public const string Label = "AI explanation";

    /// <summary>The longest explanation kept; a longer reply is not one.</summary>
    public const int Longest = 600;

    private const string Instructions =
        """
        Explain one HCPCS code to someone who bills for it but was not there, in two or three short sentences of everyday
        words. Say what is done or supplied, to which part of the body, and what it is usually for. Start from the
        description, and use general medical knowledge for what its clipped words leave out; spelling out its
        abbreviations is not enough.
        Only when the description itself says how the code is counted, such as each, additional or a number of minutes, say
        what one of it stands for, and that an additional one goes with another code. Otherwise say nothing about units.
        When you are not certain what a word of the description means, name the word and say that it is unclear; never guess.
        Use your own words: never recite an official description from memory. Say nothing about prices, payment, coverage,
        modifiers or how to bill. Never write a web address.
        """;

    private static readonly AiSchema Schema = new("explanation", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["text"],
          "properties": { "text": { "type": "string" } }
        }
        """));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<ExplainOutcome> ExplainAsync(string code, DateOnly date, CancellationToken cancellationToken) =>
        ExplainAsync(code, date, fresh: false, cancellationToken);

    /// <summary>
    /// <paramref name="fresh"/> asks the model even when an explanation is kept, and keeps nothing: the evaluation
    /// measures the deployment in use, not an earlier one (AI-08).
    /// </summary>
    internal async Task<ExplainOutcome> ExplainAsync(string code, DateOnly date, bool fresh, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        if (!(await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key)).Enabled)
        {
            return new ExplainOutcome(null, false, Unavailable.Off);
        }

        // The description shown first: that of the uploaded edition for the date when it has the code, else CMS's (DESC-01, ADR 0068).
        var row = await connection.QueryFirstOrDefaultAsync<DescriptionRow>(
            $"""
            WITH edition AS ({BreakingB.Catalog.SearchService.EditionSql})
            SELECT c.code, coalesce(c.long_description, c.short_description) AS Text, CASE WHEN c.long_description IS NOT NULL THEN 'long' ELSE 'short' END AS Type,
              'CMS' AS Publisher, NULL::uuid AS UploadId,
              c.release_id AS ReleaseId, rel.name AS ReleaseName, c.artifact_id AS ArtifactId, c.source_member AS Member, c.source_row AS Row,
              'hcpcs' AS Dataset, CASE WHEN c.long_description IS NOT NULL THEN 'long_description' ELSE 'short_description' END AS Field
            FROM ref.hcpcs_code c
              JOIN release.active_releases() r ON r.id = c.release_id AND r.serves @> @date::date
              JOIN release.release rel ON rel.id = c.release_id
            WHERE r.dataset_id = 'hcpcs' AND c.code = @code AND c.service_dates @> @date::date
              AND coalesce(c.long_description, c.short_description) IS NOT NULL
            UNION ALL
            -- A dental code's description is the ADA's, read from CMS's relative value file only while an Admin holds
            -- the ADA license (CPT-11); it is not in CMS's HCPCS file.
            (SELECT d.code, d.description, 'short', 'ADA', NULL::uuid, d.release_id, rel.name, d.artifact_id, d.source_member, d.source_row,
              'physician-fee-schedule', 'description'
            FROM ref.dental_description d
              JOIN release.active_releases() r ON r.id = d.release_id AND r.serves @> @date::date
              JOIN release.release rel ON rel.id = d.release_id
            WHERE r.dataset_id = 'physician-fee-schedule' AND d.code = @code AND d.service_dates @> @date::date
              AND d.description IS NOT NULL AND (SELECT enabled FROM release.dental_content)
            ORDER BY rel.name DESC, d.modifier = '' DESC
            LIMIT 1)
            UNION ALL
            (SELECT d.code, d.body, d.type, 'AMA', d.upload_id, NULL::uuid, 'edition ' || u.edition_year, NULL::uuid, u.file_name, NULL::int, NULL, 'description'
            FROM search.cpt_description d JOIN ops.cpt_upload u ON u.id = d.upload_id
            WHERE d.code = @code AND d.upload_id IN (SELECT id FROM edition)
            ORDER BY array_position(ARRAY['long', 'medium', 'short'], d.type), d.upload_id DESC
            LIMIT 1)
            UNION ALL
            (SELECT d.code, coalesce(d.long_description, d.short_description), CASE WHEN d.long_description IS NOT NULL THEN 'long' ELSE 'short' END, 'CMS', NULL::uuid,
              d.release_id, rel.name, d.artifact_id, d.source_member, d.source_row, r.dataset_id,
              CASE WHEN d.long_description IS NOT NULL THEN 'long_description' ELSE 'short_description' END
            FROM ref.level_one_description d
              JOIN release.active_releases() r ON r.id = d.release_id AND r.serves @> @date::date
              JOIN release.release rel ON rel.id = d.release_id
            WHERE r.dataset_id = ANY (@levelOne) AND d.code = @code AND d.service_dates @> @date::date
              AND coalesce(d.long_description, d.short_description) IS NOT NULL
              AND NOT EXISTS (SELECT FROM search.cpt_description WHERE code = @code AND upload_id IN (SELECT id FROM edition))
            ORDER BY d.long_description IS NOT NULL DESC, r.dataset_id DESC, d.modifier
            LIMIT 1)
            """,
            new { code, date, levelOne = BreakingB.Catalog.SearchService.LevelOneDatasets });
        if (row is null)
        {
            return new ExplainOutcome(null, true, null);
        }

        var hash = EmbeddingIndex.Hash(row.Text);
        var cached = await connection.QuerySingleOrDefaultAsync<CachedRow>(
            """
            SELECT text, model_version AS Model FROM search.code_explanation
            WHERE code = @Code AND description_sha256 = @hash AND release_id IS NOT DISTINCT FROM @ReleaseId AND upload_id IS NOT DISTINCT FROM @UploadId AND prompt_version = @PromptVersion
            """,
            new { row.Code, hash, row.ReleaseId, row.UploadId, PromptVersion });
        if (cached is not null && !fresh)
        {
            return new ExplainOutcome(Response(row, cached.Text, cached.Model, true), false, null);
        }

        var outcome = await gate.AskAsync(
            new AiRequest(Feature, ModelRoles.Explanations, PromptVersion, Instructions, [new AiPart("code", row.Code), new AiPart("description", row.Text) { Document = true }])
            {
                LevelOne = CodeShape.IsLevelOne(row.Code),
                Schema = Schema,
            },
            cancellationToken);
        if (outcome.Problem is { } problem)
        {
            return new ExplainOutcome(null, false, problem);
        }

        if (Checked(outcome.Reply!.Text) is not { } text)
        {
            return new ExplainOutcome(null, false, Unavailable.Failed);
        }

        if (fresh)
        {
            return new ExplainOutcome(Response(row, text, outcome.Reply.Model, false), false, null);
        }

        await connection.ExecuteAsync(
            """
            INSERT INTO search.code_explanation (code, description_sha256, release_id, upload_id, prompt_version, deployment, model_version, text, created_at)
            VALUES (@Code, @hash, @ReleaseId, @UploadId, @PromptVersion, @deployment, @model, @text, @now)
            ON CONFLICT DO NOTHING
            """,
            new { row.Code, hash, row.ReleaseId, row.UploadId, PromptVersion, deployment = foundry.Models[ModelRoles.Explanations].Deployment, model = outcome.Reply.Model, text, now = clock.GetUtcNow() });
        return new ExplainOutcome(Response(row, text, outcome.Reply.Model, false), false, null);
    }

    /// <summary>
    /// The reply's text when it is one Breaking B can show: no address, no amount of money, not too long. A sentence about
    /// payment or coverage is left out: only Medicare's own data says that here.
    /// </summary>
    internal static string? Checked(string reply)
    {
        string? text;
        try
        {
            text = JsonSerializer.Deserialize<Reply>(reply, Json)?.Text?.Trim();
        }
        catch (JsonException)
        {
            return null;
        }

        text = text is null ? null : string.Join(' ', Sentence().Split(text).Where(s => !Payment().IsMatch(s))).Trim();
        return text is { Length: > 0 and <= Longest } && !Address().IsMatch(text) && !Questions.Dollars().IsMatch(text) && !Questions.MoneyWords().IsMatch(text) ? text : null;
    }

    private static ExplainCodeResponse Response(DescriptionRow row, string text, string? model, bool cached) => new()
    {
        Label = Label,
        Code = row.Code,
        Text = text,
        Original = row.Text,
        OriginalType = row.Type,
        OriginalPublisher = row.Publisher,
        Source = new SourceBody
        {
            Kind = "file",
            SourceId = row.ArtifactId,
            Dataset = row.Dataset,
            Title = row.UploadId is null ? null : "Uploaded CPT data file",
            Release = row.ReleaseName,
            ReleaseId = row.ReleaseId,
            File = row.Member,
            Row = row.Row,
            Field = row.Field,
        },
        Cached = cached,
        Model = model,
        PromptVersion = PromptVersion,
    };

    [GeneratedRegex(@"(?:https?://|www\.)\S+|\b[\w-]+(?:\.[\w-]+)*\.(?:gov|com|org|net|edu|io|us)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex Sentence();

    [GeneratedRegex(@"\b(?:medicare|medicaid|insur\w+|reimburs\w+|coverage|payments?|pays|paid|copay\w*|deductible)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Payment();

    private sealed record DescriptionRow(
        string Code, string Text, string Type, string Publisher, Guid? UploadId, Guid? ReleaseId, string ReleaseName, Guid? ArtifactId, string Member, int? Row, string? Dataset, string Field);

    private sealed record CachedRow(string Text, string? Model);

    private sealed record Reply(string? Text);
}
