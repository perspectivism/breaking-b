namespace BreakingB.Catalog;

/// <summary>What a request can do about data it needs, from best to worst: of several, the worst counts.</summary>
public enum LoadOutcome
{
    /// <summary>Everything is loaded: price.</summary>
    Price,

    /// <summary>The caller may load what is missing.</summary>
    Load,

    /// <summary>Only an Admin may load it.</summary>
    AskAdmin,

    Loading,

    NeedsAdminReview,

    /// <summary>No release is listed for a past date.</summary>
    NotListed,

    NotPublishedYet,
}

/// <summary>What the caller may load. An Admin may load any release.</summary>
/// <param name="YearsBack">How many calendar years back, or null for no limit.</param>
public sealed record LoadRights(bool IsAdmin, bool MayLoad, int? YearsBack)
{
    public static LoadRights Admin { get; } = new(true, true, null);

    public LoadRefusal? Refuses(CatalogRelease release, DateOnly today) =>
        IsAdmin ? null
        : !MayLoad ? LoadRefusal.NotPermitted
        : !release.TermsVerified ? LoadRefusal.TermsUnverified
        : YearsBack is { } years && release.Year < today.Year - years ? LoadRefusal.TooOld
        : null;
}

public enum LoadRefusal
{
    NeedsAdminReview,
    NotFound,
    NotPermitted,
    TermsUnverified,
    TooOld,
}

/// <param name="Releases">The releases the outcome is about.</param>
public sealed record DatasetOutcome(string Dataset, LoadOutcome Outcome, IReadOnlyList<CatalogRelease> Releases);

/// <param name="PaidLookupPermitted">Whether the missing dates may be looked up on the web (AI-04).</param>
public sealed record LoadDecision(LoadOutcome Outcome, IReadOnlyList<DatasetOutcome> Datasets, bool PaidLookupPermitted);

/// <summary>The one rule, for every channel, about data a request needs and does not have (ING-23).</summary>
public static class LoadEligibility
{
    public static LoadDecision Decide(
        DataCatalog catalog, IReadOnlyCollection<string> needed, DateOnly date, DateOnly today, LoadRights permission)
    {
        var outcomes = needed.Select(dataset => Decide(catalog, dataset, date, today, permission)).ToList();
        var missing = outcomes.Where(o => o.Outcome != LoadOutcome.Price).ToList();
        return new LoadDecision(
            outcomes.Select(o => o.Outcome).DefaultIfEmpty(LoadOutcome.Price).Max(),
            outcomes,
            missing.Count > 0 && missing.All(o => o.Outcome is LoadOutcome.AskAdmin or LoadOutcome.NotListed));
    }

    /// <summary>
    /// For code search: when no code set is loaded for the date and the caller may load one that covers it, the releases
    /// to load (ING-23, SRCH-02); null otherwise. REST and MCP answer the same.
    /// </summary>
    public static IReadOnlyList<Guid>? CodeSetToLoad(DataCatalog catalog, DateOnly date, DateOnly today, LoadRights permission) =>
        Decide(catalog, catalog.Needed(SearchService.CodeDataset), date, today, permission) is { Outcome: LoadOutcome.Load } decision
            ? [.. decision.Datasets.Where(d => d.Outcome == LoadOutcome.Load).SelectMany(d => d.Releases).Select(r => r.Id).Distinct()]
            : null;

    private static DatasetOutcome Decide(DataCatalog catalog, string dataset, DateOnly date, DateOnly today, LoadRights permission)
    {
        if (catalog.Ready.Any(r => r.Dataset == dataset && r.From <= date && date < r.Until))
        {
            return new DatasetOutcome(dataset, LoadOutcome.Price, []);
        }

        // The last period to start by then, within the year: until a file is read, its link is all there is to go by.
        var all = catalog.Releases.Where(r => r.Dataset == dataset).ToList();
        var candidates = all.Where(r => r.Year == date.Year && r.Start <= date).ToList();
        if (candidates.Any(r => r.Month is not null))
        {
            var last = candidates.Max(r => r.Start);
            candidates = [.. candidates.Where(r => r.Start == last)];
        }

        candidates = [.. candidates.Where(r => r.Status != CatalogStatus.ReadyToPrice)];
        if (candidates.Count == 0)
        {
            var known = all.Select(r => r.Until ?? r.Start).DefaultIfEmpty(today.AddDays(1)).Max();
            return new DatasetOutcome(dataset, date >= known ? LoadOutcome.NotPublishedYet : LoadOutcome.NotListed, []);
        }

        foreach (var (status, outcome) in new[] { (CatalogStatus.Loading, LoadOutcome.Loading), (CatalogStatus.AvailableToLoad, LoadOutcome.Load) })
        {
            // What its terms do not permit is for an Admin to review, whoever asks.
            if (candidates.Where(r => r.Status == status && (outcome == LoadOutcome.Loading || r.TermsVerified)).ToList() is { Count: > 0 } found)
            {
                var refused = outcome == LoadOutcome.Load && found.Any(r => permission.Refuses(r, today) is not null);
                return new DatasetOutcome(dataset, refused ? LoadOutcome.AskAdmin : outcome, found);
            }
        }

        return new DatasetOutcome(dataset, LoadOutcome.NeedsAdminReview, candidates);
    }
}
