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
/// <param name="Status">
/// notRead, toConfirm, confirmed or changedByCms: the document names otherwise than it did when confirmed, and the
/// confirmed list keeps pricing. A list first read after a confirmation is toConfirm: CMS changed nothing.
/// </param>
/// <param name="ReadOn">The day the document in use was retrieved.</param>
/// <param name="ConfirmedUrl">The document the confirmation was made against.</param>
/// <param name="ConfirmedRevision">Its revision, as CMS names it.</param>
/// <param name="ConfirmedReadOn">The day it was retrieved.</param>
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
    string Status,
    DateOnly? ReadOn = null,
    string? ConfirmedUrl = null,
    string? ConfirmedRevision = null,
    DateOnly? ConfirmedReadOn = null)
{
    /// <summary>What CMS's document names now and did not when confirmed.</summary>
    public IReadOnlyList<string> Added => Status == "changedByCms" ? [.. Found.Except(ConfirmedFromCms ?? [])] : [];

    /// <summary>What CMS's document named when confirmed and does not now.</summary>
    public IReadOnlyList<string> Removed => Status == "changedByCms" ? [.. (ConfirmedFromCms ?? []).Except(Found)] : [];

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
        new("distinct-service", "Distinct procedural service", "common.ptp-edits", "mln-1783722", null),
        new("edit-associated", "Others that can bypass a code pair edit", "common.ptp-edits", "mln-1783722", null, Several: true),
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
        new("visit-complexity-codes", "Visits that can have the visit complexity increase, from 2027 (codes)", "physician-fee-schedule.visit-complexity", "transmittal-14447", null, Several: true, Codes: true),
        new("visit-complexity-services", "Preventive services and vaccines that keep the visit complexity increase on a separate visit, from 2027 (codes)", "physician-fee-schedule.visit-complexity", "transmittal-14447", null, Several: true, Codes: true),
    ];

    /// <summary>
    /// Modifiers two roles may share: the manual lists a return to the operating room among those paid apart, and the 2027
    /// same-day reduction's modifier is one of them too.
    /// </summary>
    private static readonly (string, string)[] Shared = [("return-to-operating-room", "separate-payment"), ("same-day-visit-modifier", "separate-payment")];

    /// <summary>Every role with the current manual's reading and the confirmation.</summary>
    public static async Task<IReadOnlyList<PaymentModifierState>> ReadAsync(NpgsqlConnection connection)
    {
        var readings = (await connection.QueryAsync<Reading>(
            """
            SELECT r.role, r.modifiers, r.words, r.section, r.page, v.url, v.publisher_version AS Revision, v.retrieved_at::date AS ReadOn
            FROM release.payment_modifier_reading r JOIN release.document_version v ON v.id = r.version_id
            WHERE v.replaced_at IS NULL
            """)).ToDictionary(r => r.Role);
        var confirmed = (await connection.QueryAsync<Confirmation>(
            """
            SELECT m.role, m.modifiers, m.cms_modifiers AS Cms, m.confirmed_by AS ConfirmedBy, m.confirmed_at AS ConfirmedAt,
              v.url, v.publisher_version AS Revision, v.retrieved_at::date AS ReadOn
            FROM ops.payment_modifier m LEFT JOIN release.document_version v ON v.id = m.version_id
            """)).ToDictionary(c => c.Role);
        return [.. Roles.Select(role =>
        {
            var read = readings.GetValueOrDefault(role.Role);
            string[] found = read?.Modifiers ?? [];
            // Confirmed blank before CMS's document was read says nothing about it: there is no confirmation yet.
            var made = confirmed.GetValueOrDefault(role.Role) is { } c && c.Modifiers.Length + c.Cms.Length > 0 ? c : null;
            var status = made is null ? (found.Length == 0 ? "notRead" : "toConfirm")
                : read is null || found.SequenceEqual(made.Cms) || (made.Cms.Length == 0 && found.SequenceEqual(made.Modifiers)) ? "confirmed"
                : made.Cms.Length == 0 ? "toConfirm"
                : "changedByCms";
            return new PaymentModifierState(
                role.Role, role.Name, role.Rule, role.Document, read?.Url, read?.Revision, read?.Section, read?.Page, found, read?.Words,
                made?.Modifiers, made?.Cms, made?.ConfirmedBy,
                made is null ? null : new DateTimeOffset(DateTime.SpecifyKind(made.ConfirmedAt, DateTimeKind.Utc)), status,
                read?.ReadOn, made?.Url, made?.Revision, made?.ReadOn);
        })];
    }

    /// <summary>
    /// Two or more roles that share a modifier, other than those the manual shares. One that can bypass a code pair edit
    /// may also change a payment, as those paid apart from the global package do.
    /// </summary>
    public static IReadOnlyList<string> Warnings(IReadOnlyDictionary<string, IReadOnlyList<string>> modifiers) =>
        [.. modifiers.Where(m => m.Key != "edit-associated").SelectMany(m => m.Value.Select(v => (Modifier: v, Role: m.Key)))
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

    /// <summary>
    /// Whether the CPT license is in force: the lists are CPT content, so they are shown and saved only then, not once it
    /// has ended or CMS shows a new text (CPT-10).
    /// </summary>
    public static async Task<bool> EnabledAsync(NpgsqlConnection connection, DateOnly today) =>
        (await CptState.ReadAsync(connection, today)).Licensed;

    /// <summary>The modifiers each role prices with: the confirmed ones, or the manual's before a confirmation.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> InUse(IReadOnlyList<PaymentModifierState> states) =>
        states.ToDictionary(s => s.Role, s => s.Confirmed ?? s.Found);

    /// <summary>Which confirmation these states show: when the latest was made, and how many there are.</summary>
    public static string VersionOf(IReadOnlyList<PaymentModifierState> states) =>
        states.Max(s => s.ConfirmedAt) is { } latest
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{latest.UtcTicks}-{states.Count(s => s.ConfirmedAt is not null)}")
            : "";

    /// <summary>
    /// Confirms every role at once, beside the manual's current reading, and records it in the audit log. Nothing is
    /// saved when there is a problem. A role left blank whose document is not read yet, or does not name it, stays
    /// unconfirmed, so its list is still offered once it is read.
    /// </summary>
    /// <param name="seen">What the Admin saw as CMS's lists, by role; a list read since is not confirmed unseen. Null from a caller of the first API version, which may then leave no list blank that CMS names.</param>
    /// <param name="shown">The confirmation the Admin saw, from <see cref="VersionOf"/>; null to compare none.</param>
    /// <exception cref="AdminException">
    /// CPT content is not enabled, the confirmation has a problem, another Admin saved since, or CMS's lists are not those the Admin saw.
    /// </exception>
    public static async Task ConfirmAsync(
        NpgsqlConnection connection, string actor, IReadOnlyDictionary<string, IReadOnlyList<string>> modifiers, IReadOnlyDictionary<string, IReadOnlyList<string>>? seen, DateOnly today, string? shown = null)
    {
        if (!await EnabledAsync(connection, today))
        {
            throw new AdminException("Accept the CPT license first: the payment modifiers are CPT content.");
        }

        if (Problems(modifiers) is { Count: > 0 } problems)
        {
            throw new AdminException(string.Join(" ", problems));
        }

        var before = await ReadAsync(connection);
        if (seen is null && before.Where(s => s.Found.Count > 0 && modifiers[s.Role].Count == 0).Select(s => s.Name).ToList() is { Count: > 0 } blank)
        {
            throw new AdminException(
                $"Nothing was saved. CMS's documents name codes or modifiers for {string.Join(", ", blank)}, which this leaves blank. Read the lists again; to leave one blank on purpose, send the lists you saw as seen.");
        }

        if (seen is not null && before.Where(s => !(seen.GetValueOrDefault(s.Role) ?? []).SequenceEqual(s.Found)).Select(s => s.Name).ToList() is { Count: > 0 } stale)
        {
            throw new AdminException(
                $"Nothing was saved. Medicare's documents were read after this page was opened, and it did not show {(stale.Count == 1 ? $"the list for {stale[0]}" : $"{stale.Count} of the lists")}. The page now shows every list: check them, then confirm again.");
        }

        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtext('payment lists'))", transaction: transaction);
        if (shown is not null && VersionOf(await ReadAsync(connection)) != shown)
        {
            throw new AdminException("Nothing was saved. Someone else saved these lists after this page was opened. The page now shows theirs: check them, then save again.");
        }

        foreach (var state in before)
        {
            if (state.Found.Count == 0 && modifiers[state.Role].Count == 0)
            {
                await connection.ExecuteAsync("DELETE FROM ops.payment_modifier WHERE role = @Role", new { state.Role }, transaction);
                continue;
            }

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

        // The audit log names the lists that changed, never what is in them: that is CPT content (CPT-07).
        var changed = before.Where(s => !(s.Confirmed ?? []).SequenceEqual(modifiers[s.Role])).Select(s => s.Name).ToList();
        await Audit.AddAsync(connection, actor, "confirm payment modifiers", "cpt", null, new { listsSaved = Roles.Count, listsChanged = changed }, transaction);
        await transaction.CommitAsync();
    }

    /// <summary>What the document in use says for a role, as the query names it.</summary>
    private sealed class Reading
    {
        public required string Role { get; init; }

        public required string[] Modifiers { get; init; }

        public string? Words { get; init; }

        public string? Section { get; init; }

        public int? Page { get; init; }

        public required string Url { get; init; }

        public string? Revision { get; init; }

        public DateOnly ReadOn { get; init; }
    }

    /// <summary>What an Admin confirmed for a role, and the document it was made against.</summary>
    private sealed class Confirmation
    {
        public required string Role { get; init; }

        public required string[] Modifiers { get; init; }

        public required string[] Cms { get; init; }

        public required string ConfirmedBy { get; init; }

        public DateTime ConfirmedAt { get; init; }

        public string? Url { get; init; }

        public string? Revision { get; init; }

        public DateOnly? ReadOn { get; init; }
    }

    [GeneratedRegex("^[0-9A-Z]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Modifier();

    [GeneratedRegex("^[0-9A-Z]{5}$", RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}
