using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>Part of a page Breaking B fetched to answer a question, with the page's own title and address.</summary>
internal sealed record WebPassage(string Title, Uri Url, DateTimeOffset RetrievedAt, string Text)
{
    public bool LevelOne { get; } = WebFindings.MayHoldLevelOne(Text);
}

/// <summary>
/// Reads the web for an explanation of a code whose description is clipped (AI-14), and for the answer to a question when nothing Breaking B holds answers it (AI-01), while web lookup is on
/// (AI-04). Only the question, with the service it is about named, or the code and its description, is sent. Candidates come only from the search reply's
/// metadata (AI-07), and for a question only pages of CMS, Medicare.gov and Medicare contractors are fetched, all with the
/// SEC-06 protections; their words are sent back to the
/// model as data and are never stored.
/// </summary>
public sealed partial class WebAnswers(NpgsqlDataSource database, Gate gate, PageFetcher fetcher, TimeProvider clock)
{
    public const string PromptVersion = "question-search-1";

    /// <summary>The most pages one question uses.</summary>
    public const int MostPages = 3;

    /// <summary>How long after the first page more are tried, since the person waits.</summary>
    private static readonly TimeSpan LongestReading = TimeSpan.FromSeconds(20);

    /// <summary>The most passages of one page a question sends.</summary>
    public const int MostPassages = 3;

    private const string Instructions =
        """
        Search the web for the page where the Centers for Medicare & Medicaid Services (CMS), on www.cms.gov or
        www.medicare.gov, or a Medicare Administrative Contractor answers the question in the user message, which is about
        Medicare Part B payment, coverage, coding or billing. Prefer the newest page. Answer in one short sentence; the
        answer itself is not used.
        """;

    public const string CodePromptVersion = "code-search-1";

    private const string CodeInstructions =
        """
        Search the web for pages that say what the billing code in the user message is for: its full description, and what
        the service or item is. The description given is clipped. Prefer pages of the Centers for Medicare & Medicaid
        Services (CMS), Medicare contractors and medical publishers. Answer in one short sentence; the answer itself is not
        used.
        """;

    /// <summary>
    /// The passages of pages that name a code, for its explanation (AI-14, ADR 0082): any publisher's, since they say what
    /// a service is and not what Medicare pays, those of CMS and Medicare contractors first. Only the code and its loaded
    /// description are sent.
    /// </summary>
    internal async Task<(IReadOnlyList<WebPassage> Passages, Unavailable? Problem)> ForCodeAsync(string feature, string code, string description, CancellationToken cancellationToken)
    {
        var request = new AiPart("code", JsonSerializer.Serialize(new { code, description }, JsonSerializerOptions.Web));
        return await FindAsync(feature, CodePromptVersion, CodeInstructions, request, new Wanted(LookupFields.Description, code, null, Today),
            CodeShape.IsLevelOne(code), servesLevelOne: true, pages => pages.OrderByDescending(Official), cancellationToken);
    }

    /// <summary>Why the web cannot be searched now, or null.</summary>
    public Task<Unavailable?> AvailableAsync(CancellationToken cancellationToken) => gate.LookupAvailableAsync(cancellationToken);

    /// <summary>The passages found, or why the search did not run. A passage that may hold Level I content is found only where it may be shown and sent.</summary>
    internal Task<(IReadOnlyList<WebPassage> Passages, Unavailable? Problem)> FindAsync(string question, bool levelOne, bool servesLevelOne, CancellationToken cancellationToken) =>
        FindAsync(Questions.Feature, PromptVersion, Instructions, new AiPart("question", JsonSerializer.Serialize(new { question }, JsonSerializerOptions.Web)),
            new Wanted(LookupFields.Code, null, question, Today) { Words = WordsOf(question) }, levelOne, servesLevelOne, pages => pages.Where(Official), cancellationToken);

    // The question's own words, without those a page says everywhere; and where it asks how often, those a limit is stated in.
    private static IReadOnlyList<string> WordsOf(string question) =>
        [.. SaidEverywhere().Replace(question, " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), .. Questions.HowOften().IsMatch(question) ? Frequency : []];

    private static readonly string[] Frequency = ["frequen", "limit", "month", "per", "rolling", "session", "times", "year"];

    [GeneratedRegex(@"\b(?:allow(?:ed|s)?|and|any|are|can|code|cover(?:ed|s)?|does|each|every|for|from|get|has|have|how|its|line|many|may|medicare|much|must|not|often|one|patient|pay|pays|procedure|same|service|services|that|the|this|times|what|when|which|with|year)\b|[^A-Za-z]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SaidEverywhere();

    // A page of the Medicare Coverage Database: a contractor's local coverage determination (LCD) or article, or CMS's own.
    private static bool OfCoverage(Uri page) => Publishers.Of(page).Kind == Publisher.Cms && page.AbsolutePath.StartsWith("/medicare-coverage-database/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a page holds for one Medicare contractor's states only: its own site, or its LCD or article on CMS's.</summary>
    internal static bool OneContractors(Uri page) =>
        Publishers.Of(page).Kind == Publisher.Contractor
        || (OfCoverage(page) && (page.AbsolutePath.EndsWith("/lcd.aspx", StringComparison.OrdinalIgnoreCase) || page.AbsolutePath.EndsWith("/article.aspx", StringComparison.OrdinalIgnoreCase)));

    /// <summary>A draft, which is not in force.</summary>
    [GeneratedRegex(@"^\s*(?:proposed\s+(?:LCD|local\s+coverage)|draft\s+(?:article|LCD))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Draft();

    private const string Evidence = "Summary of Evidence";

    /// <summary>
    /// The part of a page that states a rule. An LCD sets out its evidence after its limits, at more length, and what a society
    /// recommends there is not what Medicare covers. The page's menu names the heading first, so one close to another is not it.
    /// </summary>
    internal static string Rules(Uri page, string text)
    {
        for (var (before, at) = (0, OfCoverage(page) ? text.IndexOf(Evidence, StringComparison.Ordinal) : -1); at >= 0; (before, at) = (at, text.IndexOf(Evidence, at + 1, StringComparison.Ordinal)))
        {
            if (at - before > LongestMenu)
            {
                return text[..at];
            }
        }

        return text;
    }

    private const int LongestMenu = 4_000;

    /// <param name="choose">The pages worth reading, the best first: of what the search found, and again of where they led.</param>
    private async Task<(IReadOnlyList<WebPassage> Passages, Unavailable? Problem)> FindAsync(
        string feature, string promptVersion, string instructions, AiPart request, Wanted wanted, bool levelOne, bool servesLevelOne, Func<IEnumerable<Uri>, IEnumerable<Uri>> choose, CancellationToken cancellationToken)
    {
        AiSettings settings;
        bool mayQuoteLevelOne, mayQuoteDental;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            settings = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
            mayQuoteLevelOne = servesLevelOne && (await CptState.ReadAsync(connection, Today)).MaySend(Destinations.Foundry);
            mayQuoteDental = await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content");
        }

        var search = await gate.SearchAsync(
            new WebSearchRequest(feature, promptVersion, instructions, [request], Guid.CreateVersion7())
            {
                ReadByModel = true,
                LevelOne = levelOne,
                BatchRequests = settings.BatchRequests,
                BatchSearches = settings.BatchSearches,
            },
            cancellationToken);
        if (search.Problem is { } problem)
        {
            return ([], problem);
        }

        // Some at once, since the person waits. One that cannot be read, or says nothing of what is wanted, makes room for
        // the next the search found.
        var candidates = new Queue<Uri>(choose(search.Reply!.Pages));
        var useful = new List<WebPassage[]>();
        var started = clock.GetTimestamp();
        while (useful.Count < MostPages && candidates.Count > 0 && clock.GetElapsedTime(started) < LongestReading)
        {
            var next = new List<Uri>();
            while (next.Count < MostPages - useful.Count && candidates.TryDequeue(out var candidate))
            {
                next.Add(candidate);
            }

            var pages = await Task.WhenAll(next.Select(p => TryFetchAsync(p, cancellationToken)));
            useful.AddRange(pages.OfType<FetchedPage>().Where(p => choose([p.Address]).Any() && !(wanted.Code is null && Draft().IsMatch(Own(p))))
                .Select(p => WebFindings.Passages(wanted.Code is null ? Rules(p.Address, p.Text) : p.Text, wanted, mayQuoteLevelOne, mayQuoteDental).Take(MostPassages)
                    .Select(text => new WebPassage(Title(p), p.Address, p.RetrievedAt, text)).ToArray())
                .Where(passages => passages.Length > 0));
        }

        return ([.. useful.SelectMany(passages => passages)], null);
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>Whether a page is of CMS, its site for people with Medicare, or a Medicare contractor.</summary>
    internal static bool Official(Uri address) =>
        Publishers.Of(address).MayVerify
        || (address.Scheme == Uri.UriSchemeHttps && (address.IdnHost.Equals("medicare.gov", StringComparison.OrdinalIgnoreCase) || address.IdnHost.EndsWith(".medicare.gov", StringComparison.OrdinalIgnoreCase)));

    private async Task<FetchedPage?> TryFetchAsync(Uri address, CancellationToken cancellationToken)
    {
        if (PageFetcher.Problem(address) is not null)
        {
            return null;
        }

        try
        {
            var page = await fetcher.FetchAsync(address, cancellationToken);
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await WebLookup.RecordAsync(connection, page, cancellationToken);
            return page;
        }
        catch (FetchException)
        {
            return null;
        }
    }

    // The page's own title, or its file's name, after who publishes it. Text from a page, so it is short and plain.
    private static string Title(FetchedPage page)
    {
        var publisher = page.Address.IdnHost.EndsWith("medicare.gov", StringComparison.OrdinalIgnoreCase) ? "Medicare.gov" : Publishers.Of(page.Address).Name;
        var own = Own(page);
        return own.Length == 0 || WebFindings.MayHoldLevelOne(own) ? publisher : $"{publisher}, {(own.Length > 120 ? own[..120].TrimEnd() + "…" : own)}";
    }

    private static string Own(FetchedPage page)
    {
        var own = page.Markup is { } markup ? PageReader.Html(markup).Title?.Split('|')[0] : Uri.UnescapeDataString(page.Address.Segments[^1]);
        return string.Join(' ', (own ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
