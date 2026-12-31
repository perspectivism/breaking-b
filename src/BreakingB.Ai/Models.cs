using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace BreakingB.Ai;

/// <summary>The three model roles, each configured on its own (AI-11).</summary>
public static class ModelRoles
{
    public const string Embeddings = "embeddings";
    public const string Explanations = "explanations";
    public const string Proposals = "proposals";

    public static readonly IReadOnlyList<string> All = [Embeddings, Explanations, Proposals];
}

/// <summary>A model's status (AI-12).</summary>
public static class ModelStatus
{
    /// <summary>An override that passed the capability check but has not been evaluated.</summary>
    public const string Compatible = "compatible";

    /// <summary>Passed the evaluation datasets on a real deployment.</summary>
    public const string Evaluated = "evaluated";

    /// <summary>Phase A's default for a role, not yet evaluated.</summary>
    public const string Provisional = "provisional";
}

/// <summary>A role's committed default, from <c>data/ai/models.json</c>.</summary>
public sealed record RoleDefault(string Model, string Status, IReadOnlyList<string> Needs, int? Dimensions = null);

/// <summary>What a role runs on: its deployment, the model it was deployed from, and that model's status.</summary>
public sealed record RoleModel(string Role, string Deployment, string Model, string Status, IReadOnlyList<string> Needs, int? Dimensions);

/// <summary>The deployment for each role: the committed default, unless the operator overrides it (AI-11).</summary>
public sealed class ModelSet
{
    public const string Section = "Foundry:Roles";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IReadOnlyDictionary<string, RoleModel> _roles;

    private ModelSet(IReadOnlyDictionary<string, RoleModel> roles) => _roles = roles;

    public RoleModel this[string role] => _roles[role];

    public IEnumerable<RoleModel> Roles => ModelRoles.All.Select(r => _roles[r]);

    /// <summary>The model a deployment runs, or the deployment's own name when no role uses it now.</summary>
    public string ModelOf(string deployment) => Roles.FirstOrDefault(r => r.Deployment == deployment)?.Model ?? deployment;

    /// <summary>The committed defaults, read from the file built into the assembly.</summary>
    public static IReadOnlyDictionary<string, RoleDefault> Defaults()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("models.json")!;
        var file = JsonSerializer.Deserialize<ModelFile>(stream, Json) ?? throw new InvalidOperationException("models.json is empty.");
        if (!ModelRoles.All.All(file.Roles.ContainsKey))
        {
            throw new InvalidOperationException($"models.json must define the roles {string.Join(", ", ModelRoles.All)}.");
        }

        return file.Roles;
    }

    /// <summary>
    /// Each role's deployment: <c>Foundry:Roles:{role}:Deployment</c> and <c>:Model</c> when set, otherwise a deployment
    /// named after the default model. An override that names another model is <see cref="ModelStatus.Compatible"/>.
    /// </summary>
    public static ModelSet From(IConfiguration configuration) => From(Defaults(), key => configuration[key]);

    /// <summary>The same, from settings read by their full key, such as <c>Foundry:Roles:embeddings:Model</c>.</summary>
    public static ModelSet From(Func<string, string?> setting) => From(Defaults(), setting);

    public static ModelSet From(IReadOnlyDictionary<string, RoleDefault> defaults, Func<string, string?> setting) =>
        new(ModelRoles.All.ToDictionary(r => r, r =>
        {
            var fallback = defaults[r];
            string? Read(string name) => setting($"{Section}:{r}:{name}");
            var model = Read("Model") is { Length: > 0 } m ? m : fallback.Model;
            var deployment = Read("Deployment") is { Length: > 0 } d ? d : model;
            var status = model == fallback.Model ? fallback.Status : ModelStatus.Compatible;
            var dimensions = model == fallback.Model ? fallback.Dimensions : (int.TryParse(Read("Dimensions"), out var n) ? n : (int?)null);
            return new RoleModel(r, deployment, model, status, fallback.Needs, dimensions);
        }));

    private sealed record ModelFile(IReadOnlyDictionary<string, RoleDefault> Roles);
}
