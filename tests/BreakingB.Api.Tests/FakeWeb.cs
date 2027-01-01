using System.Net;
using System.Text;

namespace BreakingB.Api.Tests;

/// <summary>
/// Synthetic public web pages for web lookup tests, served by address. Robots files are missing, so every page may be
/// fetched; addresses not listed answer 404. Every request is kept for checking.
/// </summary>
public sealed class FakeWeb : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _pages = new(StringComparer.Ordinal);

    public List<Uri> Requests { get; } = [];

    /// <summary>Serves an HTML page whose body holds <paramref name="text"/>, each line as a paragraph.</summary>
    public FakeWeb Page(string address, string text) => Serve(address, () => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent($"<html><body><main>{string.Concat(text.Split('\n').Select(line => $"<p>{WebUtility.HtmlEncode(line)}</p>"))}</main></body></html>", Encoding.UTF8, "text/html"),
    });

    public FakeWeb Serve(string address, Func<HttpResponseMessage> response)
    {
        _pages[new Uri(address).AbsoluteUri] = response;
        return this;
    }

    /// <summary>The pages fetched, robots files left out.</summary>
    public IEnumerable<string> Fetched => Requests.Where(r => r.AbsolutePath != "/robots.txt").Select(r => r.AbsoluteUri);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        var response = _pages.TryGetValue(request.RequestUri!.AbsoluteUri, out var page) ? page() : new HttpResponseMessage(HttpStatusCode.NotFound);
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}
