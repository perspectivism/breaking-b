using Dapper;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>The attestations an Admin gives, each a separate, deliberate confirmation (CPT-04, CPT-05).</summary>
public static class Statements
{
    public const string Accept =
        "I have read and accept the license terms above, and I am authorized to accept them for myself or on behalf of my organization.";

    /// <summary>For CPT codes from CMS files and your own AMA file, the first confirmation instead covers the uploaded file (CPT-04).</summary>
    public const string AcceptUpload =
        "I hold an AMA license for the file I upload and for its use in this Breaking B instance, and I am authorized to accept the license terms above for myself or on behalf of my organization.";

    public const string Permitted =
        "I confirm that my use of CPT content in this Breaking B instance, including access by its other users, is permitted under these terms or under a separate CPT license that I or my organization hold.";

    public const string Foundry =
        "I confirm that sending CPT content to the Foundry models configured in this instance is permitted under the CPT license that applies to it.";

    public const string Mcp = "I confirm that sending CPT content to MCP clients is permitted under that license.";

    public const string WebSearch =
        "I confirm that sending CPT content to the web search service used by web lookup, and displaying CPT content it finds, is permitted under that license.";

    /// <summary>The confirmations a mode needs, in the order they are shown.</summary>
    public static IReadOnlyList<string> For(string mode) => mode == CptSettings.Upload ? [AcceptUpload, Permitted] : [Accept, Permitted];

    /// <summary>The AI use line for a destination: foundry, mcp or web_search.</summary>
    public static string? ForDestination(string destination) => destination switch
    {
        "foundry" => Foundry,
        "mcp" => Mcp,
        "web_search" => WebSearch,
        _ => null,
    };
}

/// <summary>A license page's text, as CMS showed it (CPT-04).</summary>
public sealed record LicenseText(string Sha256, string SourceUrl, string Body, DateTimeOffset FirstReadAt, DateTimeOffset LastReadAt);

/// <summary>An Admin's acceptance of a license text, for downloads or uploads, with any end date the license states.</summary>
public sealed record Acceptance(Guid Id, string TextSha256, string SourceUrl, string Purpose, IReadOnlyList<string> Statements, DateOnly? EndsOn, string AcceptedBy, DateTimeOffset AcceptedAt);

/// <summary>One line of the AI use of CPT attestation (CPT-05).</summary>
public sealed record AiLine(string Destination, string Statement, string AcceptedBy, DateTimeOffset AcceptedAt);

/// <summary>An uploaded AMA data file (CPT-03).</summary>
public sealed record CptUpload(Guid Id, string FileName, string Sha256, int EditionYear, int Descriptions, string UploadedBy, DateTimeOffset UploadedAt);

/// <summary>
/// The CPT content state and the permissions derived from it (CPT-10). Each permission fails closed: it is withdrawn
/// when its attestation is, when an end date the license states passes, or when CMS shows a new license text. One that
/// changed only the years of its copyright notice is not new (ADR 0089).
/// </summary>
public sealed record CptState(CptSettings Settings, LicenseText? Current, Acceptance? Accepted, IReadOnlyList<AiLine> Ai, IReadOnlyList<CptUpload> Uploads, DateOnly Today)
{
    /// <summary>Whether the text CMS shows now states the terms of the one accepted.</summary>
    public bool SameTerms { get; init; } = true;

    /// <summary>Why the acceptance no longer holds, or null when it does or there is none.</summary>
    public string? Withdrawn => Accepted switch
    {
        null => null,
        { EndsOn: { } end } when end < Today => $"The license ended on {end:yyyy-MM-dd}.",
        _ when Current is not null && !SameTerms => "CMS changed its license text. CPT codes are turned off until you accept it.",
        _ => null,
    };

    /// <summary>The mode in force: the chosen one when an acceptance for it holds; otherwise None.</summary>
    public string Mode => Settings.Mode != CptSettings.None && Accepted is { } a && Withdrawn is null && a.Purpose == Settings.Mode
        ? Settings.Mode
        : CptSettings.None;

    public bool Licensed => Mode != CptSettings.None;

    /// <summary>The channels that may serve Level I content now. MCP also needs the MCP line (CPT-10).</summary>
    public CptChannels Serving => Licensed
        ? Settings.Channels with { Mcp = Settings.Channels.Mcp && Has("mcp") }
        : new CptChannels();

    /// <summary>Whether Level I content may go to a destination: foundry, mcp or web_search (CPT-05).</summary>
    public bool MaySend(string destination) => Licensed && Has(destination);

    private bool Has(string destination) => Ai.Any(l => l.Destination == destination);

    public static async Task<CptState> ReadAsync(NpgsqlConnection connection, DateOnly today, NpgsqlTransaction? transaction = null)
    {
        var settings = await Admin.Settings.ReadAsync<CptSettings>(connection, CptSettings.Key);
        var current = await connection.QuerySingleOrDefaultAsync<LicenseRow>(
            "SELECT sha256, source_url AS SourceUrl, body, first_read_at AS FirstReadAt, last_read_at AS LastReadAt FROM release.license_text WHERE license = 'ama' ORDER BY last_read_at DESC, first_read_at DESC LIMIT 1",
            transaction: transaction);
        var accepted = await connection.QuerySingleOrDefaultAsync<AcceptanceRow>(
            """
            SELECT id, text_sha256 AS TextSha256, source_url AS SourceUrl, purpose, statements, ends_on AS EndsOn, accepted_by AS AcceptedBy, accepted_at AS AcceptedAt,
              release.same_terms('ama', text_sha256, @shown) AS SameTerms
            FROM ops.license_acceptance
            WHERE withdrawn_at IS NULL AND license = 'ama' ORDER BY accepted_at DESC LIMIT 1
            """,
            new { shown = current?.Sha256 },
            transaction: transaction);
        var ai = accepted is null ? [] : await connection.QueryAsync<AiRow>(
            "SELECT destination, statement, accepted_by AS AcceptedBy, accepted_at AS AcceptedAt FROM ops.ai_attestation WHERE withdrawn_at IS NULL AND acceptance_id = @Id", new { accepted.Id }, transaction);
        var uploads = await connection.QueryAsync<UploadRow>(
            "SELECT id, file_name AS FileName, sha256, edition_year AS EditionYear, descriptions, uploaded_by AS UploadedBy, uploaded_at AS UploadedAt FROM ops.cpt_upload ORDER BY uploaded_at", transaction: transaction);
        return new CptState(
            settings,
            current is null ? null : new LicenseText(current.Sha256, current.SourceUrl, current.Body, Utc(current.FirstReadAt), Utc(current.LastReadAt)),
            accepted is null ? null : new Acceptance(
                accepted.Id, accepted.TextSha256, accepted.SourceUrl, accepted.Purpose, accepted.Statements, accepted.EndsOn, accepted.AcceptedBy, Utc(accepted.AcceptedAt)),
            [.. ai.Select(a => new AiLine(a.Destination, a.Statement, a.AcceptedBy, Utc(a.AcceptedAt)))],
            [.. uploads.Select(u => new CptUpload(u.Id, u.FileName, u.Sha256, u.EditionYear, u.Descriptions, u.UploadedBy, Utc(u.UploadedAt)))],
            today)
        {
            SameTerms = accepted?.SameTerms ?? current is null,
        };
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private sealed record LicenseRow(string Sha256, string SourceUrl, string Body, DateTime FirstReadAt, DateTime LastReadAt);

    // Properties, not a constructor: Dapper matches a constructor only to the exact column types, and an array column reads as Array.
    private sealed class AcceptanceRow
    {
        public Guid Id { get; init; }

        public string TextSha256 { get; init; } = string.Empty;

        public bool? SameTerms { get; init; }

        public string SourceUrl { get; init; } = string.Empty;

        public string Purpose { get; init; } = string.Empty;

        public string[] Statements { get; init; } = [];

        public DateOnly? EndsOn { get; init; }

        public string AcceptedBy { get; init; } = string.Empty;

        public DateTime AcceptedAt { get; init; }
    }

    private sealed record AiRow(string Destination, string Statement, string AcceptedBy, DateTime AcceptedAt);

    private sealed record UploadRow(Guid Id, string FileName, string Sha256, int EditionYear, int Descriptions, string UploadedBy, DateTime UploadedAt);
}
