using System.Collections.Frozen;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>
/// Reads an 837P rendering provider's taxonomy code as a provider type (EDI-01, ADJ-01), through CMS's Medicare provider
/// taxonomy crosswalk and the Medicare specialty codes of the Medicare Claims Processing Manual, chapter 26 (revision
/// 14466, May 27, 2026): section 10.8.2 lists the physician specialties, with the marriage and family therapist (E1) and
/// the mental health counselor (E2); section 10.8.3 the other practitioners.
/// </summary>
public static class TaxonomyService
{
    /// <summary>The specialty codes of section 10.8.3 for each practitioner type the physician fee schedule pays a share to.</summary>
    private static readonly FrozenDictionary<string, ProviderType> Practitioners = new Dictionary<string, ProviderType>(StringComparer.Ordinal)
    {
        ["42"] = ProviderType.CertifiedNurseMidwife,
        ["50"] = ProviderType.NursePractitioner,
        ["68"] = ProviderType.ClinicalPsychologist,
        ["80"] = ProviderType.ClinicalSocialWorker,
        ["89"] = ProviderType.ClinicalNurseSpecialist,
        ["97"] = ProviderType.PhysicianAssistant,
        ["E1"] = ProviderType.MarriageAndFamilyTherapist,
        ["E2"] = ProviderType.MentalHealthCounselor,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The physician specialty codes of section 10.8.2, other than E1 and E2 and other than 70, the single or
    /// multispecialty clinic or group practice that the section says no physician may have.
    /// </summary>
    private static readonly FrozenSet<string> Physicians = new[]
    {
        "01", "02", "03", "04", "05", "06", "07", "08", "09", "10", "11", "12", "13", "14", "16", "17", "18", "19", "20",
        "21", "22", "23", "24", "25", "26", "27", "28", "29", "30", "33", "34", "35", "36", "37", "38", "39", "40", "41",
        "44", "46", "48", "66", "72", "76", "77", "78", "79", "81", "82", "83", "84", "85", "86", "90", "91", "92", "93",
        "94", "98", "99", "C0", "C3", "C5", "C6", "C7", "C8", "C9", "D3", "D4", "D7", "D8", "E3", "E4", "E5", "E6", "E7",
        "E9", "F1", "F2", "F3", "F4", "F5", "F6", "F7",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// The provider type every crosswalk row for the taxonomy on the date goes with, or null: for a taxonomy the crosswalk
    /// does not list, lists with no specialty code, or lists for more than one type or for a specialty this release does
    /// not price by, such as a psychologist billing independently (62), and while the NUCC notice is not confirmed. Null
    /// never guesses between them; the line then takes the request's provider type, a physician unless given.
    /// </summary>
    public static ProviderType? TypeOf(Snapshot data, string taxonomy, DateOnly date)
    {
        // Only while an Admin confirms the NUCC notice (ADR 0047).
        if (!data.TaxonomyContent || data.ProviderTaxonomies.On(date)?.Data is not { } crosswalk || !crosswalk.TryGetValue(taxonomy.Trim().ToUpperInvariant(), out var rows))
        {
            return null;
        }

        var types = rows.Select(r => Specialty(r.Specialty) is { } code
            ? Practitioners.TryGetValue(code, out var type) ? type : Physicians.Contains(code) ? ProviderType.Physician : (ProviderType?)null
            : null).Distinct().ToList();
        return types is [{ } only] ? only : null;
    }

    /// <summary>
    /// The two-character specialty code, without a footnote mark such as "[3]" after it, and with the leading zero that the
    /// releases before 2024 leave out of codes 01 to 09; null when it is not one.
    /// </summary>
    internal static string? Specialty(string written)
    {
        var text = written.Trim();
        var mark = text.IndexOf('[', StringComparison.Ordinal);
        var code = (mark < 0 ? text : text[..mark]).Trim().ToUpperInvariant();
        code = code.Length == 1 && char.IsAsciiDigit(code[0]) ? "0" + code : code;
        return code.Length == 2 && code.All(char.IsAsciiLetterOrDigit) && (mark < 0 || text.EndsWith(']')) ? code : null;
    }
}
