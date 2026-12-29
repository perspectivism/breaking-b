using System.Text.Json;

namespace BreakingB.Ai;

/// <summary>Who the instance signs in to Foundry as, and whether that is the configured runtime identity (DS-18).</summary>
public sealed record SignedIn(
    [property: System.ComponentModel.Description("notConnected, signedOut, matches, differs, unknown (the object ID could not be read) or noRuntimeIdentity (none is configured, as in Azure).")]
    string State,
    [property: System.ComponentModel.Description("The object ID the instance signs in as.")] string? ObjectId,
    [property: System.ComponentModel.Description("The runtime identity's object ID, as configured.")] string? RuntimeObjectId)
{
    public const string NotConnected = "notConnected";
    public const string SignedOut = "signedOut";
    public const string Matches = "matches";
    public const string Differs = "differs";
    public const string Unknown = "unknown";
    public const string NoRuntimeIdentity = "noRuntimeIdentity";

    /// <summary>What is wrong with the identity, or null: only a configured runtime identity can be wrong.</summary>
    public string? Problem =>
        RuntimeObjectId is null ? null
        : State == Unknown ? $"The signed-in account's object ID could not be read, so it was not compared with the runtime identity {RuntimeObjectId}."
        : State == Differs ? $"Signed in as object ID {ObjectId}, not the runtime identity {RuntimeObjectId} that holds the Foundry User role. Sign in again as the runtime identity."
        : null;
}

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

        var signedIn = await foundry.SignedInAsync(cancellationToken);
        if (signedIn.State == SignedIn.SignedOut)
        {
            return new ConnectionReport(Unavailable.SignedOut, null, null, []);
        }

        var checks = new List<RoleCheck>();
        foreach (var role in foundry.Models.Roles)
        {
            checks.Add(role.Role == ModelRoles.Embeddings ? await EmbedAsync(role, cancellationToken) : await AskAsync(role, cancellationToken));
        }

        return new ConnectionReport(null, signedIn.ObjectId, signedIn.Problem, checks);
    }

    private async Task<RoleCheck> EmbedAsync(RoleModel role, CancellationToken cancellationToken)
    {
        var outcome = await gate.EmbedAsync(new EmbedRequest(Feature, [Text]) { Check = true }, cancellationToken);
        if (outcome.Problem is { } problem)
        {
            return new RoleCheck(role.Role, role.Deployment, null, Why(role, problem, outcome.Detail));
        }

        var size = outcome.Result!.Vectors is [var vector] ? vector.Length : -1;
        return new RoleCheck(role.Role, role.Deployment, outcome.Result.Model,
            size < 1 ? "It did not return one vector."
            : role.Dimensions is { } wanted && size != wanted ? $"It returned {size} dimensions, not the {wanted} the index uses."
            : null);
    }

    // What the operator can act on: the message users see names no deployment and not what Foundry answered.
    private static string Why(RoleModel role, Unavailable problem, string? detail)
    {
        var why = problem == Unavailable.NoDeployment ? $"Foundry has no deployment named {role.Deployment}. Deploy it, or run ai-setup.sh (deploy.sh on Azure) again to use another."
            : problem == Unavailable.Failed && detail is not null ? "It gave no answer."
            : problem.Message;
        return detail is null ? why : $"{why} {detail}";
    }

    private async Task<RoleCheck> AskAsync(RoleModel role, CancellationToken cancellationToken)
    {
        var outcome = await gate.AskAsync(
            new AiRequest(Feature, role.Role, PromptVersion, "Set ok to true.", [new AiPart("check", Text)]) { Schema = Schema, Check = true },
            cancellationToken);
        if (outcome.Problem is { } problem)
        {
            return new RoleCheck(role.Role, role.Deployment, null, Why(role, problem, outcome.Detail));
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
