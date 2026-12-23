using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Sources;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>A document as it was retrieved.</summary>
internal sealed record DocumentFile(
    string Url, string? Member, string? PublisherVersion, string Sha256, long Length, string? ETag, DateTimeOffset? LastModified, DateTimeOffset RetrievedAt);

/// <summary>The version of a document in use.</summary>
internal sealed class DocumentVersion
{
    public required string Sha256 { get; init; }

    public string? Etag { get; init; }

    public DateTime? LastModified { get; init; }

    public int ListVersion { get; init; }
}

/// <summary>A document's place in a release that is in use.</summary>
internal sealed class DocumentSource
{
    public required string Release { get; init; }

    public required string ArchivedSha256 { get; init; }

    public required string Url { get; init; }

    public DateTime RetrievedAt { get; init; }
}

/// <summary>Documents and their passages (DOC-01).</summary>
internal sealed class DocumentStore(NpgsqlConnection connection)
{
    /// <summary>
    /// Records the documents there are. The passages of one no longer listed are removed. What an earlier
    /// list let through is withheld until the document is read again, since that list may have been wrong.
    /// </summary>
    public async Task RecordListAsync(DocumentList list)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO release.document (id, title) SELECT * FROM unnest(@ids, @titles) ON CONFLICT (id) DO UPDATE SET title = excluded.title;
            DELETE FROM search.document_chunk c USING release.document_version v WHERE v.id = c.version_id AND v.document_id <> ALL (@ids);
            UPDATE release.document_version SET replaced_at = now() WHERE replaced_at IS NULL AND document_id <> ALL (@ids);
            UPDATE release.notice SET resolved_at = now() WHERE kind = 'document' AND resolved_at IS NULL AND document_id <> ALL (@ids);
            UPDATE release.document SET checked_at = NULL
              WHERE id IN (SELECT document_id FROM release.document_version WHERE replaced_at IS NULL AND list_version <> @Version);
            UPDATE search.document_chunk c SET level_one = 'unknown', heading = NULL, text = NULL
              FROM release.document_version v WHERE v.id = c.version_id AND v.list_version <> @Version;
            UPDATE release.document_version SET level_one = 'unknown' WHERE replaced_at IS NULL AND list_version <> @Version;
            """,
            new { list.Version, ids = list.Documents.Select(d => d.Id).ToArray(), titles = list.Documents.Select(d => d.Title).ToArray() },
            transaction);
        await transaction.CommitAsync();
    }

    public async Task<DateTimeOffset?> CheckedAtAsync(string document) =>
        await connection.QuerySingleAsync<DateTime?>("SELECT checked_at FROM release.document WHERE id = @document", new { document });

    public Task MarkCheckedAsync(string document, DateTimeOffset now) =>
        connection.ExecuteAsync("UPDATE release.document SET checked_at = @now WHERE id = @document", new { document, now = now.UtcDateTime });

    public Task<DocumentVersion?> CurrentAsync(string document) =>
        connection.QuerySingleOrDefaultAsync<DocumentVersion>(
            """
            SELECT sha256 AS Sha256, etag AS Etag, last_modified AS LastModified, list_version AS ListVersion
            FROM release.document_version WHERE document_id = @document AND replaced_at IS NULL
            """,
            new { document });

    /// <summary>Whether CPT content is enabled, so the payment modifiers may be read and kept (ADR 0021).</summary>
    public Task<bool> KeepsCptAsync() =>
        connection.QuerySingleAsync<bool>("SELECT EXISTS (SELECT FROM ops.setting WHERE key = 'cpt' AND value->>'mode' IN ('download','upload'))");

    /// <summary>Whether the version in use has passages kept without their text, as CPT content was not kept then (DOC-02).</summary>
    public Task<bool> WithholdsTextAsync(string document) =>
        connection.QuerySingleAsync<bool>(
            """
            SELECT EXISTS (SELECT FROM search.document_chunk c JOIN release.document_version v ON v.id = c.version_id
              WHERE v.document_id = @document AND v.replaced_at IS NULL AND c.text IS NULL)
            """,
            new { document });

    /// <summary>Gives the passages of the version in use kept without their text the text read again from the same file.</summary>
    public Task KeepTextAsync(string document, IReadOnlyList<Chunk> chunks) =>
        connection.ExecuteAsync(
            """
            UPDATE search.document_chunk c SET heading = x.heading, text = x.text
            FROM release.document_version v, unnest(@ordinals, @headings, @texts) AS x(ordinal, heading, text)
            WHERE v.id = c.version_id AND v.document_id = @document AND v.replaced_at IS NULL AND c.ordinal = x.ordinal AND c.text IS NULL
            """,
            new { document, ordinals = chunks.Select((_, i) => i + 1).ToArray(), headings = chunks.Select(c => c.Heading).ToArray(), texts = chunks.Select(c => c.Text).ToArray() });

    /// <summary>Whether the version in use has had its payment modifiers read.</summary>
    public Task<bool> HasReadingsAsync(string document) =>
        connection.QuerySingleAsync<bool>(
            """
            SELECT EXISTS (SELECT FROM release.payment_modifier_reading r JOIN release.document_version v ON v.id = r.version_id
              WHERE v.document_id = @document AND v.replaced_at IS NULL)
            """,
            new { document });

    /// <summary>
    /// How many roles the version in use names otherwise than an Admin confirmed, or names before any confirmation; one it
    /// does not name asks nothing of an Admin. One
    /// confirmed before the document was read, just as it says, needs no second look.
    /// </summary>
    public Task<int> UnconfirmedModifiersAsync(string document) =>
        connection.QuerySingleAsync<int>(
            """
            SELECT count(*)::int FROM release.payment_modifier_reading r
              JOIN release.document_version v ON v.id = r.version_id
              LEFT JOIN ops.payment_modifier m ON m.role = r.role
            WHERE v.document_id = @document AND v.replaced_at IS NULL AND ((m.role IS NULL AND cardinality(r.modifiers) > 0)
              OR (m.cms_modifiers <> r.modifiers AND NOT (cardinality(m.cms_modifiers) = 0 AND m.modifiers = r.modifiers)))
            """,
            new { document });

    /// <summary>Keeps what the version in use says about the payment modifiers, read after it was put in use.</summary>
    public async Task AddReadingsAsync(string document, IReadOnlyList<PaymentModifierReading> readings)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var version = await connection.QuerySingleAsync<Guid>(
            "SELECT id FROM release.document_version WHERE document_id = @document AND replaced_at IS NULL", new { document }, transaction);
        await InsertReadingsAsync(version, readings, transaction);
        await AdoptReadingsAsync(version, transaction);
        await transaction.CommitAsync();
    }

    /// <summary>The archived file of the dataset's latest release in use.</summary>
    public Task<DocumentSource?> SourceAsync(string dataset) =>
        connection.QueryFirstOrDefaultAsync<DocumentSource>(
            """
            SELECT r.name AS Release, coalesce(a.filtered_sha256, a.sha256) AS ArchivedSha256, coalesce(a.download_url, a.landing_url) AS Url, a.retrieved_at AS RetrievedAt
            FROM release.active_releases() r JOIN release.artifact a ON a.release_id = r.id
            WHERE r.dataset_id = @dataset ORDER BY lower(r.service_dates) DESC, a.id DESC LIMIT 1
            """,
            new { dataset });

    /// <summary>
    /// Puts a version in use. Of the one before, only the record stays. A passage that may hold Level I content keeps its
    /// text only while CPT content is kept (DOC-02).
    /// </summary>
    public async Task ReplaceAsync(
        DocumentDefinition document, DocumentFile file, IReadOnlyList<Chunk> chunks, DocumentList list, IReadOnlyList<PaymentModifierReading> readings,
        bool keepsCpt)
    {
        var free = chunks.Select(c => document.IsFree(c, file.Sha256)).ToArray();
        await using var transaction = await connection.BeginTransactionAsync();
        var terms = await ReleaseStore.TermsIdAsync(connection, list.Terms, needsLicense: false, transaction);
        await connection.ExecuteAsync(
            """
            DELETE FROM search.document_chunk c USING release.document_version v WHERE v.id = c.version_id AND v.document_id = @Id;
            UPDATE release.document_version SET replaced_at = now() WHERE document_id = @Id AND replaced_at IS NULL;
            """,
            new { document.Id },
            transaction);
        var version = await connection.QuerySingleAsync<Guid>(
            """
            INSERT INTO release.document_version (document_id, url, member, publisher_version, sha256, byte_length, etag, last_modified, retrieved_at, terms_id, list_version, level_one)
            VALUES (@Id, @Url, @Member, @PublisherVersion, @Sha256, @Length, @ETag, @modified, @retrieved, @terms, @Version, @levelOne) RETURNING id
            """,
            new
            {
                document.Id,
                file.Url,
                file.Member,
                file.PublisherVersion,
                file.Sha256,
                file.Length,
                file.ETag,
                modified = file.LastModified?.UtcDateTime,
                retrieved = file.RetrievedAt.UtcDateTime,
                terms,
                list.Version,
                levelOne = free.All(f => f) ? "absent" : "unknown",
            },
            transaction);

        // What may be licensed leaves only its place, unless CPT content is kept.
        await connection.ExecuteAsync(
            """
            INSERT INTO search.document_chunk (version_id, ordinal, section, heading, first_page, last_page, level_one, text)
            VALUES (@version, @ordinal, @Section, @heading, @FirstPage, @LastPage, @levelOne, @text)
            """,
            chunks.Select((c, i) => new
            {
                version,
                ordinal = i + 1,
                c.Section,
                heading = free[i] || keepsCpt ? c.Heading : null,
                c.FirstPage,
                c.LastPage,
                levelOne = free[i] ? "absent" : "unknown",
                text = free[i] || keepsCpt ? c.Text : null,
            }),
            transaction);
        await InsertReadingsAsync(version, readings, transaction);
        await AdoptReadingsAsync(version, transaction);
        await transaction.CommitAsync();
    }

    // A role whose words were not found is kept too, so the version counts as read.
    private Task<int> InsertReadingsAsync(Guid version, IReadOnlyList<PaymentModifierReading> readings, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync(
            """
            INSERT INTO release.payment_modifier_reading (version_id, role, modifiers, words, section, page)
            VALUES (@version, @Role, @modifiers, @Words, @Section, @Page) ON CONFLICT DO NOTHING
            """,
            readings.Select(r => new { version, r.Role, modifiers = r.Modifiers.ToArray(), r.Words, r.Section, r.Page }),
            transaction);

    // The Admin who set Breaking B up chose to use CMS's lists: each is confirmed in that name when first read, and only
    // then. A list confirmed before, or changed by CMS since, is never touched (ADR 0021). The audit log names no code.
    private Task<int> AdoptReadingsAsync(Guid version, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync(
            """
            WITH chosen AS (
              SELECT value ->> 'completedBy' AS actor FROM ops.setting
              WHERE key = 'setup' AND (value ->> 'useMedicareLists')::boolean AND value ->> 'completedBy' IS NOT NULL),
            added AS (
              INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, version_id, confirmed_by)
              SELECT r.role, r.modifiers, r.modifiers, r.version_id, chosen.actor FROM release.payment_modifier_reading r, chosen
              WHERE r.version_id = @version AND cardinality(r.modifiers) > 0
              ON CONFLICT (role) DO NOTHING RETURNING role)
            INSERT INTO ops.audit_entry (actor, action, subject, new_value)
              SELECT chosen.actor, 'use the lists chosen at setup', 'cpt', jsonb_build_object('changed', (SELECT jsonb_agg(role ORDER BY role) FROM added))
              FROM chosen WHERE EXISTS (SELECT FROM added)
            """,
            new { version },
            transaction);

    /// <summary>Tells the Admins about a problem with a document, or that there is none any more.</summary>
    public Task NoticeAsync(string document, string? problem) =>
        connection.ExecuteAsync(
            """
            UPDATE release.notice SET resolved_at = now()
              WHERE document_id = @document AND resolved_at IS NULL AND message IS DISTINCT FROM @problem;
            INSERT INTO release.notice (kind, document_id, message) SELECT 'document', @document, @problem
              WHERE @problem IS NOT NULL AND NOT EXISTS (SELECT FROM release.notice WHERE document_id = @document AND resolved_at IS NULL);
            """,
            new { document, problem });
}
