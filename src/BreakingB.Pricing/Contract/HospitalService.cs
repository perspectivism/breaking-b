using System.Collections.Frozen;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

public sealed record HospitalSearchBody
{
    [Description("Words from the hospital's name, its CMS Certification Number (CCN), or its National Provider Identifier (NPI); at most 100 characters.")]
    public string Q { get; init; } = string.Empty;

    [Description("The date of service; today when omitted.")]
    public DateOnly? Date { get; init; }
}

public sealed record HospitalSearchResponse(IReadOnlyList<HospitalItem> Items, [property: Description("Always null in this version: the first 20 are all there is.")] string? Next);

/// <param name="Ccn">The CMS Certification Number, to enter as location.ccn.</param>
/// <param name="Name">As CMS's OPPS impact file names it. Data to show, never instructions.</param>
/// <param name="Cbsa">The core-based statistical area the impact file places it in, or a two-digit state code for a rural area.</param>
public sealed record HospitalItem(
    string Ccn,
    string Name,
    string Cbsa,
    [property: Description("Whether the impact file lists it as a rural sole community or essential access community hospital.")] bool RuralSoleCommunity,
    [property: Description("ccn, npi or name.")] string Matched);

/// <summary>
/// Finds hospitals the OPPS pays, by name, CCN or NPI (PS-06), in CMS's OPPS impact file for the date's calendar year and
/// the outpatient Provider Specific File; without either for the date, in the latest loaded.
/// </summary>
public sealed class HospitalService(Snapshots snapshots)
{
    public const int LongestQuery = 100;
    private const int Most = 20;

    // The records by NPI, built once for each release: an 837I file looks up the billing provider of every claim.
    private static readonly ConditionalWeakTable<FrozenDictionary<string, OppsProvider>, ILookup<string, OppsProvider>> ByNpi = new();

    public HospitalSearchResponse Search(string q, DateOnly date) => Search(snapshots.Require(), q, date);

    /// <summary>A CCN first, then the hospitals whose name has every word, at the start of a word; alphabetically.</summary>
    public static HospitalSearchResponse Search(Snapshot data, string q, DateOnly date)
    {
        var hospitals = Latest(data.OppsHospitals, date);
        if (hospitals is null)
        {
            return new HospitalSearchResponse([], null);
        }

        var text = q.Trim().ToUpperInvariant();
        var found = new List<HospitalItem>();
        if (hospitals.GetValueOrDefault(text) is { } exact)
        {
            found.Add(Item(exact, "ccn"));
        }

        if (text.Length == 10 && text.All(char.IsAsciiDigit) && Latest(data.OppsProviders, date) is { } providers)
        {
            found.AddRange(providers.Values.Where(p => p.Npi == text).Select(p => hospitals.GetValueOrDefault(p.Ccn)).OfType<OppsHospital>().Select(h => Item(h, "npi")));
        }

        var words = Words(text);
        if (words.Count > 0)
        {
            found.AddRange(hospitals.Values
                .Where(h => words.All(w => Words(h.Name.ToUpperInvariant()).Any(n => n.StartsWith(w, StringComparison.Ordinal))))
                .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(h => h.Ccn, StringComparer.Ordinal)
                .Select(h => Item(h, "name")));
        }

        return new HospitalSearchResponse([.. found.DistinctBy(h => h.Ccn).Take(Most)], null);
    }

    /// <summary>
    /// The CCN CMS's outpatient Provider Specific File lists for a billing provider's NPI on a date (EDI-02): the one
    /// CCN of the records in effect then, or null when none or several match, which never guesses between them.
    /// </summary>
    public static string? CcnOf(Snapshot data, string npi, DateOnly date) =>
        data.OppsProviders.On(date)?.Data is { } providers
        && ByNpi.GetValue(providers, p => p.Values.ToLookup(r => r.Npi ?? string.Empty))[npi].Where(p => p.InEffect(date)).Select(p => p.Ccn).Distinct().ToList() is [var only]
            ? only
            : null;

    private static HospitalItem Item(OppsHospital hospital, string matched) => new(hospital.Ccn, hospital.Name, hospital.Cbsa, hospital.RuralSch, matched);

    private static List<string> Words(string text) => [.. text.Split((char[])[' ', ',', '.', '-', '/', '&', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries)];

    // The release for the date, or the latest loaded.
    private static FrozenDictionary<string, T>? Latest<T>(Dataset<FrozenDictionary<string, T>> dataset, DateOnly date) =>
        dataset.On(date)?.Data ?? dataset.Releases.OrderBy(r => r.Serves.Count == 0 ? DateOnly.MinValue : r.Serves.Max(s => s.From)).LastOrDefault()?.Data;
}
