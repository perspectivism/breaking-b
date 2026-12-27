using System.IO.Compression;
using System.Security.Cryptography;
using BreakingB.Ingestion.Download;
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

    public static OfficialHosts Hosts { get; } = new(["github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"], acrossHosts: true);

    public int Version { get; }

    /// <summary>The pack's definitions that are newer than this version of the application's own.</summary>
    public IReadOnlyList<(SourceDefinition Definition, string Yaml)> Sources => _sources;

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
        var entries = zip.Entries.Where(e => e.FullName.StartsWith("sources/", StringComparison.Ordinal) && e.Name.EndsWith(".yaml", StringComparison.Ordinal)).ToList();
        foreach (var yaml in entries.Select(ReadEntry).Where(y => !Superseded(y)))
        {
            pack._sources.Add((SourceDefinition.Read(yaml), yaml));
        }

        return entries.Count > 0 ? pack : throw new InvalidDataException("The mapping pack has no source definitions.");
    }

    // The newest pack can be older than an application built since: a definition no newer than the application's own is never
    // used, and need not fit tables that have changed since it was written. What does not read as one is left to the full check.
    private static bool Superseded(string yaml)
    {
        try
        {
            return new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build().Deserialize<Heading>(yaml) is { } heading
                && Definitions.BuiltIn.Any(b => b.Dataset == heading.Dataset && b.Version >= heading.Version);
        }
        catch (YamlException)
        {
            return false;
        }
    }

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

    private sealed class Heading
    {
        public string? Dataset { get; init; }

        public int Version { get; init; } = int.MaxValue;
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
