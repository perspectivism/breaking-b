using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace BreakingB.Identity;

/// <summary>Where a token is used, which decides the scope and client it needs (ADR 0011).</summary>
public enum Channel
{
    /// <summary>The REST API: the web app, people's own programs the operator allows, and API and Batch clients.</summary>
    Rest,

    /// <summary>The MCP server: an agent acting for a person, or an API client.</summary>
    Mcp,

    /// <summary>Administration and lookup confirmations: a person in the web app only.</summary>
    WebApp,
}

/// <summary>The token suits the channel of the endpoint it calls, as <see cref="Channel"/> metadata marks it; REST by default.</summary>
public sealed class TokenRule : IAuthorizationRequirement;

/// <summary>
/// Checks an Entra token's scope and client against the channel (ADR 0011). An agent's token carries the person's
/// role, perhaps Admin, so the role alone is never enough. Development sign-in has no token and is not checked.
/// </summary>
public sealed class TokenRules(EntraOptions entra) : AuthorizationHandler<TokenRule>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TokenRule requirement)
    {
        if (context.User.Identity?.AuthenticationType != EntraSignIn.Name)
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var channel = (context.Resource as HttpContext)?.GetEndpoint()?.Metadata.GetMetadata<ChannelMetadata>()?.Channel ?? Channel.Rest;
        if (Allows(Caller.From(context.User), channel))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }

    /// <summary>Programs use a certificate or federated credential, never a client secret (IAM-02).</summary>
    public bool Allows(Caller caller, Channel channel) => !(caller.IsApplication && caller.UsedSecret) && (channel, caller.IsApplication) switch
    {
        (Channel.Rest, true) => caller.Roles.Contains(Roles.ApiClient) || caller.Roles.Contains(Roles.BatchClient),
        (Channel.Rest, false) => caller.Scopes.Contains(EntraSignIn.AppScope) && AllowedOnRest(caller.ClientId),
        (Channel.Mcp, true) => caller.Roles.Contains(Roles.ApiClient),
        (Channel.Mcp, false) => caller.Scopes.Contains(EntraSignIn.McpScope) && !caller.Scopes.Contains(EntraSignIn.AppScope),
        (Channel.WebApp, false) => caller.Scopes.Contains(EntraSignIn.AppScope) && caller.ClientId == entra.Web,
        _ => false,
    };

    private bool AllowedOnRest(string? client) => client is not null && (client == entra.Web || entra.RestClientIds.Contains(client, StringComparer.Ordinal));
}

/// <summary>Marks an endpoint's <see cref="Channel"/>.</summary>
public sealed record ChannelMetadata(Channel Channel);
