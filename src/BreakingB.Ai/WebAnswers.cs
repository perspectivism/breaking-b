using System.Text.Json;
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
/// Looks for the answer to a question on the web when nothing Breaking B holds answers it (AI-01), while web lookup is on
/// (AI-04). Only the question is sent. Candidates come only from the search reply's metadata (AI-07), and only pages of
/// CMS, Medicare.gov and Medicare contractors are fetched, with the SEC-06 protections; their words are sent back to the
/// model as data and are never stored.
/// </summary>
public sealed class WebAnswers(NpgsqlDataSource database, Gate gate, PageFetcher fetcher, TimeProvider clock)
{
    public const string PromptVersion = "question-search-1";

    /// <summary>The most pages one question reads.</summary>
    public const int MostPages = 3;

    /// <summary>The most passages of one page a question sends.</summary>
    public const int MostPassages = 3;

    private const string Instructions =
        """
        Search the web for the page where the Centers for Medicare & Medicaid Services (CMS), on www.cms.gov or
        www.medicare.gov, or a Medicare Administrative Contractor answers the question in the user message, which is about
        Medicare Part B payment, coverage, coding or billing. Prefer the newest page. Answer in one short sentence; the
        answer itself is not used.
        """;

    /// <summary>Why the web cannot be searched now, or null.</summary>
    public Task<Unavailable?> AvailableAsync(CancellationToken cancellationToken) => gate.LookupAvailableAsync(cancellationToken);

    /// <summary>The passages found, or why the search did not run. A passage that may hold Level I content is found only where it may be shown and sent.</summary>
    internal async Task<(IReadOnlyList<WebPassage> Passages, Unavailable? Problem)> FindAsync(string question, bool levelOne, bool servesLevelOne, CancellationToken cancellationToken)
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
            new WebSearchRequest(Questions.Feature, PromptVersion, Instructions, [new AiPart("question", JsonSerializer.Serialize(new { question }, JsonSerializerOptions.Web))], Guid.CreateVersion7())
            {
                LevelOne = levelOne,
                BatchRequests = settings.BatchRequests,
                BatchSearches = settings.BatchSearches,
            },
            cancellationToken);
        if (search.Problem is { } problem)
        {
            return ([], problem);
        }

        // At once, since the person waits: a page that cannot be read is left out.
        var pages = await Task.WhenAll(search.Reply!.Pages.Where(Official).Take(MostPages).Select(p => TryFetchAsync(p, cancellationToken)));
        var wanted = new Wanted(LookupFields.Code, null, question, Today);
        return ([.. pages.OfType<FetchedPage>().Where(p => Official(p.Address))
            .SelectMany(p => WebFindings.Passages(p.Text, wanted, mayQuoteLevelOne, mayQuoteDental).Take(MostPassages)
                .Select(text => new WebPassage(Title(p), p.Address, p.RetrievedAt, text)))], null);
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
        var own = page.Markup is { } markup ? PageReader.Html(markup).Title?.Split('|')[0] : Uri.UnescapeDataString(page.Address.Segments[^1]);
        own = string.Join(' ', (own ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return own.Length == 0 || WebFindings.MayHoldLevelOne(own) ? publisher : $"{publisher}, {(own.Length > 120 ? own[..120].TrimEnd() + "…" : own)}";
    }
}
