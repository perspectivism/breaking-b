using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>
/// What a modifier, or a list of codes, tells a payment rule (ADR 0021 and 0052), and where CMS names it. The code holds each
/// rule's percentages and sources; the modifiers come from the manual and an Admin's confirmation.
/// </summary>
/// <param name="Role">The key the engine looks the modifiers up by.</param>
/// <param name="Name">What an Admin sees.</param>
/// <param name="Rule">The rule in the rule coverage list that applies it.</param>
/// <param name="Document">The manual, by its ID in the document list.</param>
/// <param name="Section">The section that names the modifiers; none in a document without numbered sections.</param>
/// <param name="Several">Whether the role takes more than one modifier.</param>
/// <param name="Codes">Whether the role lists HCPCS codes rather than modifiers.</param>
public sealed record PaymentModifierRole(string Role, string Name, string Rule, string Document, string? Section, bool Several = false, bool Codes = false);

/// <summary>One role on the CPT content page: what the manual says and what an Admin confirmed.</summary>
/// <param name="Found">The modifiers in the current version of the manual; empty when its words were not found.</param>
/// <param name="Words">The manual's words that name them.</param>
/// <param name="Confirmed">The confirmed modifiers; null before the first confirmation.</param>
/// <param name="ConfirmedFromCms">The manual's modifiers when they were confirmed.</param>
/// <param name="Status">notRead, toConfirm, confirmed or changedByCms: the manual now says otherwise, and the confirmed list keeps pricing.</param>
public sealed record PaymentModifierState(
    string Role,
    string Name,
    string Rule,
    string Document,
    string? Url,
    string? Revision,
    string? Section,
    int? Page,
    IReadOnlyList<string> Found,
    string? Words,
    IReadOnlyList<string>? Confirmed,
    IReadOnlyList<string>? ConfirmedFromCms,
    string? ConfirmedBy,
    DateTimeOffset? ConfirmedAt,
    string Status)
{
    /// <summary>Whether the confirmed modifiers differ from the manual's when they were confirmed.</summary>
    public bool ChangedByAdmin => Confirmed is not null && ConfirmedFromCms is not null && !Confirmed.SequenceEqual(ConfirmedFromCms);
}

/// <summary>The payment modifiers' reading and confirmation (ADR 0021): CPT content, kept in the operator's database.</summary>
public static partial class PaymentModifiers
{
    /// <summary>Every role, by its key (sorted).</summary>
    public static readonly IReadOnlyList<PaymentModifierRole> Roles =
    [
        new("anesthesia-without-time", "Anesthesia paid without time units (codes)", "anesthesia.time-units", "claims-manual-12", "50", Several: true, Codes: true),
        new("assistant-at-surgery", "Assistant at surgery", "physician-fee-schedule.assistant", "claims-manual-23", "50.6", Several: true),
        new("bilateral", "Bilateral procedure", "physician-fee-schedule.bilateral", "claims-manual-23", "50.6"),
        new("co-surgeons", "Two surgeons", "physician-fee-schedule.co-surgeons", "claims-manual-23", "50.6"),
        new("multiple-procedures", "Multiple procedures", "physician-fee-schedule.multiple-procedures", "claims-manual-23", "50.6"),
        new("no-adjustment", "No change to the fee schedule amount", "physician-fee-schedule.modifiers", "claims-manual-12", "20.5", Several: true),
        new("postoperative-only", "Postoperative management only", "physician-fee-schedule.global-surgery", "claims-manual-23", "50.6"),
        new("preoperative-only", "Preoperative management only", "physician-fee-schedule.global-surgery", "claims-manual-23", "50.6"),
        new("preventive-aortic-aneurysm", "Preventive: abdominal aortic aneurysm screening (codes)", "common.preventive-services", "preventive-aortic-aneurysm", null, Several: true, Codes: true),
        new("preventive-bone-mass", "Preventive: bone mass measurement (codes)", "common.preventive-services", "preventive-bone-mass", null, Several: true, Codes: true),
        new("preventive-bone-strength", "Preventive: bone strength and fracture risk (codes)", "common.preventive-services", "transmittal-14464", null, Several: true, Codes: true),
        new("preventive-colorectal", "Preventive: colorectal cancer screening (codes)", "common.preventive-services", "preventive-colorectal", null, Several: true, Codes: true),
        new("preventive-lung-cancer", "Preventive: lung cancer screening (codes)", "common.preventive-services", "preventive-lung-cancer", null, Several: true, Codes: true),
        new("preventive-mammography", "Preventive: mammography screening (codes)", "common.preventive-services", "preventive-mammography", null, Several: true, Codes: true),
        new("preventive-nutrition-therapy", "Preventive: medical nutrition therapy (codes)", "common.preventive-services", "preventive-nutrition-therapy", null, Several: true, Codes: true),
        new("preventive-tobacco", "Preventive: counseling to prevent tobacco use (codes)", "common.preventive-services", "preventive-tobacco", null, Several: true, Codes: true),
        new("reduced-services", "Reduced services", "physician-fee-schedule.modifiers", "claims-manual-12", "40.2"),
        new("repeat-by-other-practitioner", "Hospital outpatient procedure repeated by another practitioner", "opps.multiple-procedures", "claims-manual-04", "20.6.5"),
        new("repeat-by-same-practitioner", "Hospital outpatient procedure repeated by the same practitioner", "opps.multiple-procedures", "claims-manual-04", "20.6.5"),
        new("return-to-operating-room", "Return to the operating room for a related procedure", "physician-fee-schedule.global-surgery", "claims-manual-12", "40.2"),
        new("same-day-visit-codes", "Visits reduced with a 0-day surgery on the same day, from 2027 (codes)", "physician-fee-schedule.same-day-reduction", "transmittal-14517", null, Several: true, Codes: true),
        new("same-day-visit-modifier", "Visit billed with a 0-day surgery on the same day, from 2027", "physician-fee-schedule.same-day-reduction", "transmittal-14517", null),
        new("screening-support", "Anesthesia and sedation of a colorectal screening that became diagnostic (codes)", "common.preventive-services", "transmittal-12656", null, Several: true, Codes: true),
        new("separate-payment", "Paid apart from the global surgical package", "physician-fee-schedule.global-surgery", "claims-manual-12", "40.4", Several: true),
        new("surgical-care-only", "Surgical care only", "physician-fee-schedule.global-surgery", "claims-manual-23", "50.6"),
        new("team-surgeons", "Team surgery", "physician-fee-schedule.co-surgeons", "claims-manual-23", "50.6"),
        new("terminated-after-anesthesia", "Hospital outpatient procedure discontinued after anesthesia", "opps.multiple-procedures", "claims-manual-04", "20.6.4"),
        new("terminated-before-anesthesia", "Hospital outpatient procedure discontinued before anesthesia", "opps.multiple-procedures", "claims-manual-04", "20.6.4"),
        new("unusual-services", "Unusual services", "physician-fee-schedule.modifiers", "claims-manual-12", "40.2"),
    ];

    /// <summary>
    /// Modifiers two roles may share: the manual lists a return to the operating room among those paid apart, and the 2027
    /// same-day reduction's modifier is one of them too.
    /// </summary>
    private static readonly (string, string)[] Shared = [("return-to-operating-room", "separate-payment"), ("same-day-visit-modifier", "separate-payment")];

    /// <summary>Every role with the current manual's reading and the confirmation.</summary>
    public static async Task<IReadOnlyList<PaymentModifierState>> ReadAsync(NpgsqlConnection connection)
    {
        var readings = (await connection.QueryAsync<(string Role, Guid Version, string[] Modifiers, string? Words, string? Section, int? Page, string Url, string? Revision)>(
            """
            SELECT r.role, r.version_id, r.modifiers, r.words, r.section, r.page, v.url, v.publisher_version
            FROM release.payment_modifier_reading r JOIN release.document_version v ON v.id = r.version_id
            WHERE v.replaced_at IS NULL
            """)).ToDictionary(r => r.Role);
        var confirmed = (await connection.QueryAsync<(string Role, string[] Modifiers, string[] Cms, string ConfirmedBy, DateTime ConfirmedAt)>(
            "SELECT role, modifiers, cms_modifiers, confirmed_by, confirmed_at FROM ops.payment_modifier")).ToDictionary(c => c.Role);
        return [.. Roles.Select(role =>
        {
            var read = readings.TryGetValue(role.Role, out var r) ? r : default;
            var found = read.Role is null ? [] : read.Modifiers;
            var confirmation = confirmed.TryGetValue(role.Role, out var c) ? c : default;
            var status = confirmation.Role is not null
                ? read.Role is not null && !found.SequenceEqual(confirmation.Cms) ? "changedByCms" : "confirmed"
                : read.Role is null ? "notRead" : "toConfirm";
            return new PaymentModifierState(
                role.Role, role.Name, role.Rule, role.Document, read.Url, read.Revision, read.Section, read.Page, found, read.Words,
                confirmation.Role is null ? null : confirmation.Modifiers, confirmation.Role is null ? null : confirmation.Cms, confirmation.ConfirmedBy,
                confirmation.Role is null ? null : new DateTimeOffset(DateTime.SpecifyKind(confirmation.ConfirmedAt, DateTimeKind.Utc)), status);
        })];
    }

    /// <summary>Two or more roles that share a modifier, other than those the manual shares.</summary>
    public static IReadOnlyList<string> Warnings(IReadOnlyDictionary<string, IReadOnlyList<string>> modifiers) =>
        [.. modifiers.SelectMany(m => m.Value.Select(v => (Modifier: v, Role: m.Key)))
            .GroupBy(p => p.Modifier)
            .Select(g => g.Select(p => p.Role).Order(StringComparer.Ordinal).ToList())
            .Where(roles => roles.Count > 1 && !(roles.Count == 2 && Shared.Contains((roles[0], roles[1]))))
            .Select(roles => $"{string.Join(" and ", roles.Select(r => Roles.Single(x => x.Role == r).Name))} share a modifier.")];

    /// <summary>What is wrong with a confirmation: every role at once, valid modifiers, one where the role takes one.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyDictionary<string, IReadOnlyList<string>> modifiers)
    {
        var problems = new List<string>();
        problems.AddRange(modifiers.Keys.Where(k => Roles.All(r => r.Role != k)).Select(k => $"There is no role {k}."));
        problems.AddRange(Roles.Where(r => !modifiers.ContainsKey(r.Role)).Select(r => $"{r.Name} is missing: every role is confirmed at once."));
        foreach (var role in Roles.Where(r => modifiers.ContainsKey(r.Role)))
        {
            var given = modifiers[role.Role];
            var what = role.Codes ? "code" : "modifier";
            if (given.Any(m => !(role.Codes ? Code() : Modifier()).IsMatch(m)))
            {
                problems.Add(role.Codes ? $"{role.Name}: a code is five letters or digits." : $"{role.Name}: a modifier is two letters or digits.");
            }
            else if (given.Distinct().Count() != given.Count)
            {
                problems.Add($"{role.Name}: a {what} is given twice.");
            }
            else if (!role.Several && given.Count > 1)
            {
                problems.Add($"{role.Name} takes one modifier.");
            }
        }

        return problems;
    }

    /// <summary>Whether CPT content is enabled, as pricing sees it: the modifiers are shown and used only then (CPT-10).</summary>
    public static Task<bool> EnabledAsync(NpgsqlConnection connection) =>
        connection.QuerySingleAsync<bool>("SELECT coalesce((SELECT value ->> 'mode' FROM ops.setting WHERE key = 'cpt'), 'none') <> 'none'");

    /// <summary>The modifiers each role prices with: the confirmed ones, or the manual's before a confirmation.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> InUse(IReadOnlyList<PaymentModifierState> states) =>
        states.ToDictionary(s => s.Role, s => s.Confirmed ?? s.Found);

    /// <summary>
    /// Confirms every role at once, beside the manual's current reading, and records it in the audit log. Nothing is
    /// saved when there is a problem.
    /// </summary>
    /// <exception cref="AdminException">CPT content is not enabled, or the confirmation has a problem.</exception>
    public static async Task ConfirmAsync(NpgsqlConnection connection, string actor, IReadOnlyDictionary<string, IReadOnlyList<string>> modifiers)
    {
        if (!await EnabledAsync(connection))
        {
            throw new AdminException("Enable CPT content first: the payment modifiers are CPT content.");
        }

        if (Problems(modifiers) is { Count: > 0 } problems)
        {
            throw new AdminException(string.Join(" ", problems));
        }

        var before = await ReadAsync(connection);
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var state in before)
        {
            var version = await connection.QuerySingleOrDefaultAsync<Guid?>(
                """
                SELECT r.version_id FROM release.payment_modifier_reading r JOIN release.document_version v ON v.id = r.version_id
                WHERE r.role = @Role AND v.replaced_at IS NULL
                """,
                new { state.Role },
                transaction);
            await connection.ExecuteAsync(
                """
                INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, version_id, confirmed_by, confirmed_at)
                VALUES (@role, @modifiers, @cms, @version, @actor, now())
                ON CONFLICT (role) DO UPDATE SET modifiers = excluded.modifiers, cms_modifiers = excluded.cms_modifiers,
                  version_id = excluded.version_id, confirmed_by = excluded.confirmed_by, confirmed_at = excluded.confirmed_at
                """,
                new { role = state.Role, modifiers = modifiers[state.Role].ToArray(), cms = state.Found.ToArray(), version, actor },
                transaction);
        }

        // The audit log names the roles that changed, never the modifiers: they are CPT content (CPT-07).
        var changed = before.Where(s => s.Confirmed is null || !s.Confirmed.SequenceEqual(modifiers[s.Role])).Select(s => s.Role).ToList();
        await Audit.AddAsync(connection, actor, "confirm payment modifiers", "cpt", null, new { roles = Roles.Count, changed }, transaction);
        await transaction.CommitAsync();
    }

    [GeneratedRegex("^[0-9A-Z]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Modifier();

    [GeneratedRegex("^[0-9A-Z]{5}$", RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}
