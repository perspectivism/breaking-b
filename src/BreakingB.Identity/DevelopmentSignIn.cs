using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BreakingB.Identity;

/// <summary>
/// Signs every request in without Entra, for Docker Compose and the dev container (IAM-07). The
/// identity and roles come from settings, or from two headers so tests can act as someone else.
/// </summary>
public sealed class DevelopmentSignIn(IOptionsMonitor<DevelopmentSignInOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<DevelopmentSignInOptions>(options, logger, encoder)
{
    public const string Name = "Development";
    public const string IdentityHeader = "X-Development-Identity";
    public const string RolesHeader = "X-Development-Roles";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var id = Request.Headers[IdentityHeader].FirstOrDefault() ?? Options.Identity;
        var roles = Request.Headers[RolesHeader].FirstOrDefault()?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? Options.Roles;
        List<Claim> claims = [new(Claims.ObjectId, id), .. roles.Select(r => new Claim(ClaimTypes.Role, r))];
        if (roles.Contains(Roles.ApiClient) || roles.Contains(Roles.BatchClient))
        {
            claims.Add(new Claim(Claims.Kind, Claims.Application));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Name)));
    }

    /// <summary>Refuses to run in Production with development sign-in on (IAM-07).</summary>
    public static void Guard(IHostEnvironment environment, string? mode)
    {
        if (string.Equals(mode, Name, StringComparison.OrdinalIgnoreCase) && environment.IsProduction())
        {
            throw new InvalidOperationException("Development sign-in is on, and this is Production. Turn it off, or set ASPNETCORE_ENVIRONMENT to Development.");
        }
    }
}

public sealed class DevelopmentSignInOptions : AuthenticationSchemeOptions
{
    /// <summary>Names the instance answers to besides localhost and IP addresses (<see cref="LocalRequests"/>).</summary>
    public string[] Hosts { get; set; } = [];

    public string Identity { get; set; } = "00000000-0000-0000-0000-000000000001";

    public string[] Roles { get; set; } = [BreakingB.Identity.Roles.User];
}
