using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;

namespace BreakingB.Identity;

/// <summary>One assignment of an app role: who holds it, and whether directly or through a group.</summary>
public sealed record RoleHolder(string PrincipalId, string Name, string Role, string AssignedAs);

/// <summary>The role holders, or why they cannot be listed.</summary>
public sealed record RoleList(IReadOnlyList<RoleHolder> Holders, string? Unavailable, DateTimeOffset ReadAt)
{
    /// <summary>The application (client) ID to find Breaking B's enterprise application by in Entra; null without Entra.</summary>
    [System.ComponentModel.Description("The application (client) ID to find Breaking B's enterprise application by in the Microsoft Entra admin center; null without Entra.")]
    public string? ApplicationId { get; init; }

    /// <summary>Whether any Admin assignment remains; null when it cannot be told (IAM-06).</summary>
    public bool? HasAdmin => Unavailable is null ? Holders.Any(h => h.Role == Roles.Admin) : null;
}

/// <summary>
/// Reads who holds which app role from Microsoft Graph, read-only (ADM-07, ADR 0011): the application's service principal's
/// <c>appRoleAssignedTo</c>, with <c>Application.Read.All</c> granted to the workload identity. Breaking B never changes Entra.
/// Results are kept for five minutes, so the screen and the no-Admin warning do not call Graph on every request.
/// </summary>
public sealed class RoleDirectory(HttpClient http, TokenCredential? credential, EntraOptions entra, TimeProvider clock) : IDisposable
{
    public const string GraphScope = "https://graph.microsoft.com/.default";
    public static readonly Uri Graph = new("https://graph.microsoft.com/v1.0/");
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private RoleList? _last;

    public async Task<RoleList> ListAsync(CancellationToken cancellationToken)
    {
        if (_last is { } last && clock.GetUtcNow() - last.ReadAt < Fresh)
        {
            return last;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_last is { } again && clock.GetUtcNow() - again.ReadAt < Fresh)
            {
                return again;
            }

            return _last = await ReadAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<RoleList> ReadAsync(CancellationToken cancellationToken)
    {
        if (credential is null || entra.ClientId is null)
        {
            return Unavailable("Role holders are listed from Entra, which this instance does not sign in with.");
        }

        try
        {
            var token = await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken);
            var application = $"servicePrincipals(appId='{entra.ClientId}')";
            using var roles = await GetAsync($"{application}?$select=appRoles", token.Token, cancellationToken);
            var names = roles.RootElement.GetProperty("appRoles").EnumerateArray()
                .ToDictionary(r => r.GetProperty("id").GetString()!, r => r.GetProperty("value").GetString() ?? string.Empty, StringComparer.OrdinalIgnoreCase);

            var holders = new List<RoleHolder>();
            for (string? next = $"{application}/appRoleAssignedTo?$top=999"; next is not null;)
            {
                using var page = await GetAsync(next, token.Token, cancellationToken);
                foreach (var a in page.RootElement.GetProperty("value").EnumerateArray())
                {
                    if (names.GetValueOrDefault(a.GetProperty("appRoleId").GetString() ?? string.Empty) is { Length: > 0 } role)
                    {
                        holders.Add(new RoleHolder(
                            a.GetProperty("principalId").GetString() ?? string.Empty,
                            a.GetProperty("principalDisplayName").GetString() ?? string.Empty,
                            role,
                            (a.GetProperty("principalType").GetString() ?? string.Empty).ToLowerInvariant()));
                    }
                }

                next = page.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
            }

            return new RoleList([.. holders.OrderBy(h => h.Role, StringComparer.Ordinal).ThenBy(h => h.Name, StringComparer.Ordinal)], null, clock.GetUtcNow())
            {
                ApplicationId = entra.ClientId,
            };
        }
        catch (GraphException e)
        {
            return Unavailable(e.Message);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or Azure.Identity.AuthenticationFailedException or Azure.Identity.CredentialUnavailableException)
        {
            return Unavailable("Microsoft Graph could not be reached. Try again later.");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return Unavailable("Microsoft Graph answered in an unexpected form. Try again later.");
        }
    }

    private async Task<JsonDocument> GetAsync(string path, string token, CancellationToken cancellationToken)
    {
        // Paging links are absolute, and must stay on Graph.
        var address = new Uri(Graph, path);
        if (address.Host != Graph.Host || address.Scheme != Uri.UriSchemeHttps)
        {
            throw new GraphException("Microsoft Graph returned a link to another host.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            throw new GraphException("Grant Application.Read.All to Breaking B's identity to list role holders here.");
        }

        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    private RoleList Unavailable(string reason) => new([], reason, clock.GetUtcNow()) { ApplicationId = entra.ClientId };

    private sealed class GraphException(string message) : Exception(message);
}
