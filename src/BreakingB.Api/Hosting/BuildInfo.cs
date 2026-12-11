using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BreakingB.Api.Hosting;

/// <summary>
/// What this build is and where its source is (LIC-07). The image build writes
/// <c>build-metadata.json</c> beside the application (scripts/build/build-metadata.sh); it names a commit
/// only when the build context was an exported snapshot of that commit. Every other build, including one
/// run from a working tree, is a local build that may hold changes no commit has, so it is marked dirty
/// and links only the source the operator names in <c>Build:SourceUrl</c>.
/// </summary>
public sealed partial record BuildInfo(string Version, string? Commit, Uri? Source)
{
    public const string FileName = "build-metadata.json";

    public bool LocalBuild => Commit is null;

    public bool Dirty => LocalBuild;

    public static BuildInfo From(IConfiguration configuration) =>
        From(configuration, Path.Combine(AppContext.BaseDirectory, FileName));

    public static BuildInfo From(IConfiguration configuration, string metadataPath)
    {
        var version = typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? "unknown";
        var (commit, repository) = Read(metadataPath);
        Uri? source = null;
        if (Https(configuration["Build:SourceUrl"]) is { } url)
        {
            source = url;
        }
        else if (commit is not null && repository is not null && Https($"{repository.TrimEnd('/')}/tree/{commit}") is { } tree)
        {
            source = tree;
        }

        return new BuildInfo(version, commit, source);
    }

    private static (string? Commit, string? Repository) Read(string path)
    {
        if (!File.Exists(path))
        {
            return (null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var commit = root.TryGetProperty("commit", out var c) && c.ValueKind == JsonValueKind.String
                && FullSha().IsMatch(c.GetString()!) ? c.GetString() : null;
            var repository = root.TryGetProperty("repository", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString() : null;
            return (commit, repository);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static Uri? Https(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url : null;

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex FullSha();
}
