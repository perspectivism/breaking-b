using System.Buffers.Text;
using System.ClientModel.Primitives;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using OpenAI;
using OpenAI.Embeddings;
using OpenAI.Responses;

namespace BreakingB.Ai;

/// <summary>
/// The connection to the Foundry resource (ADR 0012): its endpoint, the credential that signs each call, and the model
/// for each role. Without an endpoint, or without a credential, AI is unavailable and says why.
/// </summary>
public sealed class Foundry
{
    public const string Section = "Foundry";

    /// <summary>The pod's workload identity, in Azure.</summary>
    public const string WorkloadIdentity = "WorkloadIdentity";

    /// <summary>The operator's own sign-in, in a browser or with a device code, on a local instance (ADR 0029).</summary>
    public const string DeviceCode = "DeviceCode";

    private readonly Func<TokenCredential?> _credential;
    private readonly PipelineTransport? _transport;

    public Foundry(Uri? endpoint, ModelSet models, Func<TokenCredential?> credential, PipelineTransport? transport = null)
    {
        if (endpoint is not null && (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"{Section}:Endpoint must be an https address.");
        }

        Endpoint = endpoint;
        Models = models;
        _credential = credential;
        _transport = transport;
    }

    public Uri? Endpoint { get; }

    public ModelSet Models { get; }

    /// <summary>
    /// The object ID of the runtime identity that holds the Foundry User role, from <c>Foundry:RuntimeObjectId</c>
    /// (AI-10): the connection check compares the signed-in account with it.
    /// </summary>
    public string? RuntimeObjectId { get; init; }

    /// <summary>The resource's region, from <c>Foundry:Region</c>, such as eastus2: prices are listed by region (ADR 0084).</summary>
    public string? Region { get; init; }

    /// <summary>The deployments' type, from <c>Foundry:DeploymentType</c>, such as DataZoneStandard: each has its own price.</summary>
    public string? DeploymentType { get; init; }

    /// <summary>Whether a Foundry resource is configured, signed in or not.</summary>
    public bool Connected => Endpoint is not null;

    /// <summary>
    /// The connection from configuration: <c>Foundry:Endpoint</c>, <c>Foundry:Credential</c> (workload identity by
    /// name, or the operator's sign-in kept in <c>Foundry:SignIn:Directory</c>) and the role overrides. Never a chain
    /// of credentials, and never a key.
    /// </summary>
    public static Foundry From(IConfiguration configuration, PipelineTransport? transport = null) => From(key => configuration[key], transport);

    /// <summary>The same, from settings read by their full key, such as <c>Foundry:Endpoint</c>.</summary>
    public static Foundry From(Func<string, string?> setting, PipelineTransport? transport = null)
    {
        var endpoint = setting($"{Section}:Endpoint") is { Length: > 0 } e ? new Uri(e) : null;
        var models = ModelSet.From(setting);
        Func<TokenCredential?> credential = setting($"{Section}:Credential") switch
        {
            null or "" or WorkloadIdentity => WorkloadCredential(),
            DeviceCode => SignIn(key => setting($"{Section}:{key}")) is { } signIn ? signIn.Credential : () => null,
            var other => throw new InvalidOperationException($"{Section}:Credential is {WorkloadIdentity} or {DeviceCode}, not {other}."),
        };
        string? Read(string name) => setting($"{Section}:{name}") is { Length: > 0 } value ? value : null;
        return new Foundry(endpoint, models, credential, transport) { DeploymentType = Read("DeploymentType"), Region = Read("Region"), RuntimeObjectId = Read("RuntimeObjectId") };
    }

    /// <summary>The local sign-in, when this instance uses one.</summary>
    public static LocalSignIn? SignIn(IConfiguration configuration) => SignIn(key => configuration[$"{Section}:{key}"]);

    /// <summary>The local sign-in, from settings read by key, such as <c>SignIn:Directory</c>.</summary>
    public static LocalSignIn? SignIn(Func<string, string?> setting) =>
        setting("Credential") == DeviceCode && setting("SignIn:Directory") is { Length: > 0 } directory
            ? new LocalSignIn(directory, setting("SignIn:TenantId"), setting("SignIn:ClientId"))
            : null;

    /// <summary>Why a call cannot be made now, or null when it can.</summary>
    public Unavailable? Problem() =>
        Endpoint is null ? Unavailable.NotConnected
        : _credential() is null ? Unavailable.SignedOut
        : null;

    /// <summary>
    /// The object ID (the <c>oid</c> claim) of the account the instance signs in as, read from a token for the Foundry
    /// scope, or null when there is no credential or the token is not a readable JSON Web Token. Only that claim is
    /// read; the token is never kept or shown.
    /// </summary>
    public async Task<string?> ObjectIdAsync(CancellationToken cancellationToken) =>
        _credential() is { } credential
            ? Claim((await credential.GetTokenAsync(new TokenRequestContext([LocalSignIn.Scope]), cancellationToken)).Token, "oid")
            : null;

    /// <summary>
    /// Who the instance signs in to Foundry as, compared with the runtime identity (DS-18). Reads a token silently,
    /// waiting at most 5 seconds; never starts a sign-in and never shows the token.
    /// </summary>
    public async Task<SignedIn> SignedInAsync(CancellationToken cancellationToken)
    {
        if (Endpoint is null)
        {
            return new SignedIn(SignedIn.NotConnected, null, RuntimeObjectId);
        }

        if (_credential() is null)
        {
            return new SignedIn(SignedIn.SignedOut, null, RuntimeObjectId);
        }

        string? id;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            id = await ObjectIdAsync(timeout.Token);
        }
        catch (Azure.Identity.AuthenticationFailedException)
        {
            return new SignedIn(SignedIn.SignedOut, null, RuntimeObjectId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            id = null;
        }

        return new SignedIn(
            id is null ? SignedIn.Unknown
            : RuntimeObjectId is null ? SignedIn.NoRuntimeIdentity
            : string.Equals(id, RuntimeObjectId, StringComparison.OrdinalIgnoreCase) ? SignedIn.Matches
            : SignedIn.Differs,
            id,
            RuntimeObjectId);
    }

    /// <summary>A string claim from a JSON Web Token's payload, without checking its signature, or null.</summary>
    internal static string? Claim(string token, string name)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
            return payload.RootElement.ValueKind == JsonValueKind.Object
                && payload.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }

    public ResponsesClient Responses() =>
        new(Policy(), new ResponsesClientOptions { Endpoint = Api(), Transport = _transport, RetryPolicy = NoRetries, NetworkTimeout = Longest });

    public EmbeddingClient Embeddings(string deployment) =>
        new(deployment, Policy(), new OpenAIClientOptions { Endpoint = Api(), Transport = _transport, RetryPolicy = NoRetries, NetworkTimeout = Longest });

    /// <summary>The longest a request waits for Foundry's reply, which comes whole: one of the most tokens allowed can take over a minute.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(2);

    // Retries are the gate's, after a throttled reply only: each attempt takes its own place in the ledger (AI-08).
    private static readonly ClientRetryPolicy NoRetries = new(maxRetries: 0);

    private static Func<TokenCredential?> WorkloadCredential()
    {
        var credential = Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE") is { Length: > 0 } ? new Azure.Identity.WorkloadIdentityCredential() : null;
        return () => credential;
    }

    private BearerTokenPolicy Policy() =>
        new(_credential() ?? throw new InvalidOperationException("Nobody is signed in to Foundry."), LocalSignIn.Scope);

    private Uri Api() => new(Endpoint ?? throw new InvalidOperationException("No Foundry resource is connected."), "openai/v1/");
}
