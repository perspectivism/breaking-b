using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using Azure.Core;
using BreakingB.Ai;
using Microsoft.Extensions.Configuration;

namespace BreakingB.Api.Tests;

/// <summary>
/// Foundry for tests (AI-09): the real OpenAI client over a transport that answers from <c>Recorded/</c>, a token that
/// never leaves the process, and every request kept for checking. The recorded responses are synthetic, written in the
/// shape the Foundry Responses reference documents; none came from a real model.
/// </summary>
public sealed class RecordedFoundry : HttpMessageHandler
{
    public static readonly Uri Endpoint = new("https://synthetic-foundry.example.com/");

    private readonly Queue<Func<HttpResponseMessage>> _replies = new();

    public List<(Uri Uri, string? Authorization, string Body)> Requests { get; } = [];

    /// <summary>Answers the next request with a recorded body.</summary>
    public RecordedFoundry Reply(string file, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", file));
        _replies.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        return this;
    }

    /// <summary>The next request never hears back.</summary>
    public RecordedFoundry Lost()
    {
        _replies.Enqueue(() => throw new HttpRequestException("Synthetic lost connection."));
        return this;
    }

    public Foundry Connect(bool signedIn = true, IConfiguration? configuration = null) =>
        new(Endpoint, ModelSet.From(configuration ?? new ConfigurationBuilder().Build()), () => signedIn ? new FakeToken() : null, new HttpClientPipelineTransport(new HttpClient(this)));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
        return _replies.Count == 0 ? throw new InvalidOperationException("No recorded reply is left.") : _replies.Dequeue()();
    }

    private sealed class FakeToken : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            requestContext.Scopes is [LocalSignIn.Scope] ? new AccessToken("synthetic-token", DateTimeOffset.UtcNow.AddHours(1)) : throw new InvalidOperationException("Wrong scope.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
