using Azure.Core;
using Azure.Identity;

namespace BreakingB.Ai;

/// <summary>
/// The operator's sign-in to Foundry on a local instance (AI-10, ADR 0029): a device code entered in a browser, then a
/// token cache and an account record in one directory, normally a named volume. The application only renews tokens
/// silently; it never starts a sign-in.
/// </summary>
public sealed class LocalSignIn(string directory, string? tenantId = null, string? clientId = null)
{
    public const string Scope = "https://ai.azure.com/.default";

    private const string RecordFile = "account.json";
    private const string CacheFile = "token-cache.bin";

    // Owner read and write only.
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public string Directory => directory;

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

        return options;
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
