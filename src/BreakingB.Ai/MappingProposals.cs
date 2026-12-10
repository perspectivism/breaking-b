using System.Text.Json;
using System.Text.Json.Nodes;
using BreakingB.Engine;

namespace BreakingB.Ai;

/// <summary>A proposed <c>files</c> list for a source definition, with what the model was unsure of.</summary>
public sealed record MappingProposal(string FilesYaml, IReadOnlyList<string> Notes, string? Model);

/// <summary>
/// Dataset adaptation (AI-05): when a release is held because its layout changed, Foundry proposes how to read the new
/// file, as a declarative mapping, never code. The caller splices it into the definition in use, which keeps its sources
/// and terms, then saves it for an Admin and tries it on the held release; nothing is published without approval.
/// </summary>
public sealed class MappingProposals(Gate gate)
{
    public const string Feature = "propose_mapping";
    public const string PromptVersion = "propose-mapping-1";

    private const int MostNotes = 10;
    private const int LongestNote = 300;

    private const string Instructions =
        """
        You propose how Breaking B reads a CMS file whose layout changed. You get the source definition in use, as YAML,
        and the layout difference: fields the definition expects that the file lacks (missing), columns the file has that
        the definition does not expect (unexpected), sample values by column, and the types they look like. Return the
        definition's new "files" list as YAML in exactly the same form as the one in use, mapping each field to a column the
        file has. Never name a column that is not in the layout difference or the definition. Change nothing else. Put
        anything you are unsure of in notes, one short sentence each.
        """;

    private static readonly AiSchema Schema = new("mapping", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["files", "notes"],
          "properties": {
            "files": { "type": "string" },
            "notes": { "type": "array", "items": { "type": "string" } }
          }
        }
        """));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Asks for a proposal. <paramref name="samplesAllowed"/> is false when the file's terms need a license: then no
    /// sample value is sent. Values shaped like Level I codes are never sent (CPT-05).
    /// </summary>
    public async Task<(MappingProposal? Proposal, Unavailable? Problem)> ProposeAsync(
        string title, string definitionYaml, string layoutDiffJson, bool samplesAllowed, CancellationToken cancellationToken)
    {
        var request = new AiRequest(
            Feature, ModelRoles.Proposals, PromptVersion, Instructions,
            [new AiPart("dataset", title), new AiPart("definition", definitionYaml), new AiPart("layoutDifference", Permitted(layoutDiffJson, samplesAllowed)) { Document = true }])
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

        if (reply?.Files is not { Length: > 0 } files)
        {
            return (null, Unavailable.Failed);
        }

        var notes = (reply.Notes ?? [])
            .Select(n => string.Join(' ', n.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(n => n.Length > 0)
            .Select(n => n.Length > LongestNote ? n[..LongestNote] : n)
            .Take(MostNotes)
            .ToList();
        return (new MappingProposal(files, notes, outcome.Reply!.Model), null);
    }

    /// <summary>The layout difference with only the samples that may be sent.</summary>
    internal static string Permitted(string layoutDiffJson, bool samplesAllowed)
    {
        var diff = JsonNode.Parse(layoutDiffJson)?.AsObject() ?? throw new InvalidDataException("The layout difference is not an object.");
        if (diff["samples"] is JsonObject samples)
        {
            foreach (var (column, values) in samples.ToList())
            {
                samples[column] = samplesAllowed && values is JsonArray list
                    ? new JsonArray([.. list.Select(v => v?.GetValue<string>()).Where(v => v is not null && !CodeShape.MayQuoteLevelOne(v)).Select(v => (JsonNode)JsonValue.Create(v)!)])
                    : new JsonArray();
            }
        }

        return diff.ToJsonString(Json);
    }

    private sealed record Reply(string? Files, IReadOnlyList<string>? Notes);
}
