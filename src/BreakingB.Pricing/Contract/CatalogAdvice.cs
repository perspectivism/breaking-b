using BreakingB.Catalog;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>What a caller can do about the data a line lacks, by the one load rule (ING-23).</summary>
public sealed class CatalogAdvice(DataCatalog catalog, LoadRights rights, DateOnly today)
{
    public const string LoadPath = "/api/v1/catalog/loads";

    /// <summary>The state of the data the line lacks, and the load step when the caller may take it.</summary>
    public (CatalogStateBody? State, NextStepBody? Load) For(LineResult line)
    {
        var missing = line.Attention.Select(a => a.Reason)
            .Concat(line.Estimates.SelectMany(e => e.Attention).Select(a => a.Reason))
            .Prepend(line.Unavailable)
            .OfType<Reason>()
            .FirstOrDefault(r => r.Code == ReasonCodes.NoDataForDate);
        if (missing is null
            || !missing.Details.TryGetValue("source", out var title)
            || !DateOnly.TryParse(missing.Details.GetValueOrDefault("date"), out var date)
            || catalog.Releases.FirstOrDefault(r => r.Title == title) is not { } known)
        {
            return (null, null);
        }

        var decision = LoadEligibility.Decide(catalog, catalog.Needed(known.Dataset), date, today, rights);
        var releases = decision.Datasets.Where(d => d.Outcome == decision.Outcome).SelectMany(d => d.Releases).Select(r => r.Id).Distinct().ToList();
        var state = new CatalogStateBody(Outcome(decision.Outcome), [.. releases.Select(r => r.ToString())]);
        var load = decision.Outcome == LoadOutcome.Load
            ? new NextStepBody { Action = "load", Fills = ["rate"], Request = new RequestBody("POST", LoadPath, new LoadBody { ReleaseIds = releases }) }
            : null;
        return decision.Outcome == LoadOutcome.Price ? (null, null) : (state, load);
    }

    private static string Outcome(LoadOutcome outcome) => outcome switch
    {
        LoadOutcome.Load => "load",
        LoadOutcome.AskAdmin => "askAdmin",
        LoadOutcome.Loading => "loading",
        LoadOutcome.NeedsAdminReview => "needsAdminReview",
        LoadOutcome.NotListed => "notListed",
        LoadOutcome.NotPublishedYet => "notPublishedYet",
        _ => "price",
    };
}
