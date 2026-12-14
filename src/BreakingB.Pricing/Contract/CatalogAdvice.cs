using BreakingB.Catalog;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>What a caller can do about the data a line lacks, by the one load rule (ING-23).</summary>
public sealed class CatalogAdvice(DataCatalog catalog, LoadRights rights, DateOnly today)
{
    public const string LoadPath = "/api/v1/catalog/loads";

    /// <summary>
    /// The state of the data the line lacks, and the load step when the caller may take it. The state is decided by what
    /// the line reports missing and what that needs; the step also loads everything else its payment systems read for
    /// the date that the caller may load, so one step brings all of it (ADR 0045). A line whose code set is missing
    /// names no payment system, so the step loads what every system that reads the missing data reads.
    /// </summary>
    public (CatalogStateBody? State, NextStepBody? Load) For(LineResult line)
    {
        var missing = Reasons(line)
            .Where(r => r.Code == ReasonCodes.NoDataForDate)
            .Select(r => (
                Dataset: catalog.Releases.FirstOrDefault(c => c.Title == r.Details.GetValueOrDefault("source"))?.Dataset,
                Date: DateOnly.TryParse(r.Details.GetValueOrDefault("date"), out var day) ? day : (DateOnly?)null))
            .Where(m => m.Dataset is not null && m.Date is not null)
            .ToList();
        if (missing.Count == 0)
        {
            return (null, null);
        }

        var date = missing[0].Date!.Value;
        var reported = missing.Where(m => m.Date == date).Select(m => m.Dataset!).Distinct().ToList();
        var needed = reported.SelectMany(catalog.Needed).Distinct().ToList();
        var decision = LoadEligibility.Decide(catalog, needed, date, today, rights);
        if (decision.Outcome == LoadOutcome.Price)
        {
            return (null, null);
        }

        var releases = decision.Datasets.Where(d => d.Outcome == decision.Outcome).SelectMany(d => d.Releases).Select(r => r.Id).ToList();
        if (decision.Outcome == LoadOutcome.Load)
        {
            // What else is held, refused or unlisted does not stop the step: the reprice reports it, if a line needs it.
            var others = Systems(line, reported).SelectMany(s => PricingEngine.Standard.Datasets[s]).Distinct().Except(needed).ToList();
            releases.AddRange(LoadEligibility.Decide(catalog, others, date, today, rights).Datasets
                .Where(d => d.Outcome == LoadOutcome.Load)
                .SelectMany(d => d.Releases)
                .Select(r => r.Id));
        }

        releases = [.. releases.Distinct()];
        var state = new CatalogStateBody(Outcome(decision.Outcome), [.. releases.Select(r => r.ToString())]);
        var load = decision.Outcome == LoadOutcome.Load
            ? new NextStepBody { Action = "load", Fills = ["rate"], Request = new RequestBody("POST", LoadPath, new LoadBody { ReleaseIds = releases }) }
            : null;
        return (state, load);
    }

    private static IEnumerable<Reason> Reasons(LineResult line) =>
        new[] { line.Unavailable }
            .Concat(line.Attention.Select(a => a.Reason))
            .Concat(line.Estimates.SelectMany(e => e.Attention.Select(a => a.Reason).Concat(e.Amounts.Values.Select(a => a.Reason))))
            .OfType<Reason>();

    // The payment systems the line's estimates are for; without one, each that reads data the line reports missing.
    private static IEnumerable<string> Systems(LineResult line, IReadOnlyList<string> reported)
    {
        var named = line.Estimates.Select(e => e.System).Distinct().ToList();
        return named.Count > 0
            ? named.Where(PricingEngine.Standard.Datasets.ContainsKey)
            : PricingEngine.Standard.Datasets.Where(s => s.Value.Intersect(reported).Any()).Select(s => s.Key);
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
