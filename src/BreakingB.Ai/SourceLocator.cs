using System.Globalization;
using System.Text.Json;
using BreakingB.Admin;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>
/// Source location search (AI-15): when a dataset's landing page moved, Foundry's web search tool looks for the new one
/// from the dataset's name and release period only. Candidates come only from the search reply's metadata (AI-07); each
/// is fetched with the SEC-06 protections and recorded, and ingestion decides what it is.
/// </summary>
public sealed class SourceLocator(NpgsqlDataSource database, Gate gate, PageFetcher fetcher)
{
    public const string Feature = "source_location";
    public const string PromptVersion = "source-location-1";
    public const int MostCandidates = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string Instructions =
        """
        Search the web for the page on the Centers for Medicare & Medicaid Services (CMS) website, www.cms.gov, that now
        lists the releases of the CMS dataset named in the user message, for the release period given. Prefer the page
        that links the files themselves. Answer in one short sentence; the answer itself is not used.
        """;

    /// <summary>Exactly what the search sends: the dataset's name and the release period.</summary>
    public static IReadOnlyDictionary<string, string> Sent(string dataset, int year) =>
        new SortedDictionary<string, string>(StringComparer.Ordinal) { ["dataset"] = dataset, ["period"] = year.ToString(CultureInfo.InvariantCulture) };

    /// <summary>Searches once, within the web lookup limits (AI-08, ADM-11); the candidate pages, or why there are none.</summary>
    public async Task<(IReadOnlyList<Uri> Candidates, Unavailable? Problem)> SearchAsync(string dataset, int year, CancellationToken cancellationToken)
    {
        AiSettings settings;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            settings = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
        }

        var search = await gate.SearchAsync(
            new WebSearchRequest(Feature, PromptVersion, Instructions, [new AiPart("dataset", JsonSerializer.Serialize(Sent(dataset, year), Json))], Guid.CreateVersion7())
            {
                ReadByModel = false,
                BatchRequests = settings.BatchRequests,
                BatchSearches = settings.BatchSearches,
            },
            cancellationToken);
        return search.Problem is { } problem ? ([], problem) : ([.. search.Reply!.Pages.Take(MostCandidates)], null);
    }

    /// <summary>Fetches a candidate with the SEC-06 protections and records the fetch; null with the reason when it cannot be read.</summary>
    public async Task<(FetchedPage? Page, string? Problem)> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        if (PageFetcher.Problem(address) is { } problem)
        {
            return (null, problem);
        }

        try
        {
            var page = await fetcher.FetchAsync(address, cancellationToken);
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await WebLookup.RecordAsync(connection, page, cancellationToken);
            return (page, null);
        }
        catch (FetchException e)
        {
            return (null, e.Message);
        }
    }

    /// <summary>Whether source location search can run now: it needs web lookup on (AI-04 disclosure).</summary>
    public Task<Unavailable?> AvailableAsync(CancellationToken cancellationToken) => gate.LookupAvailableAsync(cancellationToken);
}
