using System.Net;
using System.Security.Cryptography;
using System.Text;
using BreakingB.Catalog;
using BreakingB.Ingestion.Releases;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>Citations: where each field sits in its file, and the archived copy where its terms permit (EXP-03, ING-20).</summary>
public sealed class SourceTests(SourceTests.Factory api) : IClassFixture<SourceTests.Factory>
{
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("synthetic,file\n1,2\n");

    [Fact]
    [Trait("Req", "EXP-03")]
    public async Task A_source_names_each_field_and_its_position_as_published()
    {
        var source = await (await api.As("reader").Get($"/api/v1/sources/{Factory.Served}")).JsonAsync();
        var fields = source.GetProperty("fields").EnumerateArray().Select(f => (
            f.GetProperty("field").GetString(), f.GetProperty("publishedName").GetString(), f.GetProperty("column").GetString(),
            f.GetProperty("start").ValueKind, f.GetProperty("member").GetString())).ToList();
        Assert.Equal(
            [("code", "HCPCS", "A", System.Text.Json.JsonValueKind.Null, "rates.csv"), ("fee", "Fee Amount", "AB", System.Text.Json.JsonValueKind.Null, "rates.csv")],
            fields);

        var fixedWidth = await (await api.As("reader").Get($"/api/v1/sources/{Factory.FixedWidth}")).JsonAsync();
        var field = Assert.Single(fixedWidth.GetProperty("fields").EnumerateArray());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, field.GetProperty("column").ValueKind);
        Assert.Equal(12, field.GetProperty("start").GetInt32());
        Assert.Equal(5, field.GetProperty("length").GetInt32());
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "ING-21")]
    public async Task A_file_an_admin_supplied_cites_its_name_checksum_and_landing_page_labeled_as_supplied()
    {
        var downloaded = await (await api.As("reader").Get($"/api/v1/sources/{Factory.Served}")).JsonAsync();
        var imported = await (await api.As("reader").Get($"/api/v1/sources/{Factory.Imported}")).JsonAsync();

        Assert.Equal("download", downloaded.GetProperty("suppliedBy").GetString());
        Assert.Equal(
            ("import", System.Text.Json.JsonValueKind.Null, "rates.zip", new string('f', 64), "https://www.cms.gov/a"),
            (imported.GetProperty("suppliedBy").GetString(), imported.GetProperty("url").ValueKind, imported.GetProperty("file").GetString(),
             imported.GetProperty("sha256").GetString(), imported.GetProperty("landingPage").GetString()));
    }

    [Theory]
    [Trait("Req", "EXP-03")]
    [InlineData(1, "A")]
    [InlineData(26, "Z")]
    [InlineData(27, "AA")]
    [InlineData(28, "AB")]
    [InlineData(702, "ZZ")]
    [InlineData(703, "AAA")]
    public void Column_numbers_become_spreadsheet_letters(int position, string letters) =>
        Assert.Equal(letters, CatalogService.ColumnLetter(position));

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "API-04")]
    public async Task The_archived_copy_downloads_through_the_application_behind_sign_in()
    {
        var source = await (await api.As("reader").Get($"/api/v1/sources/{Factory.Served}")).JsonAsync();
        Assert.True(source.GetProperty("archivedCopy").GetProperty("available").GetBoolean());

        var response = await api.As("reader").Get($"/api/v1/sources/{Factory.Served}/file");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("rates.zip", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(Content, await response.Content.ReadAsByteArrayAsync(Http.Cancel));

        // A filtered archive serves the filtered copy, which holds no Level I rows (CPT-09).
        var filtered = await api.As("reader").Get($"/api/v1/sources/{Factory.Filtered}/file");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        Assert.Equal(Content, await filtered.Content.ReadAsByteArrayAsync(Http.Cancel));
    }

    [Theory]
    [Trait("Req", "EXP-03")]
    [InlineData("terms", "terms_do_not_permit", HttpStatusCode.Forbidden)]
    [InlineData("level-i", "level_i_content", HttpStatusCode.Forbidden)]
    [InlineData("missing", "not_archived", HttpStatusCode.NotFound)]
    public async Task A_copy_that_cannot_be_served_says_why(string which, string reason, HttpStatusCode status)
    {
        var id = which switch { "terms" => Factory.NotPermitted, "level-i" => Factory.LevelI, _ => Factory.Missing };
        var copy = (await (await api.As("reader").Get($"/api/v1/sources/{id}")).JsonAsync()).GetProperty("archivedCopy");
        Assert.False(copy.GetProperty("available").GetBoolean());
        Assert.Equal(reason, copy.GetProperty("reason").GetString());
        Assert.False(string.IsNullOrWhiteSpace(copy.GetProperty("text").GetString()));

        var response = await api.As("reader").Get($"/api/v1/sources/{id}/file");
        Assert.Equal(status, response.StatusCode);
        var problem = await response.JsonAsync();
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
        Assert.Equal(copy.GetProperty("text").GetString(), problem.GetProperty("detail").GetString());

        // The checksum and retrieval date stay, so a copy obtained elsewhere can still be matched.
        var source = await (await api.As("reader").Get($"/api/v1/sources/{id}")).JsonAsync();
        Assert.Matches("^[0-9a-f]{64}$", source.GetProperty("sha256").GetString());
    }

    [Fact]
    [Trait("Req", "CPT-12")]
    public async Task An_original_archived_unfiltered_under_a_license_is_never_served_as_a_file()
    {
        var link = $"/api/v1/sources/{Factory.Served}/file";
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync("UPDATE release.artifact SET unfiltered_licensed = true WHERE id = @Served", new { Factory.Served });
        try
        {
            var refused = await api.As("reader").Get(link);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("level_i_content", (await refused.JsonAsync()).GetProperty("reason").GetString());
        }
        finally
        {
            await connection.ExecuteAsync("UPDATE release.artifact SET unfiltered_licensed = false WHERE id = @Served", new { Factory.Served });
        }
    }

    [Fact]
    [Trait("Req", "CPT-11")]
    public async Task A_copy_that_kept_dental_rows_is_served_only_while_the_ADA_license_holds()
    {
        var link = $"/api/v1/sources/{Factory.Filtered}/file";
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync("UPDATE release.artifact SET filtered_dental = true WHERE id = @Filtered", new { Factory.Filtered });
        try
        {
            var refused = await api.As("reader").Get(link);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("dental_content", (await refused.JsonAsync()).GetProperty("reason").GetString());

            await connection.ExecuteAsync(
                "INSERT INTO ops.license_acceptance (license, purpose, text_sha256, source_url, accepted_by) VALUES ('ada', 'use', @Sha256, 'x', 'admin')",
                new { BreakingB.Admin.DentalNotice.Sha256 });
            Assert.Equal(HttpStatusCode.OK, (await api.As("reader").Get(link)).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync(
                "UPDATE release.artifact SET filtered_dental = false WHERE id = @Filtered; DELETE FROM ops.license_acceptance WHERE license = 'ada'", new { Factory.Filtered });
        }
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "CPT-06")]
    public async Task Access_is_checked_when_downloading_so_a_withdrawal_applies_to_an_older_link()
    {
        var link = $"/api/v1/sources/{Factory.Withdrawn}/file";
        Assert.Equal(HttpStatusCode.OK, (await api.As("reader").Get(link)).StatusCode);
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync(
                "UPDATE release.terms SET may_serve_file = false WHERE id = (SELECT terms_id FROM release.artifact WHERE id = @Withdrawn)", new { Factory.Withdrawn });
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await api.As("reader").Get(link)).StatusCode);
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "EXP-03")]
    public async Task A_licensed_original_downloads_only_while_the_archived_files_channel_serves_cpt_content()
    {
        var link = $"/api/v1/sources/{Factory.LevelI}/file";
        Assert.Equal(HttpStatusCode.Forbidden, (await api.As("reader").Get(link)).StatusCode);
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            """
            INSERT INTO release.license_text (sha256, source_url, body) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'Synthetic license text.');
            INSERT INTO ops.license_acceptance (text_sha256, source_url, accepted_by, purpose) VALUES (repeat('1', 64), 'https://www.cms.gov/l', 'admin', 'download');
            INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', '{"mode": "download", "channels": {"archivedFiles": true}}', 'admin');
            """);
        var gates = api.Services.GetRequiredService<BreakingB.Api.Hosting.InstanceGates>();
        try
        {
            await gates.RefreshAsync(Http.Cancel);

            // The original holds every row CMS published: one with dental rows, or not yet counted, waits for the ADA license (CPT-11).
            Assert.Equal(HttpStatusCode.Forbidden, (await api.As("reader").Get(link)).StatusCode);
            await connection.ExecuteAsync("UPDATE release.artifact SET dental_rows = 1 WHERE id = @LevelI", new { Factory.LevelI });
            Assert.Equal(HttpStatusCode.Forbidden, (await api.As("reader").Get(link)).StatusCode);
            await connection.ExecuteAsync("UPDATE release.artifact SET dental_rows = 0 WHERE id = @LevelI", new { Factory.LevelI });
            Assert.Equal(HttpStatusCode.OK, (await api.As("reader").Get(link)).StatusCode);

            // Withdrawn, checked when the user downloads: an older link stops working at once.
            await connection.ExecuteAsync("UPDATE ops.license_acceptance SET withdrawn_at = now()");
            await gates.RefreshAsync(Http.Cancel);
            Assert.Equal(HttpStatusCode.Forbidden, (await api.As("reader").Get(link)).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync(
                "DELETE FROM ops.setting WHERE key = 'cpt'; DELETE FROM ops.license_acceptance; DELETE FROM release.license_text; UPDATE release.artifact SET dental_rows = NULL WHERE id = @LevelI",
                new { Factory.LevelI });
            await gates.RefreshAsync(Http.Cancel);
        }
    }

    public sealed class Factory : ApiFactory
    {
        public static readonly Guid Served = Guid.Parse("00000000-0000-7000-8000-000000000101");
        public static readonly Guid FixedWidth = Guid.Parse("00000000-0000-7000-8000-000000000102");
        public static readonly Guid NotPermitted = Guid.Parse("00000000-0000-7000-8000-000000000103");
        public static readonly Guid LevelI = Guid.Parse("00000000-0000-7000-8000-000000000104");
        public static readonly Guid Filtered = Guid.Parse("00000000-0000-7000-8000-000000000105");
        public static readonly Guid Missing = Guid.Parse("00000000-0000-7000-8000-000000000106");
        public static readonly Guid Withdrawn = Guid.Parse("00000000-0000-7000-8000-000000000107");
        public static readonly Guid Imported = Guid.Parse("00000000-0000-7000-8000-000000000108");

        private readonly DirectoryInfo _archive = Directory.CreateTempSubdirectory("breakingb-archive-");

        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?> { ["Archive:Directory"] = _archive.FullName };

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            var archived = Convert.ToHexStringLower(SHA256.HashData(Content));
            using (var stream = new MemoryStream(Content))
            {
                await new FileArchive(_archive.FullName).SaveAsync(archived, stream, Http.Cancel);
            }

            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync("INSERT INTO release.dataset (id, title) VALUES ('ambulance', 'Ambulance fee schedule')");
            await AddAsync(connection, Served, serve: true, needsLicense: false, archived, filtered: null);
            await AddAsync(connection, FixedWidth, serve: true, needsLicense: false, new string('c', 64), filtered: null);
            await AddAsync(connection, NotPermitted, serve: false, needsLicense: false, archived, filtered: null);
            await AddAsync(connection, LevelI, serve: true, needsLicense: true, archived, filtered: null);
            await AddAsync(connection, Filtered, serve: true, needsLicense: true, new string('d', 64), filtered: archived);
            await AddAsync(connection, Missing, serve: true, needsLicense: false, new string('e', 64), filtered: null);
            await AddAsync(connection, Withdrawn, serve: true, needsLicense: false, archived, filtered: null);
            await AddAsync(connection, Imported, serve: true, needsLicense: false, new string('f', 64), filtered: null, imported: true);
            await connection.ExecuteAsync(
                """
                INSERT INTO release.source_field (artifact_id, table_name, member, field, published_name, position, length) VALUES
                  (@Served, 'ref.rate_ambulance', 'rates.csv', 'fee', 'Fee Amount', 28, NULL),
                  (@Served, 'ref.rate_ambulance', 'rates.csv', 'code', 'HCPCS', 1, NULL),
                  (@FixedWidth, 'ref.hcpcs_code', 'codes.txt', 'code', 'HCPCS CODE', 12, 5)
                """,
                new { Served, FixedWidth });
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            _archive.Delete(recursive: true);
            GC.SuppressFinalize(this);
        }

        // Each artifact has its own release and terms, so a change to one never reaches another.
        private static Task<int> AddAsync(Npgsql.NpgsqlConnection connection, Guid id, bool serve, bool needsLicense, string sha256, string? filtered, bool imported = false) =>
            connection.ExecuteAsync(
                """
                WITH terms AS (
                  INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                  VALUES ('https://www.cms.gov/a', '2026-12-01', 'test', true, true, true, @serve, @needsLicense) RETURNING id),
                release AS (
                  INSERT INTO release.release (dataset_id, name, year, landing_url, link, needs_license)
                  VALUES ('ambulance', @name, 2026, 'https://www.cms.gov/a', 'https://www.cms.gov/a.zip', @needsLicense) RETURNING id)
                INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, filtered_sha256, byte_length, supplied_by, terms_id, retrieved_at)
                SELECT @id, release.id, 'rates.zip', 'https://www.cms.gov/a', CASE WHEN @imported THEN NULL ELSE 'https://www.cms.gov/a.zip' END, @sha256, @filtered, 10,
                  CASE WHEN @imported THEN 'import' ELSE 'download' END, terms.id, now()
                FROM release, terms
                """,
                new { id, serve, needsLicense, sha256, filtered, imported, name = $"Synthetic {id}" });
    }
}
