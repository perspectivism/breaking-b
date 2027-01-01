using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>The licenses an Admin accepts in one checklist (ADR 0047), by the identifiers stored with each text and acceptance.</summary>
public static class LicenseIds
{
    /// <summary>The AMA license CMS shows for its files with CPT content (CPT-04).</summary>
    public const string Ama = "ama";

    /// <summary>The ADA's copyright on dental codes, which start with D (CPT-11).</summary>
    public const string Ada = "ada";

    /// <summary>NUCC's Health Care Provider Taxonomy code set, in CMS's taxonomy crosswalk (EDI-01, ADR 0047).</summary>
    public const string Nucc = "nucc";
}

/// <summary>
/// What Breaking B shows for the provider taxonomy codes in CMS's crosswalk (EDI-01, ADR 0047). NUCC's site says
/// commercial use needs a license, requested from NUCC, and publishes no terms to accept online, so the Admin confirms that
/// this instance's use is permitted. A changed notice must be confirmed again.
/// </summary>
public static class TaxonomyNotice
{
    public const string SourceUrl = "https://nucc.org/index.php/code-sets-mainmenu-41/provider-taxonomy-mainmenu-40/csv-mainmenu-57";

    public const string Body =
        "CMS's Medicare Provider and Supplier Taxonomy Crosswalk lists the Health Care Provider Taxonomy codes of the " +
        "National Uniform Claim Committee (NUCC), which the American Medical Association (AMA) copyrights. NUCC's site " +
        "states that commercial use, including sales or licensing, needs a license, requested from NUCC (" + SourceUrl + "). " +
        "Breaking B downloads and loads the crosswalk only while an Admin confirms below that this instance's use of the " +
        "code set is permitted. Bulk jobs then read an 837P rendering provider's taxonomy code as a provider type, such as a " +
        "nurse practitioner; without the crosswalk, a line takes the provider type the request gives, a physician unless " +
        "given. Withdrawing the confirmation removes the crosswalk that was loaded and its archived files. These terms are " +
        "between you and NUCC.";

    public const string Read = DentalNotice.Read;

    public const string Held =
        "I confirm that NUCC's terms permit this use of the Health Care Provider Taxonomy code set in this Breaking B instance, or that I or my organization hold a license from NUCC that does.";

    /// <summary>
    /// The notice's checksum. Migration 0046 writes it into <c>release.taxonomy_content</c>: changing <see cref="Body"/>
    /// needs a migration that redefines that view with the new checksum and asks for a taxonomy removal. A test fails until one does.
    /// </summary>
    public static readonly string Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Body)));

    public static IReadOnlyList<string> Statements { get; } = [Read, Held];
}

/// <summary>
/// What Breaking B shows for the dental codes (CPT-11). CMS's files state the American Dental Association's copyright,
/// and neither CMS nor the ADA publishes license terms to accept online, so the Admin confirms that a license covers
/// this instance. A changed notice must be confirmed again.
/// </summary>
public static class DentalNotice
{
    public const string SourceUrl = "https://www.ada.org/publications/cdt";

    public const string Body =
        "CMS's physician fee schedule relative value files state that the dental codes (D codes) in them are copyright " +
        "of the American Dental Association (ADA), all rights reserved. These codes and their descriptions are the ADA's " +
        "Code on Dental Procedures and Nomenclature (CDT). The ADA does not publish license terms to accept online; it " +
        "licenses CDT by agreement (" + SourceUrl + "). Breaking B loads, shows and serves dental codes, their descriptions " +
        "and their rows in CMS's files only while an Admin confirms below that such a license covers this instance. " +
        "Withdrawing the confirmation removes what was loaded from them; CMS's original files, archived as CMS published " +
        "them, are then neither read with their dental rows nor served. While confirmed, dental content is used everywhere Breaking B uses codes: the web " +
        "app, the REST API, bulk pricing, the MCP server, and the AI features this instance has enabled (Microsoft " +
        "Foundry and, when enabled, web lookup). These terms are between you and the ADA.";

    public const string Read =
        "I have read the notice above, and I am authorized to confirm the statement below for myself or on behalf of my organization.";

    public const string Held =
        "I confirm that I or my organization hold a license from the American Dental Association that permits the use of CDT codes and their descriptions in this Breaking B instance, including access by its other users and MCP clients and sending them to the AI services this instance has enabled.";

    /// <summary>
    /// The notice's checksum. Migration 0045 writes it into <c>release.dental_content</c>, so pricing, search and
    /// ingestion agree on which notice holds: changing <see cref="Body"/> needs a migration that redefines that view with
    /// the new checksum and asks for a dental removal. A test fails until one does.
    /// </summary>
    public static readonly string Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Body)));

    public static IReadOnlyList<string> Statements { get; } = [Read, Held];
}

/// <summary>
/// The confirmations for a Medicare contractor's terms, accepted before its files are used at all, and as the license for
/// their Level I rows beside the AMA license (CPT-12, ADR 0050).
/// </summary>
public static class ContractorStatements
{
    public const string Accept =
        "I have read and accept these terms, and I am authorized to accept them for myself or on behalf of my organization.";

    public const string Permitted =
        "I confirm that my use of this contractor's files in this Breaking B instance is permitted under these terms, and that my use of the CPT content in them is also permitted under the AMA license whenever it is accepted here.";

    public static IReadOnlyList<string> All { get; } = [Accept, Permitted];
}

/// <summary>The confirmations for a license CMS shows on its license page for one dataset's files, other than the AMA's (ING-21).</summary>
public static class DatasetLicenseStatements
{
    public const string Accept = ContractorStatements.Accept;

    public const string Permitted =
        "I confirm that my use of these files in this Breaking B instance, including the content of others they hold, is permitted under these terms.";

    public static IReadOnlyList<string> All { get; } = [Accept, Permitted];
}

/// <summary>
/// A dataset with a license of its own, from its source definition: a contractor's terms page, the license for its Level I
/// rows (CPT-12), or, with <paramref name="Page"/>, the license CMS's license page shows for its files, which only that
/// license lets in (ING-21).
/// </summary>
public sealed record DatasetLicense(string Dataset, string Title, string Source, bool Page = false);

/// <summary>Who accepted a license's text, and when.</summary>
public sealed record LicenseHeld(string TextSha256, string AcceptedBy, DateTimeOffset AcceptedAt);

/// <summary>
/// One license on the checklist: its text as shown, the confirmations it needs (none pre-checked), whether an accepted
/// one holds, why it no longer does, the license it also needs, and why it cannot be accepted yet.
/// </summary>
public sealed record LicenseItem(
    string Id,
    string Name,
    string Holder,
    string Covers,
    string? SourceUrl,
    string? Text,
    string? TextSha256,
    IReadOnlyList<string> Statements,
    LicenseHeld? Held,
    string? Withdrawn,
    string? Requires,
    string? Waiting)
{
    /// <summary>Whether the license holds now.</summary>
    public bool Holds => Held is not null && Withdrawn is null;
}

/// <summary>An Admin's choice on the checklist: a license, the text shown, and the confirmations ticked.</summary>
public sealed record LicenseChoice(string License, string TextSha256, IReadOnlyList<string> Confirmed);

/// <summary>A use of CPT content with AI, confirmed with its statement (CPT-05).</summary>
public sealed record AiUse(string Destination, string Confirmed);

/// <summary>Reads and changes the licenses on the checklist (ADR 0047).</summary>
public static class Licenses
{
    /// <summary>Every license this instance can accept: the AMA license, the ADA and NUCC notices, then each contractor's terms.</summary>
    public static async Task<IReadOnlyList<LicenseItem>> ReadAsync(NpgsqlConnection connection, IReadOnlyList<DatasetLicense> contractors, DateOnly today, NpgsqlTransaction? transaction = null)
    {
        var cpt = await CptState.ReadAsync(connection, today, transaction);
        var held = (await connection.QueryAsync<HeldRow>(
            """
            SELECT license, text_sha256 AS TextSha256, ends_on AS EndsOn, accepted_by AS AcceptedBy, accepted_at AS AcceptedAt,
              release.same_terms(license, text_sha256, (
                SELECT t.sha256 FROM release.license_text t WHERE t.license = a.license ORDER BY t.last_read_at DESC, t.first_read_at DESC LIMIT 1)) AS SameTerms
            FROM ops.license_acceptance a WHERE withdrawn_at IS NULL AND license <> 'ama'
            """,
            transaction: transaction)).ToDictionary(h => h.License);
        var texts = (await connection.QueryAsync<TextRow>(
            """
            SELECT DISTINCT ON (license) license, sha256, source_url AS SourceUrl, body FROM release.license_text
            WHERE license NOT IN ('ama', 'ada', 'nucc') ORDER BY license, last_read_at DESC, first_read_at DESC
            """,
            transaction: transaction)).ToDictionary(t => t.License);

        var upload = cpt.Settings.Mode == CptSettings.Upload;
        var ama = new LicenseItem(
            LicenseIds.Ama,
            "CPT codes and descriptions",
            "American Medical Association (AMA), as CMS shows its license",
            "Level I (CPT) codes, modifiers and descriptions in CMS's files",
            cpt.Current?.SourceUrl,
            cpt.Current?.Body,
            cpt.Current?.Sha256,
            Statements.For(upload ? CptSettings.Upload : CptSettings.Download),
            cpt.Accepted is { } a ? new LicenseHeld(a.TextSha256, a.AcceptedBy, a.AcceptedAt) : null,
            cpt.Accepted is null ? null : cpt.Withdrawn ?? (cpt.Licensed ? null : "CPT content is set to None."),
            null,
            cpt.Current is null ? "Breaking B reads CMS's license text when it first checks for CMS files." : null);

        held.TryGetValue(LicenseIds.Ada, out var ada);
        var dental = new LicenseItem(
            LicenseIds.Ada,
            "Dental codes and descriptions",
            "American Dental Association (ADA)",
            "Dental codes, which start with D, their descriptions and their rows in CMS's files",
            DentalNotice.SourceUrl,
            DentalNotice.Body,
            DentalNotice.Sha256,
            DentalNotice.Statements,
            ada is null ? null : new LicenseHeld(ada.TextSha256, ada.AcceptedBy, Utc(ada.AcceptedAt)),
            ada is null ? null : Ended(ada, today) ?? (ada.TextSha256 != DentalNotice.Sha256 ? "Breaking B's notice has changed. Read and confirm it again." : null),
            null,
            null);

        held.TryGetValue(LicenseIds.Nucc, out var nucc);
        var taxonomy = new LicenseItem(
            LicenseIds.Nucc,
            "Provider taxonomy codes",
            "National Uniform Claim Committee (NUCC); copyright of the American Medical Association",
            "CMS's taxonomy crosswalk, which bulk jobs read for an 837P rendering provider's type",
            TaxonomyNotice.SourceUrl,
            TaxonomyNotice.Body,
            TaxonomyNotice.Sha256,
            TaxonomyNotice.Statements,
            nucc is null ? null : new LicenseHeld(nucc.TextSha256, nucc.AcceptedBy, Utc(nucc.AcceptedAt)),
            nucc is null ? null : Ended(nucc, today) ?? (nucc.TextSha256 != TaxonomyNotice.Sha256 ? "Breaking B's notice has changed. Read and confirm it again." : null),
            null,
            null);

        var items = new List<LicenseItem> { ama, dental, taxonomy };
        foreach (var contractor in contractors.OrderBy(c => c.Title, StringComparer.Ordinal))
        {
            texts.TryGetValue(contractor.Dataset, out var text);
            held.TryGetValue(contractor.Dataset, out var accepted);
            if (contractor.Page)
            {
                items.Add(new LicenseItem(
                    contractor.Dataset,
                    $"{contractor.Title}: CMS's license",
                    "The copyright holders named on CMS's license page",
                    "The dataset's files, which CMS serves only under this license; their Level I (CPT) rows also need the AMA license",
                    text?.SourceUrl,
                    text?.Body,
                    text?.Sha256,
                    DatasetLicenseStatements.All,
                    accepted is null ? null : new LicenseHeld(accepted.TextSha256, accepted.AcceptedBy, Utc(accepted.AcceptedAt)),
                    accepted is null ? null : Ended(accepted, today)
                        ?? (text is not null && accepted.SameTerms == false ? "CMS changed the license text. Read and accept the new text." : null),
                    null,
                    text is null ? "Breaking B reads this license when it first checks for these files." : null));
                continue;
            }

            items.Add(new LicenseItem(
                contractor.Dataset,
                $"{contractor.Title}: terms of use",
                "The Medicare contractor that publishes the files",
                "This contractor's fee files, which are used only under these terms; their Level I (CPT) rows also need the AMA license",
                text?.SourceUrl ?? contractor.Source,
                text?.Body,
                text?.Sha256,
                ContractorStatements.All,
                accepted is null ? null : new LicenseHeld(accepted.TextSha256, accepted.AcceptedBy, Utc(accepted.AcceptedAt)),
                accepted is null ? null : Ended(accepted, today)
                    ?? (text is not null && accepted.SameTerms == false ? "The contractor changed its terms. Read and accept the new terms." : null),
                null,
                text is null ? "Breaking B reads these terms when it first checks for the contractor's files." : null));
        }

        return items;
    }

    /// <summary>
    /// Accepts the licenses chosen, at once, each with exactly the confirmations it needs (CPT-04, CPT-11, CPT-12). A
    /// license that needs another needs it held or chosen with it. Accepting the AMA license keeps CPT codes from CMS files and
    /// your own AMA file when that is the mode, and otherwise sets CPT codes from CMS files. Where CPT content shows and the
    /// AI statements confirmed with it (CPT-05, CPT-10) are saved in the same transaction, so one refused leaves everything
    /// as it was; they may also be saved without a license, under the one in force.
    /// </summary>
    public static async Task AcceptAsync(
        NpgsqlConnection connection, string actor, IReadOnlyList<LicenseChoice> choices, IReadOnlyList<DatasetLicense> contractors, DateOnly today,
        CptChannels? channels = null, IReadOnlyList<AiUse>? aiUse = null)
    {
        if (choices.Count == 0 && channels is null && aiUse is not { Count: > 0 })
        {
            throw new AdminException("Choose at least one license.");
        }

        if (choices.GroupBy(c => c.License).Any(g => g.Count() > 1))
        {
            throw new AdminException("Choose each license once.");
        }

        await using var work = await CptActions.TakeTurnAsync(connection, null);
        var transaction = work.Transaction;
        var items = (await ReadAsync(connection, contractors, today, transaction)).ToDictionary(i => i.Id);
        foreach (var choice in choices)
        {
            if (!items.TryGetValue(choice.License, out var item))
            {
                throw new AdminException(choice.License.Length == 0 ? "Name the license of each choice." : $"There is no license {choice.License}.");
            }

            if (item.Holds)
            {
                throw new AdminException($"{item.Name}: another Admin has accepted it since you opened this page. Nothing was saved from here.");
            }

            if (item.TextSha256 is null || item.Waiting is not null)
            {
                throw new AdminException(item.Waiting ?? $"{item.Name}: there is no text to accept yet.");
            }

            if (item.TextSha256 != choice.TextSha256)
            {
                throw new AdminException($"{item.Name}: the text has changed since you opened it. Read the new text.");
            }

            if (!item.Statements.SequenceEqual(choice.Confirmed))
            {
                throw new AdminException($"{item.Name}: confirm each statement to accept it.");
            }

            if (item.Requires is { } needed && !items[needed].Holds && !choices.Any(c => c.License == needed))
            {
                throw new AdminException($"{item.Name}: accept the {items[needed].Name} license too; these files' Level I rows need both.");
            }
        }

        foreach (var choice in choices.OrderBy(c => c.License == LicenseIds.Ama ? 0 : 1))
        {
            var item = items[choice.License];
            if (choice.License == LicenseIds.Ama)
            {
                var mode = item.Statements.SequenceEqual(Statements.For(CptSettings.Upload)) ? CptSettings.Upload : CptSettings.Download;
                await CptActions.AcceptAsync(connection, actor, mode, choice.TextSha256, choice.Confirmed, null, today, transaction);
                continue;
            }

            await connection.ExecuteAsync(
                "UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = @actor WHERE license = @License AND withdrawn_at IS NULL",
                new { actor, choice.License },
                transaction);
            var id = await connection.QuerySingleAsync<Guid>(
                """
                INSERT INTO ops.license_acceptance (license, text_sha256, source_url, accepted_by, purpose, statements)
                VALUES (@License, @TextSha256, @SourceUrl, @actor, 'use', @statements) RETURNING id
                """,
                new { choice.License, choice.TextSha256, item.SourceUrl, actor, statements = item.Statements.ToArray() },
                transaction);
            await Audit.AddAsync(connection, actor, "accept license", choice.License, null, new { license = choice.TextSha256, statements = item.Statements, acceptance = id }, transaction);
        }

        foreach (var use in aiUse ?? [])
        {
            await CptActions.AttestAiAsync(connection, actor, use.Destination, use.Confirmed, today, transaction);
        }

        if (channels is not null)
        {
            await CptActions.SetChannelsAsync(connection, actor, channels, today, transaction);
        }

        // Accepting the AMA license already asked for one.
        if (choices.Count > 0 && choices.All(c => c.License != LicenseIds.Ama))
        {
            await RequestCheckAsync(connection, actor, transaction);
        }

        await work.CommitAsync();
    }

    /// <summary>When a removal of dental content was asked for, while ingestion has not finished it (CPT-11).</summary>
    public static async Task<DateTimeOffset?> DentalRemovalPendingAsync(NpgsqlConnection connection) =>
        await connection.QuerySingleOrDefaultAsync<DateTime?>(
            """
            SELECT max(r.requested_at) FROM ops.cpt_removal r
            WHERE r.scope = 'dental' AND NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id)
            """) is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null;

    /// <summary>
    /// Asks ingestion to check at once the datasets an accepted license changes (CPT-04), so what it lets in loads within a
    /// minute: the autoscaler counts the request as one about data.
    /// </summary>
    internal static Task RequestCheckAsync(NpgsqlConnection connection, string actor, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES (@actor, 'licenses')", new { actor }, transaction);

    /// <summary>
    /// Withdraws one license. The AMA license stops CPT content at once (CPT-10); the ADA notice asks ingestion to remove
    /// dental content (CPT-11); the NUCC notice asks it to remove the taxonomy crosswalk (EDI-01); a dataset's own license,
    /// a contractor's terms (CPT-12) or the license CMS shows for its files (ING-21), asks it to remove the dataset's files:
    /// all of a contractor's (ADR 0050), and the Level I rows of the others.
    /// </summary>
    public static async Task WithdrawAsync(NpgsqlConnection connection, string actor, string license, DateOnly today)
    {
        if (license == LicenseIds.Ama)
        {
            await CptActions.WithdrawAsync(connection, actor, today);
            return;
        }

        await using var work = await CptActions.TakeTurnAsync(connection, null);
        var transaction = work.Transaction;
        var withdrawn = await connection.ExecuteAsync(
            "UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = @actor WHERE license = @license AND withdrawn_at IS NULL",
            new { actor, license },
            transaction);
        if (withdrawn == 0)
        {
            throw new AdminException("That license is not accepted.");
        }

        if (license == LicenseIds.Ada)
        {
            // Web lookup findings for dental codes quote or restate the ADA's content, so they go at once; ingestion removes the rest.
            await connection.ExecuteAsync("DELETE FROM search.lookup_finding WHERE code ~ '^D[0-9]{4}$'", transaction: transaction);
            await connection.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES (@actor, 'dental')", new { actor }, transaction);
        }
        else if (license == LicenseIds.Nucc)
        {
            await connection.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by, scope) VALUES (@actor, 'taxonomy')", new { actor }, transaction);
        }
        else
        {
            await connection.ExecuteAsync(
                "INSERT INTO ops.cpt_removal (requested_by, scope, dataset) VALUES (@actor, 'contractor', @license)", new { actor, license }, transaction);
        }

        await Audit.AddAsync(connection, actor, "withdraw license", license, null, null, transaction);
        await work.CommitAsync();
    }

    private static string? Ended(HeldRow row, DateOnly today) => row.EndsOn is { } end && end < today ? $"The license ended on {end:yyyy-MM-dd}." : null;

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private sealed class HeldRow
    {
        public string License { get; init; } = string.Empty;

        public string TextSha256 { get; init; } = string.Empty;

        /// <summary>Whether the text shown now states the terms accepted; null when none was read.</summary>
        public bool? SameTerms { get; init; }

        public DateOnly? EndsOn { get; init; }

        public string AcceptedBy { get; init; } = string.Empty;

        public DateTime AcceptedAt { get; init; }
    }

    private sealed record TextRow(string License, string Sha256, string SourceUrl, string Body);
}
