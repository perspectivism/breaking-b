using System.Net;
using System.Text;
using Azure.Core;
using BreakingB.Identity;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Listing role holders from Microsoft Graph (ADM-07, IAM-06) against recorded-shape answers: the service principal's
/// <c>appRoles</c> and its <c>appRoleAssignedTo</c> pages. Every ID is a placeholder and every name is made up.
/// </summary>
public sealed class RoleDirectoryTests
{
    private const string ClientId = "00000000-0000-0000-0000-0000000000c1";
    private const string AdminRole = "00000000-0000-0000-0000-0000000000d1";
    private const string UserRole = "00000000-0000-0000-0000-0000000000d2";
    private const string DefaultAccess = "00000000-0000-0000-0000-000000000000";
    private const string Principal = $"servicePrincipals(appId='{ClientId}')";

    internal static readonly string Roles = $$"""
        {"appRoles":[{"id":"{{AdminRole}}","value":"Admin"},{"id":"{{UserRole}}","value":"User"}]}
        """;

    private static readonly string FirstPage = $$"""
        {"value":[
          {"appRoleId":"{{UserRole}}","principalId":"p1","principalDisplayName":"Pricing team","principalType":"Group"},
          {"appRoleId":"{{DefaultAccess}}","principalId":"p2","principalDisplayName":"Default access","principalType":"User"}
        ],"@odata.nextLink":"https://graph.microsoft.com/v1.0/{{Principal}}/appRoleAssignedTo?$top=999&$skiptoken=next"}
        """;

    private static readonly string SecondPage = $$"""
        {"value":[{"appRoleId":"{{AdminRole}}","principalId":"p3","principalDisplayName":"Jane Example","principalType":"User"}]}
        """;

    [Fact]
    [Trait("Req", "ADM-07")]
    public async Task Holders_are_read_across_pages_with_their_role_names_and_how_they_were_assigned()
    {
        var graph = new Graph(request => request.RequestUri!.Query.Contains("skiptoken", StringComparison.Ordinal) ? SecondPage
            : request.RequestUri.AbsolutePath.EndsWith("appRoleAssignedTo", StringComparison.Ordinal) ? FirstPage : Roles);
        var credential = new Credential();
        using var directory = Directory(graph, credential, new Clock());

        var list = await directory.ListAsync(TestContext.Current.CancellationToken);

        Assert.Null(list.Unavailable);
        Assert.Equal(
            [new RoleHolder("p3", "Jane Example", "Admin", "user"), new RoleHolder("p1", "Pricing team", "User", "group")],
            list.Holders);
        Assert.True(list.HasAdmin);
        Assert.Equal(ClientId, list.ApplicationId);
        Assert.Equal([RoleDirectory.GraphScope], credential.Scopes);
        Assert.All(graph.Requests, r => Assert.Equal("Bearer graph-token", r.Authorization));
        Assert.Equal(3, graph.Requests.Count);
    }

    [Fact]
    [Trait("Req", "IAM-06")]
    public async Task No_admin_left_is_told_apart_from_a_list_that_cannot_be_read()
    {
        var graph = new Graph(request => request.RequestUri!.AbsolutePath.EndsWith("appRoleAssignedTo", StringComparison.Ordinal)
            ? """{"value":[]}""" : Roles);
        using var directory = Directory(graph, new Credential(), new Clock());
        Assert.False((await directory.ListAsync(TestContext.Current.CancellationToken)).HasAdmin);

        using var withoutEntra = new RoleDirectory(new HttpClient(new Graph(_ => Roles)), null, new EntraOptions(), new Clock());
        var unknown = await withoutEntra.ListAsync(TestContext.Current.CancellationToken);
        Assert.Null(unknown.HasAdmin);
        Assert.Contains("does not sign in with", unknown.Unavailable, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ADM-07")]
    public async Task A_paging_link_to_another_host_is_not_followed()
    {
        var graph = new Graph(request => request.RequestUri!.AbsolutePath.EndsWith("appRoleAssignedTo", StringComparison.Ordinal)
            ? """{"value":[],"@odata.nextLink":"https://graph.example.net/v1.0/next"}""" : Roles);
        using var directory = Directory(graph, new Credential(), new Clock());

        var list = await directory.ListAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Microsoft Graph returned a link to another host.", list.Unavailable);
        Assert.Empty(list.Holders);
        Assert.DoesNotContain(graph.Requests, r => r.Host != "graph.microsoft.com");
    }

    [Theory]
    [Trait("Req", "ADM-07")]
    [InlineData(HttpStatusCode.Forbidden, "Grant Application.Read.All to Breaking B's identity to list role holders here.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Microsoft Graph could not be reached. Try again later.")]
    [InlineData(HttpStatusCode.OK, "Microsoft Graph answered in an unexpected form. Try again later.")]
    public async Task A_refusal_or_failure_says_what_to_do(HttpStatusCode status, string message)
    {
        var graph = new Graph(_ => """{"unexpected":true}""", status);
        using var directory = Directory(graph, new Credential(), new Clock());

        var list = await directory.ListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(message, list.Unavailable);
        Assert.Null(list.HasAdmin);
    }

    [Fact]
    [Trait("Req", "ADM-07")]
    public async Task The_list_is_kept_for_five_minutes()
    {
        var graph = new Graph(request => request.RequestUri!.AbsolutePath.EndsWith("appRoleAssignedTo", StringComparison.Ordinal)
            ? SecondPage : Roles);
        var clock = new Clock();
        using var directory = Directory(graph, new Credential(), clock);

        await directory.ListAsync(TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        await directory.ListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, graph.Requests.Count);

        clock.Advance(TimeSpan.FromSeconds(1));
        await directory.ListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, graph.Requests.Count);
    }

    internal static RoleDirectory Directory(Graph graph, Credential credential, Clock clock) =>
        new(new HttpClient(graph), credential, new EntraOptions { ClientId = ClientId }, clock);

    internal sealed record Sent(string Host, string? Authorization);

    /// <summary>Answers each request with the JSON the function picks.</summary>
    internal sealed class Graph(Func<HttpRequestMessage, string> answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Sent(request.RequestUri!.Host, request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(answer(request), Encoding.UTF8, "application/json"),
            });
        }
    }

    internal sealed class Credential : TokenCredential
    {
        public List<string> Scopes { get; } = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return new AccessToken("graph-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    internal sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
