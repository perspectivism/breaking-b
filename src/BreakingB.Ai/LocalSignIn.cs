using System.Text.Json;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Identity;
using Microsoft.Identity.Client;

namespace BreakingB.Ai;

/// <summary>
/// The operator's sign-in to Foundry on a local instance (AI-10, ADR 0029): on Microsoft's page in a browser, which
/// comes back to this machine, or with a device code; then a token cache and an account record in one directory, normally
/// a named volume. The application only renews tokens silently; it never starts a sign-in.
/// </summary>
public sealed class LocalSignIn(string directory, string? tenantId = null, string? clientId = null)
{
    public const string Scope = "https://ai.azure.com/.default";

    private const string RecordFile = "account.json";
    private const string CacheFile = "token-cache.bin";

    // Owner read and write only.
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public string Directory => directory;

    /// <summary>What calls Microsoft, in tests.</summary>
    internal HttpClient? Http { get; init; }

    /// <summary>The credential for the signed-in account, or null when nobody has signed in.</summary>
    public TokenCredential? Credential()
    {
        var record = Path.Combine(directory, RecordFile);
        if (!File.Exists(record))
        {
            return null;
        }

        using var stream = File.OpenRead(record);
        return new DeviceCodeCredential(Options(AuthenticationRecord.Deserialize(stream), automatic: false));
    }

    /// <summary>
    /// Signs in on Microsoft's page: <paramref name="prompt"/> shows its address to the operator, never to a log, and the
    /// browser comes back to <c>http://localhost:port/</c>, where this waits for it. Replaces any earlier sign-in.
    /// </summary>
    public async Task<string> SignInWithBrowserAsync(int port, Func<Uri, Task> prompt, CancellationToken cancellationToken)
    {
        System.IO.Directory.CreateDirectory(directory);
        SignOut();
        var options = Options(null, automatic: true);
        var builder = PublicClientApplicationBuilder.Create(options.ClientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, options.TenantId is { Length: > 0 } tenant ? tenant : "organizations")
            .WithRedirectUri($"http://localhost:{port}");
        if (Http is not null)
        {
            builder.WithHttpClientFactory(new OneClient(Http));
        }

        var application = builder.Build();
        application.UserTokenCache.SetAfterAccessAsync(args => args.HasStateChanged
            ? FileTokenCache.SaveAsync(Path.Combine(directory, CacheFile), args.TokenCache.SerializeMsalV3())
            : Task.CompletedTask);
        AuthenticationResult result;
        try
        {
            result = await application.AcquireTokenInteractive([Scope])
                .WithPrompt(Prompt.SelectAccount)
                .WithUseEmbeddedWebView(false)
                .WithSystemWebViewOptions(new SystemWebViewOptions
                {
                    HtmlMessageError = "<p>Sign-in did not work. The terminal says why.</p>",
                    HtmlMessageSuccess = "<p>Signed in. You can close this page and go back to the terminal.</p>",
                    OpenBrowserAsync = prompt,
                })
                .ExecuteAsync(cancellationToken);
        }
        catch (MsalException e)
        {
            throw new AuthenticationFailedException(e.Message, e);
        }

        // The record Azure.Identity keeps of an account, in its own format, so that it finds the account in the cache.
        await using (var stream = Create(Path.Combine(directory, RecordFile)))
        {
            await JsonSerializer.SerializeAsync(
                stream,
                new
                {
                    username = result.Account.Username,
                    authority = result.Account.Environment,
                    homeAccountId = result.Account.HomeAccountId.Identifier,
                    tenantId = result.TenantId,
                    clientId = options.ClientId,
                    version = "1.0",
                },
                cancellationToken: cancellationToken);
        }

        return result.Account.Username;
    }

    /// <summary>
    /// Signs in with a device code: <paramref name="prompt"/> shows the code to the operator, never to a log. Replaces any
    /// earlier sign-in.
    /// </summary>
    public async Task<string> SignInAsync(Func<DeviceCodeInfo, CancellationToken, Task> prompt, CancellationToken cancellationToken)
    {
        System.IO.Directory.CreateDirectory(directory);
        SignOut();
        var options = Options(null, automatic: true);
        options.DeviceCodeCallback = prompt;
        var record = await new DeviceCodeCredential(options).AuthenticateAsync(new TokenRequestContext([Scope]), cancellationToken);
        await using (var stream = Create(Path.Combine(directory, RecordFile)))
        {
            await record.SerializeAsync(stream, cancellationToken);
        }

        return record.Username;
    }

    /// <summary>Removes the token cache and the account record. Nothing else in the directory is touched.</summary>
    public void SignOut()
    {
        File.Delete(Path.Combine(directory, RecordFile));
        File.Delete(Path.Combine(directory, CacheFile));
    }

    private DeviceCodeCredentialOptions Options(AuthenticationRecord? record, bool automatic)
    {
        var options = new DeviceCodeCredentialOptions
        {
            AuthenticationRecord = record,
            DisableAutomaticAuthentication = !automatic,
            TokenCachePersistenceOptions = new FileTokenCache(Path.Combine(directory, CacheFile)),
        };
        if (tenantId is { Length: > 0 })
        {
            options.TenantId = tenantId;
        }

        if (clientId is { Length: > 0 })
        {
            options.ClientId = clientId;
        }

        if (Http is not null)
        {
            options.Transport = new HttpClientTransport(Http);
        }

        return options;
    }

    private sealed class OneClient(HttpClient http) : IMsalHttpClientFactory
    {
        public HttpClient GetHttpClient() => http;
    }

    /// <summary>A new file only its owner can read, replacing any earlier one.</summary>
    internal static FileStream Create(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = Private;
        }

        return new FileStream(path, options);
    }

    /// <summary>
    /// The token cache as one file: containers have no keyring, so it is not encrypted, and only its owner can read it
    /// (ADR 0029). A new copy is written beside it and moved into place, so a reader never sees half a cache.
    /// </summary>
    internal sealed class FileTokenCache(string path) : UnsafeTokenCacheOptions
    {
        protected override async Task<ReadOnlyMemory<byte>> RefreshCacheAsync() =>
            File.Exists(path) ? await File.ReadAllBytesAsync(path) : ReadOnlyMemory<byte>.Empty;

        protected override Task TokenCacheUpdatedAsync(TokenCacheUpdatedArgs tokenCacheUpdatedArgs) =>
            SaveAsync(path, tokenCacheUpdatedArgs.UnsafeCacheData);

        internal static async Task SaveAsync(string path, ReadOnlyMemory<byte> data)
        {
            var next = $"{path}.{Guid.NewGuid():N}";
            await using (var stream = Create(next))
            {
                await stream.WriteAsync(data);
            }

            File.Move(next, path, overwrite: true);
        }
    }
}
