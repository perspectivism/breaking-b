using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>A refused Admin action, with the reason to show.</summary>
public sealed class AdminException(string message) : Exception(message);

/// <summary>What an Admin does on the CPT content page and in first-run setup (CPT-02 to CPT-06, CPT-10). Every action is audited.</summary>
public static class CptActions
{
    /// <summary>
    /// The first edition year an uploaded AMA file may give; the browser checks the same (BrowserLimitsTests). CPT's
    /// first edition (1966) had four-digit codes and its second (1970) the five-character codes <see cref="UploadFormat"/>
    /// reads, so an earlier edition could never load.
    /// </summary>
    public const int FirstEditionYear = 1970;

    /// <summary>
    /// Accepts the license text CMS shows now, for a mode, with exactly the confirmations that mode needs (CPT-04).
    /// An end date is recorded only when the license states one; an edition year never is one.
    /// </summary>
    public static async Task AcceptAsync(
        NpgsqlConnection connection, string actor, string mode, string textSha256, IReadOnlyList<string> confirmed, DateOnly? endsOn, DateOnly today, NpgsqlTransaction? outer = null)
    {
        if (mode is not (CptSettings.Download or CptSettings.Upload))
        {
            throw new AdminException("Choose CPT codes from CMS files, or CPT codes from CMS files and your own AMA file; No CPT codes needs no license.");
        }

        await using var work = await TakeTurnAsync(connection, outer);
        var transaction = work.Transaction;
        var state = await CptState.ReadAsync(connection, today, transaction);
        if (state.Current is not { } current)
        {
            throw new AdminException("Breaking B has not read CMS's license text yet. It reads it when it next checks for CMS files.");
        }

        if (current.Sha256 != textSha256)
        {
            throw new AdminException("CMS's license text has changed since you opened it. Read the new text.");
        }

        var needed = Statements.For(mode);
        if (!needed.SequenceEqual(confirmed))
        {
            throw new AdminException("Confirm each statement to accept the license.");
        }

        if (endsOn is { } end && end < today)
        {
            // In UTC, as everywhere a license is judged ended (CptState.Withdrawn, Licenses.Ended), so it never ends as it is accepted.
            throw new AdminException(FormattableString.Invariant($"The license end date has passed. Licenses count days in Coordinated Universal Time (UTC), where today is {today:yyyy-MM-dd}."));
        }

        await WithdrawAllAsync(connection, actor, transaction);
        var id = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by, purpose, statements, ends_on)
            VALUES (@textSha256, @SourceUrl, @actor, @mode, @statements, @endsOn) RETURNING id
            """,
            new { textSha256, current.SourceUrl, actor, mode, statements = needed.ToArray(), endsOn },
            transaction);
        var settings = state.Settings with { Mode = mode };
        await SaveAsync(connection, actor, state.Settings, settings, transaction);
        await Audit.AddAsync(connection, actor, "accept license", mode, null, new { license = textSha256, mode, statements = needed, endsOn, acceptance = id }, transaction);
        await Licenses.RequestCheckAsync(connection, actor, transaction);
        await work.CommitAsync();
    }

    /// <summary>Withdraws the license and every AI line under it: CPT content stops being used at once (CPT-10).</summary>
    public static async Task WithdrawAsync(NpgsqlConnection connection, string actor, DateOnly today)
    {
        await using var work = await TakeTurnAsync(connection, null);
        var transaction = work.Transaction;
        var state = await CptState.ReadAsync(connection, today, transaction);
        await WithdrawAllAsync(connection, actor, transaction);
        await SaveAsync(connection, actor, state.Settings, state.Settings with { Mode = CptSettings.None }, transaction);
        await Audit.AddAsync(connection, actor, "withdraw license", "cpt", new { state.Settings.Mode }, null, transaction);
        await work.CommitAsync();
    }

    /// <summary>Turns channels on or off. They serve Level I content only while the license holds (CPT-10).</summary>
    public static async Task SetChannelsAsync(NpgsqlConnection connection, string actor, CptChannels channels, DateOnly today, NpgsqlTransaction? outer = null)
    {
        await using var work = await TakeTurnAsync(connection, outer);
        var state = await CptState.ReadAsync(connection, today, work.Transaction);
        if (!state.Licensed && channels != new CptChannels())
        {
            throw new AdminException("Accept the CPT license first: CPT codes show in these places only under it.");
        }

        await SaveAsync(connection, actor, state.Settings, state.Settings with { Channels = channels }, work.Transaction);
        await work.CommitAsync();
    }

    /// <summary>Records one line of the AI use of CPT attestation, under the license in force (CPT-05).</summary>
    public static async Task AttestAiAsync(NpgsqlConnection connection, string actor, string destination, string confirmed, DateOnly today, NpgsqlTransaction? outer = null)
    {
        await using var work = await TakeTurnAsync(connection, outer);
        var state = await CptState.ReadAsync(connection, today, work.Transaction);
        if (Statements.ForDestination(destination) is not { } statement)
        {
            throw new AdminException("Choose Foundry models, MCP clients or web search.");
        }

        if (!state.Licensed || state.Accepted is not { } accepted)
        {
            throw new AdminException("Accept the license first.");
        }

        if (confirmed != statement)
        {
            throw new AdminException("Confirm the statement to allow this use.");
        }

        if (state.Ai.Any(l => l.Destination == destination))
        {
            return;
        }

        // One left under another acceptance no longer counts, and would stand in the way of this one.
        await connection.ExecuteAsync(
            """
            UPDATE ops.ai_attestation SET withdrawn_at = now(), withdrawn_by = @actor WHERE destination = @destination AND withdrawn_at IS NULL;
            INSERT INTO ops.ai_attestation (acceptance_id, destination, statement, accepted_by) VALUES (@Id, @destination, @statement, @actor);
            """,
            new { accepted.Id, destination, statement, actor },
            work.Transaction);
        await Audit.AddAsync(connection, actor, "allow AI use of CPT", destination, null, new { statement, license = accepted.TextSha256 }, work.Transaction);
        await work.CommitAsync();
    }

    public static async Task WithdrawAiAsync(NpgsqlConnection connection, string actor, string destination)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var withdrawn = await connection.ExecuteAsync(
            "UPDATE ops.ai_attestation SET withdrawn_at = now(), withdrawn_by = @actor WHERE destination = @destination AND withdrawn_at IS NULL",
            new { actor, destination },
            transaction);
        if (withdrawn > 0)
        {
            await Audit.AddAsync(connection, actor, "withdraw AI use of CPT", destination, transaction: transaction);
        }

        await transaction.CommitAsync();
    }

    /// <summary>
    /// Adds the descriptions in an uploaded AMA data file, in the form <see cref="UploadFormat"/> describes (CPT-03). The
    /// file's rows are never logged or echoed: a problem names its line only.
    /// </summary>
    public static async Task<CptUpload> UploadAsync(NpgsqlConnection connection, string actor, string fileName, byte[] content, int editionYear, DateOnly today)
    {
        var state = await CptState.ReadAsync(connection, today);
        if (state.Mode != CptSettings.Upload || state.Accepted is not { } accepted)
        {
            throw new AdminException("Choose CPT codes from CMS files and your own AMA file, and accept the license first.");
        }

        if (editionYear < FirstEditionYear || editionYear > today.Year + 1)
        {
            throw new AdminException("Enter the edition year printed on the file.");
        }

        var rows = UploadFormat.Read(content);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        await using var transaction = await connection.BeginTransactionAsync();
        var id = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO ops.cpt_upload (acceptance_id, file_name, sha256, edition_year, descriptions, uploaded_by)
            VALUES (@Id, @fileName, @sha256, @editionYear, @Count, @actor) RETURNING id
            """,
            new { accepted.Id, fileName, sha256, editionYear, rows.Count, actor },
            transaction);
        await using (var writer = await connection.BeginBinaryImportAsync("COPY search.cpt_description (upload_id, code, type, body) FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var row in rows)
            {
                await writer.WriteRowAsync(default, id, row.Code, row.Type, row.Body);
            }

            await writer.CompleteAsync();
        }

        await Audit.AddAsync(connection, actor, "upload CPT file", fileName, null, new { sha256, editionYear, descriptions = rows.Count }, transaction);
        await transaction.CommitAsync();
        return (await CptState.ReadAsync(connection, today)).Uploads.Single(u => u.Id == id);
    }

    /// <summary>
    /// Removes all CPT content (CPT-06): uploaded descriptions, Level I web lookup findings, agents' pending lookups and
    /// the payment modifiers here, at once; reference rows, embeddings and unfiltered archives by ingestion, which this
    /// records the request for. The license records stay, as the audit needs them.
    /// </summary>
    public static async Task RemoveAllAsync(NpgsqlConnection connection, string actor, DateOnly today)
    {
        await using var work = await TakeTurnAsync(connection, null);
        var transaction = work.Transaction;
        var state = await CptState.ReadAsync(connection, today, transaction);
        var uploads = await connection.ExecuteAsync("DELETE FROM ops.cpt_upload", transaction: transaction);

        // Web lookup findings that are or may quote Level I content, and the lookups agents asked for, which may name it.
        var findings = await connection.ExecuteAsync("DELETE FROM search.lookup_finding WHERE level_one", transaction: transaction);
        var approvals = await connection.ExecuteAsync("DELETE FROM ops.lookup_approval", transaction: transaction);

        // The payment modifiers read from CMS's manuals, and their confirmation (ADR 0021).
        var modifiers = await connection.ExecuteAsync("DELETE FROM ops.payment_modifier; DELETE FROM release.payment_modifier_reading", transaction: transaction);
        await WithdrawAllAsync(connection, actor, transaction);

        // A contractor's terms cover the CPT content of its files only beside the AMA license (CPT-12).
        await connection.ExecuteAsync(
            "UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = @actor WHERE withdrawn_at IS NULL AND license NOT IN ('ama', 'ada')",
            new { actor },
            transaction);
        await SaveAsync(connection, actor, state.Settings, new CptSettings(), transaction);
        await connection.ExecuteAsync("INSERT INTO ops.cpt_removal (requested_by) VALUES (@actor)", new { actor }, transaction);
        await Audit.AddAsync(connection, actor, "remove all CPT content", "cpt", null, new { uploads, findings, approvals, modifiers }, transaction);
        await work.CommitAsync();
    }

    /// <summary>When the last removal was asked for, while ingestion has not finished it; otherwise null.</summary>
    public static async Task<DateTimeOffset?> PendingRemovalAsync(NpgsqlConnection connection) =>
        await connection.QuerySingleOrDefaultAsync<DateTime?>(
            """
            SELECT r.requested_at FROM ops.cpt_removal r
            WHERE r.scope = 'cpt' AND NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id) ORDER BY r.requested_at DESC LIMIT 1
            """) is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null;

    /// <summary>
    /// Begins a change of what licenses allow, in the outer transaction when there is one. Admins who change it at once take
    /// turns, so each reads what the one before left; the turn ends with the transaction.
    /// </summary>
    internal static async Task<Work> TakeTurnAsync(NpgsqlConnection connection, NpgsqlTransaction? outer)
    {
        var work = await Work.BeginAsync(connection, outer);
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('breakingb.licenses', 0))", transaction: work.Transaction);
        return work;
    }

    private static Task<int> WithdrawAllAsync(NpgsqlConnection connection, string actor, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync(
            """
            UPDATE ops.ai_attestation SET withdrawn_at = now(), withdrawn_by = @actor WHERE withdrawn_at IS NULL;
            UPDATE ops.license_acceptance SET withdrawn_at = now(), withdrawn_by = @actor WHERE withdrawn_at IS NULL AND license = 'ama';
            """,
            new { actor },
            transaction);

    private static async Task SaveAsync(NpgsqlConnection connection, string actor, CptSettings old, CptSettings settings, NpgsqlTransaction transaction)
    {
        if (old == settings && old.Channels == settings.Channels)
        {
            return;
        }

        await Settings.SaveAsync(connection, CptSettings.Key, settings, actor, transaction);
    }
}

/// <summary>
/// The upload format (ADR 0026): UTF-8 comma-separated values with the header <c>code,type,description</c>, one
/// description a row, type long, medium or short. An Admin exports it from the AMA data file they hold.
/// </summary>
public static class UploadFormat
{
    public const int MostRows = 200_000;
    public const int MostBytes = 50_000_000;

    public sealed record Row(string Code, string Type, string Body);

    public static IReadOnlyList<Row> Read(byte[] content)
    {
        if (content.Length == 0 || content.Length > MostBytes)
        {
            throw new AdminException($"Upload a file of at most {MostBytes / 1_000_000} MB.");
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(content).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            throw new AdminException("The file is not UTF-8 text.");
        }

        using var reader = new StringReader(text);
        using var csv = new CsvHelper.CsvReader(reader, new CsvHelper.Configuration.CsvConfiguration(CultureInfo.InvariantCulture) { BadDataFound = null, MissingFieldFound = null });
        if (!csv.Read() || !csv.ReadHeader() || csv.HeaderRecord is not ["code", "type", "description"])
        {
            throw new AdminException("The first line must be code,type,description.");
        }

        var rows = new List<Row>();
        var seen = new HashSet<(string, string)>();
        while (csv.Read())
        {
            var line = csv.Parser.Row;
            var code = csv.GetField(0)?.Trim().ToUpperInvariant() ?? string.Empty;
            var type = csv.GetField(1)?.Trim().ToLowerInvariant() ?? string.Empty;
            var body = csv.GetField(2)?.Trim() ?? string.Empty;
            if (code.Length != 5 || !code[..4].All(char.IsAsciiDigit) || !char.IsAsciiLetterOrDigit(code[4]))
            {
                throw new AdminException($"Line {line}: the code is not a CPT code.");
            }

            if (type is not ("long" or "medium" or "short") || body.Length is 0 or > 4000)
            {
                throw new AdminException($"Line {line}: the type is long, medium or short, and the description 1 to 4,000 characters.");
            }

            if (!seen.Add((code, type)))
            {
                throw new AdminException($"Line {line}: the code has that type of description already.");
            }

            rows.Add(new Row(code, type, body));
            if (rows.Count > MostRows)
            {
                throw new AdminException($"Upload at most {MostRows:N0} descriptions.");
            }
        }

        return rows.Count == 0 ? throw new AdminException("The file has no descriptions.") : rows;
    }
}
