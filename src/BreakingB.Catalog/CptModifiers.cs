using System.Text.RegularExpressions;
using BreakingB.Engine;
using Dapper;
using Npgsql;

namespace BreakingB.Catalog;

/// <summary>
/// The CPT modifiers Breaking B prices with, for the modifier search (MOD-02). CMS's code file lists Level II modifiers only,
/// so these come from what an Admin confirmed from CMS's manuals (ADR 0021) and from the rows of the physician fee schedule.
/// The code names what each does, in the terms CMS's manuals use or its own, and never the modifier. Only for a caller served CPT content (CPT-10).
/// </summary>
internal static partial class CptModifiers
{
    /// <summary>What a modifier of each payment rule says, by role; the roles that list codes are not here.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["assistant-at-surgery"] = "Assistant at surgery",
        ["bilateral"] = "Bilateral procedure",
        ["co-surgeons"] = "Two surgeons",
        ["distinct-service"] = "Distinct procedural service",
        ["edit-associated"] = "Separate service: can bypass a code pair edit",
        ["multiple-procedures"] = "Multiple procedures",
        ["no-adjustment"] = "Does not change the fee schedule amount",
        ["postoperative-only"] = "Postoperative care only",
        ["preoperative-only"] = "Preoperative care only",
        ["reduced-services"] = "Reduced services",
        ["repeat-by-other-practitioner"] = "Repeat procedure by another practitioner",
        ["repeat-by-same-practitioner"] = "Repeat procedure by the same practitioner",
        ["return-to-operating-room"] = "Return to the operating room for a related procedure",
        ["same-day-visit-modifier"] = "Separate visit on the same day as a procedure",
        ["separate-payment"] = "Paid apart from the global surgical package",
        ["surgical-care-only"] = "Surgical care only",
        ["team-surgeons"] = "Team surgery",
        ["terminated-after-anesthesia"] = "Hospital outpatient procedure stopped after anesthesia",
        ["terminated-before-anesthesia"] = "Hospital outpatient procedure stopped before anesthesia",
        ["unusual-services"] = "Unusual services: much more work than usual",
    };

    internal const string Professional = "Professional component";
    internal const string Discontinued = "Procedure started but stopped early";

    // Roles that say little of one modifier, since they list several: another role's name, or the manual's, comes first.
    private static readonly string[] General = ["no-adjustment", "separate-payment", "edit-associated"];

    // A modifier's rows in the fee schedule for the date; the professional component is the one beside a technical one.
    private const string FeeScheduleSql =
        """
        SELECT m.modifier, EXISTS (SELECT FROM ref.rate_pfs t WHERE t.release_id = m.release_id AND t.code = m.code AND t.modifier = 'TC') AS professional
        FROM (
          SELECT DISTINCT ON (p.modifier) p.modifier, p.release_id, p.code FROM ref.rate_pfs p
          WHERE p.release_id = ANY (ARRAY(SELECT id FROM release.active_releases() WHERE dataset_id = 'physician-fee-schedule' AND serves @> @date::date))
            AND p.service_dates @> @date::date AND p.modifier ~ '^[0-9]' ORDER BY p.modifier, p.code) m
        """;

    private const string ConfirmedSql =
        """
        SELECT m.role, m.modifiers, r.words FROM release.payment_modifier m
          LEFT JOIN (release.payment_modifier_reading r JOIN release.document_version v ON v.id = r.version_id AND v.replaced_at IS NULL) ON r.role = m.role
        """;

    /// <summary>Those that match the search: the modifier, the start of it, or every word at the start of one of the description's.</summary>
    internal static async Task<IReadOnlyList<SearchItem>> SearchAsync(NpgsqlConnection connection, string q, DateOnly date)
    {
        var named = new Dictionary<string, DescriptionItem>(StringComparer.Ordinal);
        foreach (var (modifier, professional) in await connection.QueryAsync<(string, bool)>(FeeScheduleSql, new { date }))
        {
            named[modifier] = Own(professional ? Professional : Discontinued);
        }

        var confirmed = await connection.QueryAsync<(string Role, string[] Modifiers, string? Words)>(ConfirmedSql);
        foreach (var (role, modifiers, words) in confirmed.OrderBy(c => Array.IndexOf(General, c.Role)).ThenBy(c => c.Role, StringComparer.Ordinal))
        {
            foreach (var modifier in modifiers.Where(m => CodeShape.IsLevelOneModifier(m) && Names.ContainsKey(role)))
            {
                named.TryAdd(modifier, InManual(words, modifier) is { } said ? new DescriptionItem(said, "long", "CMS") : Own(Names[role]));
            }
        }

        var asked = Words(q);
        return
        [
            .. named.OrderBy(n => n.Key, StringComparer.Ordinal)
                .Select(n => (Item: n, Matched: Match(n.Key, n.Value.Text, q.Trim(), asked)))
                .Where(n => n.Matched is not null)
                .Select(n => new SearchItem(n.Item.Key, n.Item.Value.Text, null, n.Matched!) { Descriptions = [n.Item.Value] }),
        ];
    }

    private static DescriptionItem Own(string text) => new(text, "long", "Breaking B");

    private static string? Match(string modifier, string text, string q, string[] asked) =>
        modifier.Equals(q, StringComparison.OrdinalIgnoreCase) ? "exact"
        : modifier.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? "prefix"
        : asked.Length > 0 && Words(text) is var words && asked.All(a => words.Any(w => w.StartsWith(a, StringComparison.Ordinal))) ? "words"
        : null;

    private static string[] Words(string text) => [.. Word().Matches(text.ToLowerInvariant()).Select(m => m.Value)];

    /// <summary>What the manual calls a modifier it lists with others: the words in brackets right after it.</summary>
    internal static string? InManual(string? words, string modifier)
    {
        if (words is null || Regex.Match(words, $@"(?<![0-9A-Za-z]){Regex.Escape(modifier)}\s*\(([^()]{{3,80}})\)", RegexOptions.None, TimeSpan.FromSeconds(1)) is not { Success: true } found)
        {
            return null;
        }

        var said = found.Groups[1].Value.Trim();
        return char.ToUpperInvariant(said[0]) + said[1..];
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
