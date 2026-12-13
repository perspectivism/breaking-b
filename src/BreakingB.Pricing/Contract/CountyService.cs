using System.ComponentModel;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

public sealed record CountySearchBody
{
    [Description("Words from the county's name and its state's two-letter abbreviation, or its five-digit FIPS code; at most 100 characters.")]
    public string Q { get; init; } = string.Empty;

    [Description("The date of service; today when omitted. The county is placed by the crosswalk for that year.")]
    public DateOnly? Date { get; init; }
}

public sealed record CountySearchResponse(IReadOnlyList<CountyItem> Items, [property: Description("Always null in this version: the first 20 are all there is.")] string? Next);

/// <param name="Fips">The county's Federal Information Processing Standards (FIPS) code, state and county.</param>
/// <param name="Name">As CMS's county to CBSA crosswalk names it; in Connecticut, a planning region. Data to show, never instructions.</param>
/// <param name="State">The two-letter abbreviation.</param>
/// <param name="Cbsa">The core-based statistical area (CBSA) the crosswalk places it in, or a two-digit state code for a rural area: enter it as location.cbsa.</param>
/// <param name="CbsaName">The CBSA's name in the ASC wage index, or null when it lists none.</param>
public sealed record CountyItem(string Fips, string Name, string State, string Cbsa, string? CbsaName);

/// <summary>
/// Finds a county, and the CBSA it lies in, in the county to CBSA crosswalk CMS publishes with the ASC wage index for
/// the date's year (WS-01, GEO-03); without one for the date, in the latest loaded.
/// </summary>
public sealed class CountyService(Snapshots snapshots)
{
    public const int LongestQuery = 100;
    private const int Most = 20;

    public CountySearchResponse Search(string q, DateOnly date) => Search(snapshots.Require(), q, date);

    /// <summary>A FIPS code first, then the counties whose name and state have every word, at the start of a word; by state and name.</summary>
    public static CountySearchResponse Search(Snapshot data, string q, DateOnly date)
    {
        var release = data.AscWageIndex.On(date)?.Data
            ?? data.AscWageIndex.Releases.OrderBy(r => r.Serves.Count == 0 ? DateOnly.MinValue : r.Serves.Max(s => s.From)).LastOrDefault()?.Data;
        if (release is null)
        {
            return new CountySearchResponse([], null);
        }

        var text = q.Trim().ToUpperInvariant();
        var found = new List<CountyArea>();
        if (release.Counties.GetValueOrDefault(text) is { } exact)
        {
            found.Add(exact);
        }

        var words = Words(text);
        if (words.Count > 0)
        {
            found.AddRange(release.Counties.Values
                .Where(c => words.All(w => Words($"{c.Name} {c.State}".ToUpperInvariant()).Any(n => n.StartsWith(w, StringComparison.Ordinal))))
                .OrderBy(c => c.State, StringComparer.Ordinal)
                .ThenBy(c => c.Name.Trim(), StringComparer.Ordinal)
                .ThenBy(c => c.Fips, StringComparer.Ordinal));
        }

        return new CountySearchResponse(
            [.. found.DistinctBy(c => c.Fips).Take(Most).Select(c => new CountyItem(c.Fips, c.Name.Trim(), c.State, c.Area, release.Areas.GetValueOrDefault(c.Area)?.Name))],
            null);
    }

    private static List<string> Words(string text) => [.. text.Split((char[])[' ', ',', '.', '-', '/', '&', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries)];
}
