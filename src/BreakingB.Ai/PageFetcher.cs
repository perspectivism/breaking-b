using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using AngleSharp.Dom;

namespace BreakingB.Ai;

public enum FetchFailure
{
    /// <summary>Not a public HTTPS address, or a redirect to one that is not.</summary>
    NotAllowed,

    /// <summary>The site's robots.txt asks not to fetch the page.</summary>
    Blocked,

    /// <summary>Larger than <see cref="PageFetcher.MostBytes"/>, or past a limit of <see cref="PageReader"/>.</summary>
    TooLarge,

    /// <summary>Not a web page, plain text or PDF, or not readable as one.</summary>
    WrongContent,

    /// <summary>No answer in time, an error status, or too many redirects.</summary>
    Unavailable,
}

public sealed class FetchException(FetchFailure failure, string message) : Exception(message)
{
    public FetchFailure Failure { get; } = failure;
}

/// <summary>A page Breaking B fetched itself: its address after redirects, its text with rows kept, and links on it.</summary>
public sealed record FetchedPage(Uri Address, string ContentType, string Text, string Sha256, long Length, DateTimeOffset RetrievedAt, IReadOnlyList<Uri> Links)
{
    /// <summary>A web page's markup, for reading its links as ingestion does (AI-15); null for other content.</summary>
    public string? Markup { get; init; }
}

/// <summary>
/// Fetches pages anywhere on the public web for web lookup, with the server-side request forgery (SSRF) protections of
/// SEC-06: HTTPS on the standard port only; every address the host resolves to must be public, and the connection goes
/// to the address that was checked, so a second resolution cannot swap in an internal one; every redirect is checked
/// again; size, time and the work of reading are limited; and a site's robots.txt is respected. Page text is untrusted data (SEC-02).
/// </summary>
public sealed class PageFetcher(HttpClient client, TimeProvider time)
{
    public const int MostBytes = 5 * 1024 * 1024;
    public const int MostRedirects = 5;
    public const int MostLinks = 200;
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    public const string UserAgent = "BreakingB/0.0 (+https://github.com/perspectivism/breaking-b)";

    /// <summary>The name a robots.txt group can use for Breaking B.</summary>
    public const string RobotName = "breakingb";

    private static readonly TimeSpan RobotsKept = TimeSpan.FromHours(24);
    private const int MostRobots = 1000;

    // One page is read at a time, so that pages at their limits never add up.
    private static readonly SemaphoreSlim Reading = new(1, 1);
    private readonly ConcurrentDictionary<string, (Robots Rules, DateTimeOffset Until)> _robots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The production client: no proxy, no automatic redirects, and connections only to public addresses.</summary>
    public static HttpClient CreateClient() =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = (context, cancellationToken) => ConnectPublicAsync(context.DnsEndPoint, Dns.GetHostAddressesAsync, cancellationToken),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            UseCookies = false,
            UseProxy = false,
        })
        {
            Timeout = Limit,
        };

    public async Task<FetchedPage> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            if (!(await RobotsAsync(address, limit.Token)).Allows(address))
            {
                throw new FetchException(FetchFailure.Blocked, $"{address.Host} asks robots not to fetch this page.");
            }

            using var response = await GetAsync(address, limit.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new FetchException(FetchFailure.Unavailable, $"The page returned {(int)response.StatusCode}.");
            }

            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (type is not ("text/html" or "application/xhtml+xml" or "text/plain" or "text/csv" or "application/json" or "application/pdf"))
            {
                throw new FetchException(FetchFailure.WrongContent, "The page is not a web page, plain text, a CSV or JSON file, or a PDF.");
            }

            if (response.Content.Headers.ContentLength > MostBytes)
            {
                throw new FetchException(FetchFailure.TooLarge, "The page is too large to check.");
            }

            var bytes = await ReadAsync(response, limit.Token);
            // The address as it is shown and stored: no default port, whatever form the request was built in.
            var final = new Uri(response.RequestMessage!.RequestUri!.AbsoluteUri);
            var (text, links) = await ReadOneAsync(type, bytes, final, limit.Token);
            return new FetchedPage(final, type, text, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, time.GetUtcNow(), links)
            {
                Markup = type is "text/html" or "application/xhtml+xml" ? System.Text.Encoding.UTF8.GetString(bytes) : null,
            };
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Say which failure it was. A failed TLS handshake (SecureConnectionError) is most often a certificate that
            // cannot be verified, such as one whose site leaves out its intermediate certificate where the network
            // allows no download of it; it is not a slow site.
            throw new FetchException(FetchFailure.Unavailable, e switch
            {
                OperationCanceledException => "The page could not be read in time.",
                HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "No secure connection could be made to the site, most often because its certificate could not be verified, so the page was not read.",
                _ => "The page could not be reached.",
            });
        }
    }

    /// <summary>Why an address may not be fetched, or null. Hosts are checked again once resolved.</summary>
    public static string? Problem(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps)
        {
            return "Only HTTPS addresses are fetched.";
        }

        if (!address.IsDefaultPort || address.UserInfo.Length > 0)
        {
            return "Only the standard HTTPS port, with no user name, is fetched.";
        }

        if (address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            return IPAddress.TryParse(address.IdnHost.Trim('[', ']'), out var ip) && IsPublic(ip) ? null : "The address is not public.";
        }

        var host = address.IdnHost.TrimEnd('.');
        return address.HostNameType != UriHostNameType.Dns || !host.Contains('.') || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            ? "The host is not a public name."
            : null;
    }

    /// <summary>
    /// Whether an address is global unicast: not loopback, private, link-local, shared, reserved, multicast,
    /// documentation, or a translation prefix that could lead to any of these.
    /// </summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        Span<byte> b = stackalloc byte[16];
        if (!address.TryWriteBytes(b, out var length))
        {
            return false;
        }

        if (length == 4)
        {
            return !(b[0] is 0 or 10 or 127 or >= 224
                || (b[0] == 100 && b[1] is >= 64 and <= 127)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
                || (b[0] == 192 && b[1] == 88 && b[2] == 99)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 198 && b[1] is 18 or 19)
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                || (b[0] == 203 && b[1] == 0 && b[2] == 113));
        }

        // Global unicast is 2000::/3; within it, documentation, Teredo, 6to4 and benchmarking ranges are left out.
        return (b[0] & 0xE0) == 0x20
            && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
            && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] <= 0x01)
            && !(b[0] == 0x20 && b[1] == 0x02)
            && !(b[0] == 0x3F && b[1] == 0xFF);
    }

    /// <summary>
    /// Resolves the host, refuses it unless every address is public, and connects to one of the checked addresses.
    /// </summary>
    internal static async ValueTask<Stream> ConnectPublicAsync(
        DnsEndPoint endPoint, Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken cancellationToken)
    {
        var addresses = IPAddress.TryParse(endPoint.Host, out var literal) ? [literal] : await resolve(endPoint.Host, cancellationToken);
        if (addresses.Length == 0 || !addresses.All(IsPublic))
        {
            throw new HttpRequestException($"{endPoint.Host} does not resolve only to public addresses.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri address, CancellationToken cancellationToken)
    {
        for (var hop = 0; hop <= MostRedirects; hop++)
        {
            if (Problem(address) is { } problem)
            {
                throw new FetchException(FetchFailure.NotAllowed, problem);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
            {
                return response;
            }

            response.Dispose();
            address = new Uri(address, location);
        }

        throw new FetchException(FetchFailure.Unavailable, "The page redirects too many times.");
    }

    private static async Task<byte[]> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MostBytes + 1];
        var length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        return length <= MostBytes ? buffer[..length] : throw new FetchException(FetchFailure.TooLarge, "The page is too large to check.");
    }

    private static async Task<(string Text, IReadOnlyList<Uri> Links)> ReadOneAsync(string type, byte[] bytes, Uri address, CancellationToken cancellationToken)
    {
        await Reading.WaitAsync(cancellationToken);
        try
        {
            return Read(type, bytes, address, cancellationToken);
        }
        finally
        {
            Reading.Release();
        }
    }

    private static (string Text, IReadOnlyList<Uri> Links) Read(string type, byte[] bytes, Uri address, CancellationToken cancellationToken)
    {
        if (type == "application/pdf")
        {
            return (Lines(PageReader.Pdf(bytes, cancellationToken)), []);
        }

        var text = System.Text.Encoding.UTF8.GetString(bytes);
        // Hospital price files are CSV or JSON (PS-11): read as text, like a plain text page.
        if (type is "text/plain" or "text/csv" or "application/json")
        {
            return (Lines(text), []);
        }

        var document = PageReader.Html(text);
        var links = document.QuerySelectorAll("a[href]")
            .Select(a => Uri.TryCreate(address, a.GetAttribute("href"), out var link) ? link : null)
            .Where(link => link is not null && link.Scheme == Uri.UriSchemeHttps)
            .Select(link => new UriBuilder(link!) { Fragment = "" }.Uri)
            .Distinct()
            .Take(MostLinks)
            .ToList();
        foreach (var part in document.QuerySelectorAll("script, style, noscript, template").ToList())
        {
            part.Remove();
        }

        return (Lines(Rows(document.Body)), links);
    }

    /// <summary>
    /// A page's text with its rows kept: one line per paragraph, heading or table row, with a tab between cells, so a
    /// check can tell what belongs to an amount (AI-04). Spaces are folded and empty lines dropped.
    /// </summary>
    internal static string Lines(string text) => string.Join('\n', text.ReplaceLineEndings("\n").Split('\n')
        .Select(line => string.Join('\t', line.Split('\t').Select(cell => string.Join(' ', cell.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))))
        .Where(line => line.AsSpan().Trim('\t').Length > 0));

    private static readonly HashSet<string> Blocks = new(StringComparer.Ordinal)
    {
        "address", "article", "aside", "blockquote", "br", "caption", "dd", "div", "dl", "dt", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5",
        "h6", "header", "hr", "li", "main", "nav", "ol", "option", "p", "pre", "section", "summary", "table", "tbody", "tfoot", "thead", "tr", "ul",
    };

    // Walks the page without recursion, since its depth is the page's to choose. Each text node is a word boundary, so a
    // link never runs into the next; inside a cell, blocks are spaces, unless it holds a table of its own.
    private static string Rows(INode? body)
    {
        var text = new System.Text.StringBuilder();
        var cells = new Stack<bool>([false]);
        var node = body;
        while (node is not null)
        {
            if (node is IText words)
            {
                text.Append(' ').Append(words.Data.ReplaceLineEndings(" ").Replace('\t', ' '));
            }
            else if (node is IElement opened)
            {
                if (opened.LocalName is "table")
                {
                    cells.Push(false);
                }

                if (Blocks.Contains(opened.LocalName))
                {
                    text.Append(cells.Peek() ? ' ' : '\n');
                }

                if (opened.LocalName is "td" or "th")
                {
                    cells.Push(true);
                }
            }

            if (node.FirstChild is { } child)
            {
                node = child;
                continue;
            }

            while (node is not null)
            {
                Close(node);
                if (node == body)
                {
                    return text.ToString();
                }

                if (node.NextSibling is { } next)
                {
                    node = next;
                    break;
                }

                node = node.Parent;
            }
        }

        return text.ToString();

        void Close(INode closed)
        {
            if (closed is not IElement element)
            {
                return;
            }

            if (element.LocalName is "td" or "th")
            {
                cells.Pop();

                // A cell spanning several columns counts as that many, so a row lines up with its heading.
                var span = int.TryParse(element.GetAttribute("colspan"), out var columns) ? Math.Clamp(columns, 1, 50) : 1;
                var last = element.NextElementSibling is null;
                text.Append('\t', last ? span - 1 : span);
            }

            if (element.LocalName is "table")
            {
                cells.Pop();
            }

            if (Blocks.Contains(element.LocalName))
            {
                text.Append(cells.Peek() ? ' ' : '\n');
            }
        }
    }

    /// <summary>
    /// The site's robots.txt rules (RFC 9309), kept for a day. A missing file allows everything; a server error or no
    /// answer disallows everything, as the RFC asks.
    /// </summary>
    private async Task<Robots> RobotsAsync(Uri address, CancellationToken cancellationToken)
    {
        var key = address.IdnHost;
        if (_robots.TryGetValue(key, out var kept) && kept.Until > time.GetUtcNow())
        {
            return kept.Rules;
        }

        Robots rules;
        try
        {
            using var response = await GetAsync(new Uri(address, "/robots.txt"), cancellationToken);
            var status = (int)response.StatusCode;
            rules = status == 200 ? Robots.Parse(System.Text.Encoding.UTF8.GetString(await ReadAsync(response, cancellationToken)), RobotName)
                : status is >= 400 and < 500 ? Robots.All
                : Robots.None;
        }
        catch (FetchException e) when (e.Failure is FetchFailure.TooLarge or FetchFailure.Unavailable)
        {
            rules = Robots.None;
        }

        if (_robots.Count >= MostRobots)
        {
            _robots.Clear();
        }

        _robots[key] = (rules, time.GetUtcNow() + RobotsKept);
        return rules;
    }
}

/// <summary>The rules of one robots.txt group for Breaking B: the longest matching path wins, and Allow wins a tie.</summary>
internal sealed class Robots(IReadOnlyList<(bool Allow, string Path)> rules)
{
    public static readonly Robots All = new([]);
    public static readonly Robots None = new([(false, "/")]);

    public bool Allows(Uri address)
    {
        var path = address.PathAndQuery;
        var best = (Allow: true, Length: -1);
        foreach (var (allow, pattern) in rules)
        {
            if (pattern.Length > 0 && Matches(pattern, path) && (pattern.Length > best.Length || (pattern.Length == best.Length && allow)))
            {
                best = (allow, pattern.Length);
            }
        }

        return best.Allow;
    }

    /// <summary>Uses the group naming <paramref name="name"/>, or else the <c>*</c> group; rules of groups with the same name are merged.</summary>
    public static Robots Parse(string text, string name)
    {
        var named = new List<(bool, string)>();
        var any = new List<(bool, string)>();
        var agents = new List<string>();
        var inRules = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var field = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (field == "user-agent")
            {
                if (inRules)
                {
                    agents.Clear();
                    inRules = false;
                }

                agents.Add(value.ToLowerInvariant());
            }
            else if (field is "allow" or "disallow")
            {
                inRules = true;
                var rule = (field == "allow", value);
                if (agents.Contains(name))
                {
                    named.Add(rule);
                }

                if (agents.Contains("*"))
                {
                    any.Add(rule);
                }
            }
        }

        return new Robots(named.Count > 0 ? named : any);
    }

    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var parts = (anchored ? pattern[..^1] : pattern).Split('*');
        if (!path.StartsWith(parts[0], StringComparison.Ordinal))
        {
            return false;
        }

        var at = parts[0].Length;
        for (var i = 1; i < parts.Length; i++)
        {
            var found = path.IndexOf(parts[i], at, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            at = found + parts[i].Length;
        }

        return !anchored || at == path.Length || (parts.Length > 1 && path.EndsWith(parts[^1], StringComparison.Ordinal));
    }
}
