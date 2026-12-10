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

    /// <summary>Answers the next request with the recorded text reply, its text replaced by this object as JSON.</summary>
    public RecordedFoundry Answer(object reply)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", "response-text.json")))!;
        body["output"]![0]!["content"]![0]!["text"] = reply as string ?? System.Text.Json.JsonSerializer.Serialize(reply, ApiFactory.Json);
        var json = body.ToJsonString();
        _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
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

    /// <summary>The model and version embedding replies name; a test changes it to simulate a new version.</summary>
    public string EmbeddingModel { get; set; } = "text-embedding-3-small-1";

    /// <summary>Embedding requests made, by path.</summary>
    public int Embeddings => Requests.Count(r => r.Uri.AbsolutePath.EndsWith("/embeddings", StringComparison.Ordinal));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), body));
        if (_replies.Count > 0)
        {
            return _replies.Dequeue()();
        }

        return request.RequestUri!.AbsolutePath.EndsWith("/embeddings", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Meaning.Reply(body, EmbeddingModel), Encoding.UTF8, "application/json") }
            : throw new InvalidOperationException("No recorded reply is left.");
    }

    private sealed class FakeToken : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            requestContext.Scopes is [LocalSignIn.Scope] ? new AccessToken("synthetic-token", DateTimeOffset.UtcNow.AddHours(1)) : throw new InvalidOperationException("Wrong scope.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// Synthetic embeddings: each word is a dimension, and a few words share one with their synonym, so a search can
    /// match by meaning what text search misses. Vectors have 1,536 dimensions and unit length.
    /// </summary>
    public static class Meaning
    {
        private static readonly Dictionary<string, string> Synonyms = new() { ["stick"] = "cane", ["ride"] = "transport" };

        public static float[] Vector(string text)
        {
            var vector = new float[1536];
            foreach (var word in System.Text.RegularExpressions.Regex.Matches(text.ToLowerInvariant(), "[a-z]+").Select(m => m.Value))
            {
                var canonical = Synonyms.GetValueOrDefault(word, word);
                vector[Dimension(canonical)] += 1;
            }

            var length = MathF.Sqrt(vector.Sum(v => v * v));
            return length == 0 ? vector : [.. vector.Select(v => v / length)];
        }

        // FNV-1a, so a word has the same dimension in every test.
        private static int Dimension(string word)
        {
            var hash = 2166136261u;
            foreach (var b in Encoding.UTF8.GetBytes(word))
            {
                hash = unchecked((hash ^ b) * 16777619u);
            }

            return (int)(hash % 1536);
        }

        public static string Reply(string request, string model)
        {
            using var sent = System.Text.Json.JsonDocument.Parse(request);
            var input = sent.RootElement.GetProperty("input");
            var texts = input.ValueKind == System.Text.Json.JsonValueKind.Array ? input.EnumerateArray().Select(e => e.GetString()!).ToList() : [input.GetString()!];
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                @object = "list",
                data = texts.Select((text, index) => new { @object = "embedding", index, embedding = Vector(text) }),
                model,
                usage = new { prompt_tokens = texts.Sum(t => t.Split(' ').Length), total_tokens = texts.Sum(t => t.Split(' ').Length) },
            });
        }
    }
}
