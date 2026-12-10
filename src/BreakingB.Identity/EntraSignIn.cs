using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Web;

namespace BreakingB.Identity;

/// <summary>
/// Entra sign-in (IAM-01): Microsoft.Identity.Web validates the token's signature, issuer, audience and lifetime;
/// <see cref="TokenRules"/> then checks its scope and client for the path it calls (ADR 0011).
/// </summary>
public static class EntraSignIn
{
    public const string Name = "Entra";

    /// <summary>The scope the web app and people's own REST programs ask for.</summary>
    public const string AppScope = "app.access";

    /// <summary>The scope MCP clients ask for; a token with it works only on /mcp.</summary>
    public const string McpScope = "mcp.access";

    public const string Section = "Authentication:Entra";

    public static void Add(AuthenticationBuilder authentication, IConfiguration configuration)
    {
        var entra = Read(configuration);
        authentication.AddMicrosoftIdentityWebApi(
            jwt =>
            {
                // Claims keep their token names (oid, scp, azp, roles), as Caller reads them.
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.AuthenticationType = Name;
                jwt.TokenValidationParameters.NameClaimType = Claims.ObjectId;
                jwt.TokenValidationParameters.RoleClaimType = Claims.Roles;
            },
            identity =>
            {
                identity.Instance = entra.Instance;
                identity.TenantId = entra.TenantId;
                identity.ClientId = entra.ClientId;
            },
            Name);
    }

    /// <summary>
    /// The pod's own identity for calls Breaking B makes to Microsoft Graph: AKS workload identity, which sets the token
    /// file and IDs in the environment. Null where that is not set, so nothing falls back to a developer's sign-in.
    /// </summary>
    public static Azure.Core.TokenCredential? WorkloadCredential() =>
        Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE") is { Length: > 0 } ? new Azure.Identity.WorkloadIdentityCredential() : null;

    /// <summary>The settings, refused when the tenant or client ID is missing or not an ID.</summary>
    public static EntraOptions Read(IConfiguration configuration)
    {
        var entra = configuration.GetSection(Section).Get<EntraOptions>() ?? new EntraOptions();
        if (!Guid.TryParse(entra.TenantId, out _) || !Guid.TryParse(entra.ClientId, out _))
        {
            throw new InvalidOperationException($"Entra sign-in needs {Section}:TenantId and {Section}:ClientId, each an ID.");
        }

        return entra;
    }
}

public sealed class EntraOptions
{
    public string Instance { get; set; } = "https://login.microsoftonline.com/";

    public string? TenantId { get; set; }

    /// <summary>The application's client ID, which is also its tokens' audience.</summary>
    public string? ClientId { get; set; }

    /// <summary>The web app's client ID, the only client that may administer or confirm a lookup; the application's own by default.</summary>
    public string? WebClientId { get; set; }

    /// <summary>Client IDs of people's own REST programs that the operator allows besides the web app.</summary>
    public string[] RestClientIds { get; set; } = [];

    /// <summary>The scope the web app asks for; <c>api://{ClientId}/app.access</c> by default.</summary>
    public string? WebScope { get; set; }

    public string Web => WebClientId ?? ClientId ?? string.Empty;

    public string Scope => WebScope ?? $"api://{ClientId}/{EntraSignIn.AppScope}";

    /// <summary>Where people sign in: the instance and tenant.</summary>
    public string Authority => $"{Instance.TrimEnd('/')}/{TenantId}";
}
