using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;

namespace BreakingB.Ai;

/// <summary>Who published a page: CMS, a Medicare contractor, or anyone else.</summary>
public sealed record Publisher(string Kind, string Name)
{
    public const string Cms = "cms";
    public const string Contractor = "contractor";
    public const string Other = "other";

    /// <summary>A page a hospital's own price file index lists: the publication it must make public (PS-11). Terms only.</summary>
    public const string PriceFile = "priceFile";

    /// <summary>Only CMS and Medicare contractors can publish a verified finding (AI-04).</summary>
    public bool MayVerify => Kind is Cms or Contractor;
}

/// <summary>What the recorded terms of a kind of publisher permit for findings read from its pages (AI-16, ING-20).</summary>
public sealed record PublisherTerms(string Kind, bool MayStore, bool MayShare, string? Source, string? Quote, DateOnly? VerifiedOn);

/// <summary>The publishers in <c>data/ai/publishers.json</c>, matched by host and its subdomains.</summary>
public static class Publishers
{
    private sealed record Entry(string Name, string Host);

    private sealed record PublisherFile(IReadOnlyList<string> Cms, IReadOnlyList<Entry> Contractors, IReadOnlyList<PublisherTerms> Terms);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly PublisherFile File = Load();

    private static ImmutableList<Entry> synthetic = [];

    /// <summary>The terms recorded for a kind of publisher; a kind with none may be neither stored nor shared.</summary>
    public static PublisherTerms TermsOf(string kind) => File.Terms.FirstOrDefault(t => t.Kind == kind) ?? new(kind, false, false, null, null, null);

    public static Publisher Of(Uri address)
    {
        var host = address.IdnHost.TrimEnd('.');
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            return new Publisher(Publisher.Other, host);
        }

        if (File.Cms.Any(h => Covers(h, host)))
        {
            return new Publisher(Publisher.Cms, "CMS");
        }

        return File.Contractors.Concat(synthetic).FirstOrDefault(c => Covers(c.Host, host)) is { } contractor
            ? new Publisher(Publisher.Contractor, contractor.Name)
            : new Publisher(Publisher.Other, host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host);
    }

    /// <summary>
    /// Adds a made-up contractor for tests, so a screenshot or test can show a verified finding without crediting a made-up
    /// rate to a real one. Its host must be under the <c>example</c> top-level domain, which RFC 2606 reserves, so no real
    /// site can match it.
    /// </summary>
    internal static void AddSynthetic(string name, string host)
    {
        if (!host.EndsWith(".example", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A synthetic publisher's host must be under the reserved example domain.", nameof(host));
        }

        ImmutableInterlocked.Update(ref synthetic, list => list.Any(e => e.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) ? list : list.Add(new Entry(name, host)));
    }

    private static bool Covers(string listed, string host) =>
        host.Equals(listed, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + listed, StringComparison.OrdinalIgnoreCase);

    private static PublisherFile Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("publishers.json")!;
        return JsonSerializer.Deserialize<PublisherFile>(stream, Json)
            ?? throw new InvalidOperationException("publishers.json is empty.");
    }
}
