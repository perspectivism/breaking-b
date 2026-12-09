using System.Security.Claims;

namespace BreakingB.Identity;

/// <summary>Who is calling: a person, or a program with an application role.</summary>
/// <param name="Id">Stable and opaque: the object ID, never a name or address.</param>
public sealed record Caller(string Id, bool IsApplication, IReadOnlySet<string> Roles)
{
    public bool IsAdmin => Roles.Contains(Identity.Roles.Admin);

    public static Caller From(ClaimsPrincipal principal)
    {
        var id = principal.FindFirstValue(Claims.ObjectId) ?? throw new InvalidOperationException("The caller has no object ID.");
        var roles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        return new Caller(id, principal.HasClaim(Claims.Kind, Claims.Application), roles);
    }
}

/// <summary>The claims Breaking B reads.</summary>
public static class Claims
{
    public const string Application = "app";
    public const string Kind = "idtyp";
    public const string ObjectId = "oid";
}
