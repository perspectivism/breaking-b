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

    /// <summary>
    /// What <see cref="CodeFinder"/> asked, apart from <see cref="Requests"/>. Unless a test says otherwise, no question
    /// asks for a code, a phrase has no other wording, and no code found is for it.
    /// </summary>
    public List<string> Finder { get; } = [];

    /// <summary>Everything sent, for a test that nothing is.</summary>
    public IEnumerable<string> Everything => Requests.Select(r => r.Body).Concat(Finder);

    private readonly Queue<object> _wants = new(), _names = new(), _picks = new();

    /// <summary>The next question asks for the code of <paramref name="service"/>, found with <paramref name="searches"/>.</summary>
    public RecordedFoundry Wants(string service, bool onlyCode, params string[] searches)
    {
        _wants.Enqueue(new { asksForCode = true, service, searches, onlyCode });
        return this;
    }

    /// <summary>The next question asks for no code, and is worded so for someone who does not see the claim.</summary>
    public RecordedFoundry Alone(string standalone)
    {
        _wants.Enqueue(new { asksForCode = false, service = (string?)null, searches = Array.Empty<string>(), onlyCode = false, standalone });
        return this;
    }

    /// <summary>The next phrase looked up is worded so.</summary>
    public RecordedFoundry Names(params string[] searches)
    {
        _names.Enqueue(new { searches });
        return this;
    }

    /// <summary>Of the codes found next, these are for the service.</summary>
    public RecordedFoundry Picks(params string[] codes)
    {
        _picks.Enqueue(new { codes, written = false });
        return this;
    }

    /// <summary>The same, where the model writes the codes themselves in place of their IDs.</summary>
    public RecordedFoundry PicksByCode(params string[] codes)
    {
        _picks.Enqueue(new { codes, written = true });
        return this;
    }

    private object? Found(string body) =>
        body.Contains("\"code_question\"", StringComparison.Ordinal) ? _wants.TryDequeue(out var wants) ? wants : new { asksForCode = false, service = (string?)null, searches = Array.Empty<string>(), onlyCode = false }
        : body.Contains("\"code_searches\"", StringComparison.Ordinal) ? _names.TryDequeue(out var names) ? names : new { searches = Array.Empty<string>() }
        : body.Contains("\"code_choice\"", StringComparison.Ordinal) ? _picks.TryDequeue(out var picks) ? Ids((dynamic)picks, body) : new { ids = Array.Empty<string>() }
        : null;

    // A test names the codes; the model names the IDs they were sent with.
    private static object Ids(dynamic picks, string body) =>
        picks.written ? new { ids = (string[])picks.codes } : (object)new { ids = ((string[])picks.codes).Select(c => System.Text.RegularExpressions.Regex.Match(System.Text.RegularExpressions.Regex.Replace(body, @"\\+u0022", "\""), $"id\\W+(C[0-9]+)\\W+code\\W+{c}\\b").Groups[1].Value).ToArray() };

    /// <summary>Answers the next request with a recorded body.</summary>
    public RecordedFoundry Reply(string file, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", file));
        _replies.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        return this;
    }

    /// <summary>Answers the next requests with throttled replies, as many as the gate tries by default.</summary>
    public RecordedFoundry Throttled(int times = BreakingB.Ai.Gate.MostAttempts, int? retryAfterSeconds = null)
    {
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", "error-throttled.json"));
        for (var i = 0; i < times; i++)
        {
            _replies.Enqueue(() =>
            {
                var message = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                if (retryAfterSeconds is { } seconds)
                {
                    message.Headers.Add("Retry-After", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                return message;
            });
        }

        return this;
    }

    /// <summary>Answers the next request with the recorded text reply, its text replaced by this object as JSON and its model by <paramref name="model"/>.</summary>
    public RecordedFoundry Answer(object reply, string? model = null)
    {
        _replies.Enqueue(() => Text(reply, model));
        return this;
    }

    private static HttpResponseMessage Text(object reply, string? model = null)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", "response-text.json")))!;
        body["output"]![0]!["content"]![0]!["text"] = reply as string ?? System.Text.Json.JsonSerializer.Serialize(reply, ApiFactory.Json);
        if (model is not null)
        {
            body["model"] = model;
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    /// <summary>
    /// Answers the next request with a text reply whose guardrail annotations report an attack, without blocking it:
    /// <paramref name="attack"/> is <c>jailbreak</c> or <c>indirect_attack</c>, in the <c>content_filters</c> shape
    /// Microsoft Learn documents for the Responses API.
    /// </summary>
    /// <param name="blocked">Whether the filter blocked; otherwise it only says what it found.</param>
    public RecordedFoundry Flagged(object reply, string attack, bool blocked = false)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", "response-text.json")))!;
        body["output"]![0]!["content"]![0]!["text"] = System.Text.Json.JsonSerializer.Serialize(reply, ApiFactory.Json);
        body["content_filters"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
        {
            ["source_type"] = "prompt",
            ["blocked"] = blocked,
            ["content_filter_results"] = new System.Text.Json.Nodes.JsonObject { [attack] = new System.Text.Json.Nodes.JsonObject { ["filtered"] = blocked, ["detected"] = true } },
        });
        var json = body.ToJsonString();
        _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        return this;
    }

    /// <summary>What the last response request sent: its instructions, and the text of its user message.</summary>
    public (string Instructions, string Input) LastSent()
    {
        using var body = System.Text.Json.JsonDocument.Parse(Requests.Last(r => r.Uri.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal)).Body);
        var input = body.RootElement.GetProperty("input");
        var texts = input.ValueKind == System.Text.Json.JsonValueKind.String ? [input.GetString()!] : Strings(input).ToList();
        return (body.RootElement.GetProperty("instructions").GetString()!, string.Join('\n', texts));
    }

    private static IEnumerable<string> Strings(System.Text.Json.JsonElement element) => element.ValueKind switch
    {
        System.Text.Json.JsonValueKind.String => [element.GetString()!],
        System.Text.Json.JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        System.Text.Json.JsonValueKind.Object => element.EnumerateObject()
            .Where(p => p.Name == "text" || p.Value.ValueKind is System.Text.Json.JsonValueKind.Array or System.Text.Json.JsonValueKind.Object).SelectMany(p => Strings(p.Value)),
        _ => [],
    };

    /// <summary>Refuses or fails the next request with this status and Foundry's error code and message.</summary>
    public RecordedFoundry Refused(HttpStatusCode status, string code, string message)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { error = new { code, message } });
        _replies.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        return this;
    }

    /// <summary>Refuses the next request as Foundry does when its guardrails block the input: HTTP 400 with the code <c>content_filter</c>.</summary>
    /// <param name="filter">The filter the error names as the one that stopped it, such as <c>sexual</c>; none when it names none.</param>
    public RecordedFoundry Blocked(string? filter = null)
    {
        var error = new System.Text.Json.Nodes.JsonObject { ["code"] = "content_filter", ["message"] = "The response was filtered due to the prompt triggering content management policy." };
        if (filter is not null)
        {
            error["content_filters"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["blocked"] = true,
                ["content_filter_results"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["jailbreak"] = new System.Text.Json.Nodes.JsonObject { ["detected"] = false, ["filtered"] = false },
                    [filter] = new System.Text.Json.Nodes.JsonObject { ["filtered"] = true, ["severity"] = "high" },
                },
            });
        }

        var json = new System.Text.Json.Nodes.JsonObject { ["error"] = error }.ToJsonString();
        _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        return this;
    }

    /// <summary>
    /// Answers the next request as a web search reply, in the shape Microsoft Learn documents for the web search tool:
    /// a <c>web_search_call</c> with its query and consulted sources, a message citing <paramref name="cited"/>, and
    /// <c>tool_usage.web_search.num_requests</c> unless <paramref name="searches"/> is null. The message text may name
    /// other addresses, which Breaking B must never follow (AI-07).
    /// </summary>
    public RecordedFoundry Searched(IReadOnlyList<string> cited, IReadOnlyList<string>? consulted = null, int? searches = 2, string text = "Synthetic search summary.")
    {
        var body = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = "resp_synthetic_search",
            ["object"] = "response",
            ["created_at"] = 1797465600,
            ["status"] = "completed",
            ["model"] = "gpt-6-luna-2026-01-01",
            ["output"] = new System.Text.Json.Nodes.JsonArray(
                new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "web_search_call",
                    ["id"] = "ws_synthetic",
                    ["status"] = "completed",
                    ["action"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "search",
                        ["query"] = "synthetic query",
                        ["sources"] = new System.Text.Json.Nodes.JsonArray([.. (consulted ?? []).Select(u => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["type"] = "url", ["url"] = u })]),
                    },
                },
                new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "message",
                    ["id"] = "msg_synthetic_search",
                    ["status"] = "completed",
                    ["role"] = "assistant",
                    ["content"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "output_text",
                        ["text"] = text,
                        ["annotations"] = new System.Text.Json.Nodes.JsonArray([.. cited.Select(u => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "url_citation", ["start_index"] = 0, ["end_index"] = 1, ["url"] = u, ["title"] = "Synthetic title",
                        })]),
                    }),
                }),
            ["usage"] = new System.Text.Json.Nodes.JsonObject { ["input_tokens"] = 50, ["output_tokens"] = 10, ["total_tokens"] = 60 },
        };
        if (searches is { } n)
        {
            body["tool_usage"] = new System.Text.Json.Nodes.JsonObject { ["web_search"] = new System.Text.Json.Nodes.JsonObject { ["num_requests"] = n } };
        }

        var json = body.ToJsonString();
        _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        return this;
    }

    /// <summary>Answers the next request, an embedding request for <paramref name="texts"/>, with synthetic embeddings.</summary>
    public RecordedFoundry Embedded(params string[] texts)
    {
        var json = Meaning.Reply(System.Text.Json.JsonSerializer.Serialize(new { input = texts }), EmbeddingModel);
        _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        return this;
    }

    /// <summary>The next request never hears back.</summary>
    public RecordedFoundry Lost()
    {
        _replies.Enqueue(() => throw new HttpRequestException("Synthetic lost connection."));
        return this;
    }

    /// <summary>
    /// A connection to this fake: signed in with a token that is <paramref name="token"/> (by default, not a JSON Web
    /// Token), expecting <paramref name="runtimeObjectId"/> when given.
    /// </summary>
    public Foundry Connect(bool signedIn = true, IConfiguration? configuration = null, string token = "synthetic-token", string? runtimeObjectId = null) =>
        new(Endpoint, ModelSet.From(configuration ?? new ConfigurationBuilder().Build()), () => signedIn ? new FakeToken(token) : null, new HttpClientPipelineTransport(new HttpClient(this)))
        {
            RuntimeObjectId = runtimeObjectId,
        };

    /// <summary>The model and version embedding replies name; a test changes it to simulate a new version.</summary>
    public string EmbeddingModel { get; set; } = "text-embedding-3-small-1";

    /// <summary>Embedding requests made, by path.</summary>
    public int Embeddings => Requests.Count(r => r.Uri.AbsolutePath.EndsWith("/embeddings", StringComparison.Ordinal));

    /// <summary>Runs as each request arrives, before its reply: a test moves its clock here, as time passes in flight.</summary>
    public Action? Arriving { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        if (Found(body) is { } found)
        {
            Finder.Add(body);
            return Text(found);
        }

        Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), body));
        Arriving?.Invoke();
        if (_replies.Count > 0)
        {
            return _replies.Dequeue()();
        }

        return request.RequestUri!.AbsolutePath.EndsWith("/embeddings", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Meaning.Reply(body, EmbeddingModel), Encoding.UTF8, "application/json") }
            : throw new InvalidOperationException("No recorded reply is left.");
    }

    private sealed class FakeToken(string token) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            requestContext.Scopes is [LocalSignIn.Scope] ? new AccessToken(token, DateTimeOffset.UtcNow.AddHours(1)) : throw new InvalidOperationException("Wrong scope.");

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
