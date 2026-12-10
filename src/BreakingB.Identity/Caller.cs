using System.Security.Claims;

namespace BreakingB.Identity;

/// <summary>Who is calling: a person, or a program with an application role.</summary>
/// <param name="Id">Stable and opaque: the object ID, never a name or address.</param>
/// <param name="Scopes">A person's delegated scopes; none for a program or development sign-in.</param>
/// <param name="ClientId">The client the token was issued to, or null without a token.</param>
/// <param name="UsedSecret">The client proved itself with a client secret, which programs may not use (IAM-02).</param>
public sealed record Caller(string Id, bool IsApplication, IReadOnlySet<string> Roles, IReadOnlySet<string> Scopes, string? ClientId, bool UsedSecret = false)
{
    public bool IsAdmin => Roles.Contains(Identity.Roles.Admin);

    public static Caller From(ClaimsPrincipal principal)
    {
        var id = principal.FindFirstValue(Claims.ObjectId) ?? throw new InvalidOperationException("The caller has no object ID.");
        var roles = principal.Identities.SelectMany(i => i.FindAll(i.RoleClaimType)).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        var scopes = (principal.FindFirstValue(Claims.Scope) ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

        // An Entra token without a delegated scope was issued to a program by client credentials (ADR 0011).
        var application = principal.HasClaim(Claims.Kind, Claims.Application)
            || (principal.Identity?.AuthenticationType == EntraSignIn.Name && scopes.Count == 0);
        // Entra marks a client secret as 1 in azpacr (version 2) or appidacr (version 1); a certificate is 2.
        var secret = (principal.FindFirstValue(Claims.ClientAuthentication) ?? principal.FindFirstValue(Claims.AppClientAuthentication)) == Claims.SecretUsed;
        return new Caller(id, application, roles, scopes, principal.FindFirstValue(Claims.AuthorizedParty) ?? principal.FindFirstValue(Claims.AppId), secret);
    }
}

/// <summary>The claims Breaking B reads, by their names in Entra's version 2 tokens.</summary>
public static class Claims
{
    public const string Application = "app";

    /// <summary>Version 1 tokens' name for the client.</summary>
    public const string AppId = "appid";

    /// <summary>Version 1 tokens' name for how the client authenticated.</summary>
    public const string AppClientAuthentication = "appidacr";

    /// <summary>The client the token was issued to.</summary>
    public const string AuthorizedParty = "azp";

    /// <summary>How the client authenticated: 0 a public client, 1 a client secret, 2 a certificate.</summary>
    public const string ClientAuthentication = "azpacr";

    public const string Kind = "idtyp";
    public const string ObjectId = "oid";
    public const string Roles = "roles";
    public const string Scope = "scp";

    /// <summary>The <see cref="ClientAuthentication"/> value for a client secret.</summary>
    public const string SecretUsed = "1";
}
