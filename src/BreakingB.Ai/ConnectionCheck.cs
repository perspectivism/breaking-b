using System.Text.Json;

namespace BreakingB.Ai;

/// <summary>One role's check: its deployment, the model version Foundry reported, and what failed, if anything.</summary>
public sealed record RoleCheck(string Role, string Deployment, string? ModelVersion, string? Problem);

/// <summary>
/// The connection check's result: why no call could be made, if so; the object ID the instance signs in as, and
/// whether it is the configured runtime identity; and each role's check.
/// </summary>
public sealed record ConnectionReport(Unavailable? Problem, string? ObjectId, string? IdentityProblem, IReadOnlyList<RoleCheck> Roles)
{
    public bool Available => Problem is null && IdentityProblem is null && Roles.All(r => r.Problem is null);
}

/// <summary>
/// The operator's check that the instance can reach Foundry as the runtime identity and that each role's deployment
/// does what the role needs (AI-10 step 7, AI-11): the embeddings deployment returns one vector of the configured size,
/// and the explanations and proposals deployments return structured output that follows a schema. It sends one fixed
/// sentence and nothing else, through the gate and its ledger, also while AI is still off on the instance.
/// </summary>
public sealed class ConnectionCheck(Gate gate, Foundry foundry)
{
    public const string Feature = "check";
    public const string PromptVersion = "check-1";
    public const string Text = "Breaking B connection check.";

    private static readonly AiSchema Schema = new("check", BinaryData.FromString(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["ok"],
          "properties": { "ok": { "type": "boolean" } }
        }
        """));

    public async Task<ConnectionReport> RunAsync(CancellationToken cancellationToken)
    {
        if (foundry.Problem() is { } problem)
        {
            return new ConnectionReport(problem, null, null, []);
        }

        string? objectId;
        try
        {
            objectId = await foundry.ObjectIdAsync(cancellationToken);
        }
        catch (Azure.Identity.AuthenticationFailedException)
        {
            return new ConnectionReport(Unavailable.SignedOut, null, null, []);
        }

        var identityProblem =
            foundry.RuntimeObjectId is not { Length: > 0 } wanted ? null
            : objectId is null ? $"The signed-in account's object ID could not be read, so it was not compared with the runtime identity {wanted}."
            : string.Equals(objectId, wanted, StringComparison.OrdinalIgnoreCase) ? null
            : $"Signed in as object ID {objectId}, not the runtime identity {wanted} that holds the Foundry User role. Sign in again as the runtime identity.";

        var checks = new List<RoleCheck>();
        foreach (var role in foundry.Models.Roles)
        {
            checks.Add(role.Role == ModelRoles.Embeddings ? await EmbedAsync(role, cancellationToken) : await AskAsync(role, cancellationToken));
        }

        return new ConnectionReport(null, objectId, identityProblem, checks);
    }

    private async Task<RoleCheck> EmbedAsync(RoleModel role, CancellationToken cancellationToken)
    {
        var outcome = await gate.EmbedAsync(new EmbedRequest(Feature, [Text]) { Check = true }, cancellationToken);
        if (outcome.Problem is { } problem)
        {
            return new RoleCheck(role.Role, role.Deployment, null, problem.Message);
        }

        var size = outcome.Result!.Vectors is [var vector] ? vector.Length : -1;
        return new RoleCheck(role.Role, role.Deployment, outcome.Result.Model,
            size < 1 ? "It did not return one vector."
            : role.Dimensions is { } wanted && size != wanted ? $"It returned {size} dimensions, not the {wanted} the index uses."
            : null);
    }

    private async Task<RoleCheck> AskAsync(RoleModel role, CancellationToken cancellationToken)
    {
        var outcome = await gate.AskAsync(
            new AiRequest(Feature, role.Role, PromptVersion, "Set ok to true.", [new AiPart("check", Text)]) { Schema = Schema, Check = true },
            cancellationToken);
        if (outcome.Problem is { } problem)
        {
            return new RoleCheck(role.Role, role.Deployment, null, problem.Message);
        }

        bool ok;
        try
        {
            ok = JsonDocument.Parse(outcome.Reply!.Text).RootElement is { ValueKind: JsonValueKind.Object } root
                && root.TryGetProperty("ok", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            ok = false;
        }

        return new RoleCheck(role.Role, role.Deployment, outcome.Reply!.Model, ok ? null : "It did not return structured output that follows the schema.");
    }
}
