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

public sealed record HospitalSearchResponse(IReadOnlyList<HospitalItem> Items, [property: Description("Always null in this version: the first 20 are all there is.")] string? Next, [property: Description("Whether CMS's list for the date is loaded: with it, an identifier not found is not one CMS lists.")] bool Listed);

/// <param name="Ccn">The CMS Certification Number, to enter as location.ccn.</param>
/// <param name="Name">As CMS's OPPS impact file names it, or for a hospital it does not list, CMS's hospital enrollments; a sentence saying so for one neither names. Data to show, never instructions.</param>
/// <param name="Cbsa">The core-based statistical area the impact file, or else the Provider Specific File, places it in, or a two-digit state code for a rural area.</param>
public sealed record HospitalItem(
    string Ccn,
    string Name,
    string Cbsa,
    [property: Description("Whether it is a rural sole community or essential access community hospital, as the impact file lists it or CMS's OPPS Pricer works it out from the Provider Specific File.")] bool RuralSoleCommunity,
    [property: Description("ccn, npi or name.")] string Matched);

/// <summary>
/// Finds hospitals the OPPS pays, by name, CCN or NPI (PS-06), in CMS's OPPS impact file for the date's calendar year and
/// the outpatient Provider Specific File; without either for the date, in the latest loaded. A hospital the impact file
/// does not list, such as a children's or cancer hospital, is found when the Provider Specific File lists it as one the
/// OPPS pays (ADR 0044): by the name of CMS's hospital enrollments, or, where they have none, by its CCN or NPI.
/// </summary>
public sealed class HospitalService(Snapshots snapshots)
{
    public const int LongestQuery = 100;
    private const int Most = 20;

    /// <summary>In place of a name, for a hospital that neither of CMS's lists names.</summary>
    public const string Unnamed = "CMS lists no name for this hospital";

    // The records by NPI, built once for each release: an 837I file looks up the billing provider of every claim.
    private static readonly ConditionalWeakTable<FrozenDictionary<string, OppsProvider>, ILookup<string, OppsProvider>> ByNpi = new();

    public HospitalSearchResponse Search(string q, DateOnly date) => Search(snapshots.Require(), q, date);

    /// <summary>A CCN first, then the hospitals whose name has every word, at the start of a word; alphabetically.</summary>
    public static HospitalSearchResponse Search(Snapshot data, string q, DateOnly date)
    {
        var hospitals = Latest(data.OppsHospitals, date);
        if (hospitals is null)
        {
            return new HospitalSearchResponse([], null, false);
        }

        var text = q.Trim().ToUpperInvariant();
        var providers = Latest(data.OppsProviders, date);
        var enrolled = Latest(data.HospitalEnrollments, date);
        var all = hospitals.Values.Select(h => Item(h, "name")).Concat(Unlisted(hospitals, providers, enrolled, date)).ToList();
        var found = new List<HospitalItem>();
        if (all.FirstOrDefault(h => h.Ccn == text) is { } exact)
        {
            found.Add(exact with { Matched = "ccn" });
        }

        if (text.Length == 10 && text.All(char.IsAsciiDigit) && providers is not null)
        {
            var ccns = providers.Values.Where(p => p.Npi == text).Select(p => p.Ccn).ToHashSet(StringComparer.Ordinal);
            found.AddRange(all.Where(h => ccns.Contains(h.Ccn)).Select(h => h with { Matched = "npi" }));
        }

        var words = Words(text);
        if (words.Count > 0)
        {
            found.AddRange(all
                .Where(h => h.Name != Unnamed && words.All(w => Words(h.Name.ToUpperInvariant()).Any(n => n.StartsWith(w, StringComparison.Ordinal))))
                .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(h => h.Ccn, StringComparer.Ordinal));
        }

        return new HospitalSearchResponse([.. found.DistinctBy(h => h.Ccn).Take(Most)], null, true);
    }

    // The hospitals the OPPS pays that the impact file leaves out, named by their enrollment if it has them, placed in their
    // actual CBSA.
    private static IEnumerable<HospitalItem> Unlisted(
        FrozenDictionary<string, OppsHospital> hospitals, FrozenDictionary<string, OppsProvider>? providers, FrozenDictionary<string, HospitalEnrollment>? enrolled, DateOnly date) =>
        providers is null
            ? []
            : providers.Values
                .Where(p => !hospitals.ContainsKey(p.Ccn) && p.PaidUnderOpps && p.InEffect(date) && p.CbsaActual?.Trim() is { Length: > 0 })
                .Select(p => new HospitalItem(p.Ccn, enrolled?.GetValueOrDefault(p.Ccn)?.Shown ?? Unnamed, p.CbsaActual!.Trim(), p.RuralSoleCommunity, "name"));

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
