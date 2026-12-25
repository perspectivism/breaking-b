using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace BreakingB.Catalog;

/// <summary>
/// The everyday names and abbreviations of CMS's groups of services (SRCH-01, ADR 0073): "office visit" is CMS's
/// "Office E&amp;M - New" and "Office E&amp;M - Established". Names only: which codes a group has is CMS's to say, in its
/// Restructured BETOS Classification System. A search that is no everyday name is matched with the groups' own names.
/// </summary>
internal static partial class ServiceGroups
{
    /// <summary>The dataset that gives the groups.</summary>
    internal const string Dataset = "service-groups";

    private const string OfficeNew = "Office E&M - New", OfficeEstablished = "Office E&M - Established", Emergency = "Emergency Department E&M",
        HospitalInitial = "Hospital E&M - Initial", HospitalSubsequent = "Hospital E&M - Subsequent", Critical = "Critical Care E&M",
        Nursing = "SNF E&M", Home = "Home E&M", CareManagement = "Transitional Care Management";

    private static readonly string[] Vaccines = ["Vaccine Administration", "Vaccine Product"];

    // Each list of names, with the groups they mean, the likeliest first. A group is found by any part of its name, so the
    // last entry of the first list is every other evaluation and management group.
    private static readonly (string[] Names, string[] Groups)[] Everyday =
    [
        (["evaluation management", "e/m", "e/m visit", "visit"], [OfficeNew, OfficeEstablished, Emergency, HospitalInitial, HospitalSubsequent, Critical, Nursing, Home, "E&M"]),
        (["clinic visit", "doctor visit", "office e/m", "office outpatient visit", "office visit", "outpatient visit", "physician visit"], [OfficeNew, OfficeEstablished]),
        (["new patient", "new patient e/m", "new patient office visit", "new patient visit"], [OfficeNew]),
        (["established patient", "established patient e/m", "established patient office visit", "established patient visit", "follow up visit"], [OfficeEstablished]),
        (["ed visit", "emergency department visit", "emergency room", "emergency room visit", "emergency visit", "er", "er visit"], [Emergency]),
        (["hospital e/m", "hospital visit", "inpatient visit"], [HospitalInitial, HospitalSubsequent]),
        (["critical care visit"], [Critical]),
        (["nursing facility visit", "nursing home", "nursing home visit", "snf visit"], [Nursing]),
        (["home e/m", "home visit", "house call"], [Home]),
        (["annual wellness exam", "awv", "wellness visit"], ["Annual Wellness Visits"]),
        (["phone call", "phone visit", "telephone call", "telephone visit"], ["Telephone Services"]),
        (["ccm", "tcm"], [CareManagement]),
        (["eye exam"], ["Ophthalmological E&M"]),
        (["back brace"], ["Lumbar Sacral Orthosis"]),
        (["blood draw"], ["Venipuncture"]),
        (["cbc"], ["Blood Count"]),
        (["ecg", "ekg"], ["Electrocardiogram"]),
        (["echo", "echocardiogram"], ["Echocardiography"]),
        (["knee brace"], ["Knee Orthosis"]),
    ];

    // CMS has one group for giving every vaccine and one for the vaccines, so a shot is their codes whose description also
    // names the disease, or the vaccine by the abbreviation short descriptions use. A PostgreSQL regular expression.
    private static readonly (string[] Names, string About)[] Shots =
    [
        (["covid shot", "covid vaccine", "covid-19 shot", "covid-19 vaccine"], @"\m(covid|sars-?cov)"),
        (["flu", "flu shot", "flu vaccine", "influenza shot", "influenza vaccine"], @"\m(influenza|flu\M|(a|cc)?iiv|laiv|riv)"),
        (["hep b shot", "hep b vaccine", "hepatitis b shot", "hepatitis b vaccine"], @"\mhep(atitis)? ?b"),
        (["pneumococcal shot", "pneumococcal vaccine", "pneumonia shot", "pneumonia vaccine"], @"\m(pneumo|pcv|ppsv)"),
    ];

    // Names of one word that mean something else beside other words: "tablet er" is extended release.
    private static readonly string[] OnlyAlone = ["em", "er", "visit"];

    // Beside one of these, "flu" is the disease and not its vaccine.
    private static readonly string[] Tests = ["antigen", "pcr", "swab", "test", "testing"];

    private static readonly FrozenDictionary<string, (string[] Groups, string? About)> ByName =
        Everyday.SelectMany(e => e.Names.Select(n => (Key: Key(n), e.Groups, About: (string?)null)))
            .Concat(Shots.SelectMany(s => s.Names.Select(n => (Key: Key(n), Groups: Vaccines, About: (string?)s.About))))
            .ToFrozenDictionary(e => e.Key, e => (e.Groups, e.About), StringComparer.Ordinal);

    // The names with their words, for a search that says more than a name: the one with the most words is meant.
    private static readonly (string[] Words, string Key)[] Longer =
        [.. ByName.Keys.Except(OnlyAlone).Select(k => (Words: k.Split(' '), Key: k)).OrderByDescending(n => n.Words.Length).ThenBy(n => n.Key, StringComparer.Ordinal)];

    /// <summary>The groups the search is an everyday name of, or holds one of, the likeliest first; none when it does not.</summary>
    internal static IReadOnlyList<string> Of(string q) => Name(q) is { } name ? ByName[name].Groups : [];

    /// <summary>What a description must say besides, when the everyday name is only part of its groups; null when it is all of them.</summary>
    internal static string? About(string q) => Name(q) is { } name ? ByName[name].About : null;

    /// <summary>
    /// The words of the search beside the everyday name, as in "knee brace hinged", which narrow its groups to the
    /// descriptions that have them: a PostgreSQL text query, the last word, unless a number, taken as still being typed.
    /// Null when there are none.
    /// </summary>
    internal static string? Besides(string q) => Others(q) is { Count: > 0 } others ? string.Join(" & ", others) + (Typing(q) is null ? string.Empty : ":*") : null;

    /// <summary>The last of those words, unless a number, which may still be being typed; null when there is none.</summary>
    internal static string? Typing(string q) => Others(q) is [.., var last] && !last.All(char.IsAsciiDigit) ? last : null;

    /// <summary>The words before it, as a PostgreSQL text query; null when there are none.</summary>
    internal static string? Settled(string q) => Others(q) is { Count: > 1 } others ? string.Join(" & ", others[..^1]) : null;

    /// <summary>The words of the everyday name the search is or holds; none when it does not.</summary>
    internal static string[] NameWords(string q) => Name(q)?.Split(' ') ?? [];

    private static List<string> Others(string q)
    {
        if (Name(q)?.Split(' ') is not { } named)
        {
            return [];
        }

        // "flu sh" is on its way to the longer name "flu shot", so its last word narrows nothing.
        List<string> others = [.. Tokens(q).Where(t => !named.Contains(t))];
        return others is [var only] && Longer.Any(n => n.Words.Length == named.Length + 1 && named.All(n.Words.Contains) && n.Words.Except(named).Single().StartsWith(only, StringComparison.Ordinal))
            ? []
            : others;
    }

    // The everyday name the search is, or else the longest one it holds.
    private static string? Name(string q)
    {
        var words = Tokens(q);
        var key = string.Join(' ', words.Order(StringComparer.Ordinal));
        return ByName.ContainsKey(key) ? key : Longer.FirstOrDefault(n => n.Words.All(words.Contains) && !(n.Key == "flu" && words.Any(Tests.Contains))).Key;
    }

    /// <summary>Whether the search asks for this group by an everyday name: such a match leads, as only the code itself does.</summary>
    internal static bool Leads(SearchItem item, string q) => item.Matched == "group" && Of(q).Count > 0;

    /// <summary>The place of a group in the everyday name's list; after them all when it is not in it.</summary>
    internal static int Rank(string? group, string q)
    {
        var groups = Of(q);
        var at = groups.Index().FirstOrDefault(g => group?.Contains(g.Item, StringComparison.OrdinalIgnoreCase) == true, (Index: groups.Count, Item: string.Empty));
        return at.Index;
    }

    /// <summary>The words to look for in the groups' names: the groups an everyday name means, else the search itself.</summary>
    internal static string Asked(string q) =>
        Of(q) is { Count: > 0 } groups ? string.Join(" or ", groups.Select(g => $"\"{g}\"")) : q.Replace('/', ' ');

    // The same words in any order, whatever the case, the punctuation and a plural s: "E&M code", "evaluation and
    // management" and "Office visits" are listed names.
    private static string Key(string text) => string.Join(' ', Tokens(text).Order(StringComparer.Ordinal));

    private static List<string> Tokens(string text) =>
        [.. Word().Matches(EvaluationAndManagement().Replace(text.ToLowerInvariant(), " em "))
            .Select(m => m.Value.Length > 3 && m.Value.EndsWith('s') && !m.Value.EndsWith("ss", StringComparison.Ordinal) ? m.Value[..^1] : m.Value)
            .Where(w => w is not ("a" or "an" or "and" or "code" or "for" or "of" or "s" or "service" or "the"))
            .Distinct()];

    [GeneratedRegex(@"\be\s*(/|&|\+|and)\s*m\b")]
    private static partial Regex EvaluationAndManagement();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
