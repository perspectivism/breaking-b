using System.IO.Compression;
using System.Security.Cryptography;
using BreakingB.Ingestion.Download;
using Dapper;
using Npgsql;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Version = System.Version;

namespace BreakingB.Ingestion.Sources;

/// <summary>
/// Source definitions published apart from the application (ING-15): a ZIP with <c>pack.yaml</c> and
/// <c>sources/*.yaml</c>. Data only, and untrusted until its checksum, versions and content are checked.
/// </summary>
public sealed class MappingPack
{
    private const long MaximumBytes = 5 * 1024 * 1024;

    // The address GitHub gives the newest release's file.
    private static readonly Uri Address = new("https://github.com/perspectivism/breaking-b/releases/latest/download/mapping-pack.zip");

    private readonly List<(SourceDefinition Definition, string Yaml)> _sources = [];

    private MappingPack(int version) => Version = version;

    public static OfficialHosts Hosts { get; } = new(["github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"]);

    public int Version { get; }

    public IReadOnlyList<SourceDefinition> Definitions => [.. _sources.Select(s => s.Definition)];

    /// <summary>The project's newest pack, or null when there is none.</summary>
    public static async Task<MappingPack?> FetchAsync(Downloader downloader, Version application, CancellationToken cancellationToken)
    {
        using var pack = new MemoryStream();
        using var checksum = new MemoryStream();
        try
        {
            await downloader.DownloadAsync(new Uri(Address + ".sha256"), new ExpectedFile(FileFormat.Text, 64, 1000), checksum, cancellationToken);
            await downloader.DownloadAsync(Address, new ExpectedFile(FileFormat.Zip, 100, MaximumBytes), pack, cancellationToken);
        }
        catch (DownloadException e) when (e.Failure == DownloadFailure.Gone)
        {
            return null;
        }

        return Read(pack.ToArray(), System.Text.Encoding.ASCII.GetString(checksum.ToArray()).Split(' ', '\n')[0], application);
    }

    /// <summary>Reads a pack; anything wrong with it throws <see cref="InvalidDataException"/>.</summary>
    public static MappingPack Read(byte[] content, string sha256, Version application)
    {
        if (!Convert.ToHexStringLower(SHA256.HashData(content)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The mapping pack does not match its checksum.");
        }

        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var manifest = ReadManifest(ReadEntry(zip.GetEntry("pack.yaml") ?? throw new InvalidDataException("The mapping pack has no pack.yaml.")));
        if (application < manifest.From || application >= manifest.Before)
        {
            throw new InvalidDataException($"Mapping pack {manifest.Version} is for versions from {manifest.From} to below {manifest.Before}.");
        }

        var pack = new MappingPack(manifest.Version);
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("sources/", StringComparison.Ordinal) && e.Name.EndsWith(".yaml", StringComparison.Ordinal)))
        {
            var yaml = ReadEntry(entry);
            pack._sources.Add((SourceDefinition.Parse(yaml), yaml));
        }

        return pack._sources.Count > 0 ? pack : throw new InvalidDataException("The mapping pack has no source definitions.");
    }

    /// <summary>
    /// Stores the definitions newer than those in use, and returns how many. They wait for an Admin
    /// unless the setting applies packs by itself.
    /// </summary>
    public async Task<int> StoreAsync(NpgsqlConnection connection, bool apply)
    {
        var active = await Sources.Definitions.ActiveAsync(connection);
        var newer = _sources.Where(s => active.Any(a => a.Definition.Dataset == s.Definition.Dataset && a.Definition.Version < s.Definition.Version)).ToList();
        await using var transaction = await connection.BeginTransactionAsync();
        var stored = await connection.ExecuteAsync(
            """
            INSERT INTO ops.definition_version (dataset_id, version, source, source_detail, content, created_by, approved_by, approved_at)
            VALUES (@Dataset, @Version, 'mapping_pack', @detail, @Yaml, 'system', CASE WHEN @apply THEN 'system' END, CASE WHEN @apply THEN now() END)
            ON CONFLICT DO NOTHING
            """,
            newer.Select(s => new { s.Definition.Dataset, s.Definition.Version, s.Yaml, detail = $"pack {Version}", apply }),
            transaction);
        if (stored > 0)
        {
            await NoticeAsync(connection, apply ? $"Mapping pack {Version} was applied." : $"Mapping pack {Version} is ready to approve.", transaction);
        }

        await transaction.CommitAsync();
        return stored;
    }

    /// <summary>Replaces what the Admins were last told about packs.</summary>
    internal static Task NoticeAsync(NpgsqlConnection connection, string message, NpgsqlTransaction? transaction = null) =>
        connection.ExecuteAsync(
            """
            WITH resolved AS (UPDATE release.notice SET resolved_at = now() WHERE kind = 'mapping_pack' AND resolved_at IS NULL AND message <> @message)
            INSERT INTO release.notice (kind, message) SELECT 'mapping_pack', @message
            WHERE NOT EXISTS (SELECT FROM release.notice WHERE kind = 'mapping_pack' AND resolved_at IS NULL AND message = @message)
            """,
            new { message },
            transaction);

    private static string ReadEntry(ZipArchiveEntry entry)
    {
        // The checksum guards against damage, not against a bad pack, so the size is checked too.
        using var stream = entry.Open();
        var buffer = new byte[MaximumBytes + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length <= MaximumBytes
            ? System.Text.Encoding.UTF8.GetString(buffer, 0, length)
            : throw new InvalidDataException($"{entry.FullName} is too large.");
    }

    private static Manifest ReadManifest(string yaml)
    {
        try
        {
            return new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).WithEnforceRequiredMembers().Build()
                .Deserialize<Manifest>(yaml) ?? throw new InvalidDataException("pack.yaml is empty.");
        }
        catch (YamlException e)
        {
            throw new InvalidDataException($"pack.yaml is not valid: {e.Message}", e);
        }
    }

    private sealed class Manifest
    {
        public required int Version { get; init; }

        /// <summary>The first application version the pack works with.</summary>
        public required string FromApplication { get; init; }

        /// <summary>The first application version it does not.</summary>
        public required string BeforeApplication { get; init; }

        public Version From => System.Version.TryParse(FromApplication, out var v) ? v : throw new InvalidDataException("fromApplication is not a version.");

        public Version Before => System.Version.TryParse(BeforeApplication, out var v) ? v : throw new InvalidDataException("beforeApplication is not a version.");
    }
}
