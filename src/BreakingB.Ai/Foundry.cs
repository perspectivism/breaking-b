using System.ClientModel.Primitives;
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

    /// <summary>The operator's device-code sign-in, on a local instance (ADR 0029).</summary>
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

    /// <summary>Whether a Foundry resource is configured, signed in or not.</summary>
    public bool Connected => Endpoint is not null;

    /// <summary>
    /// The connection from configuration: <c>Foundry:Endpoint</c>, <c>Foundry:Credential</c> (workload identity by
    /// name, or the device-code sign-in kept in <c>Foundry:SignIn:Directory</c>) and the role overrides. Never a chain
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
        return new Foundry(endpoint, models, credential, transport);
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

    public ResponsesClient Responses() =>
        new(Policy(), new ResponsesClientOptions { Endpoint = Api(), Transport = _transport, RetryPolicy = NoRetries });

    public EmbeddingClient Embeddings(string deployment) =>
        new(deployment, Policy(), new OpenAIClientOptions { Endpoint = Api(), Transport = _transport, RetryPolicy = NoRetries });

    // Retries are the gate's: each attempt takes its own place in the ledger (AI-08).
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
