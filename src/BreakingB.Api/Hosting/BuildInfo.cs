using System.Reflection;
using System.Text.RegularExpressions;

namespace BreakingB.Api.Hosting;

/// <summary>
/// What this build is and where its source is (LIC-07). The image build sets the commit only when it
/// built an exported snapshot of that commit; any other build is a local build, whose source link the
/// operator sets.
/// </summary>
public sealed partial record BuildInfo(string Version, string? Commit, bool Dirty, Uri? Source)
{
    public bool LocalBuild => Commit is null || Dirty;

    public static BuildInfo From(IConfiguration configuration)
    {
        var version = configuration["Build:Version"]
            ?? typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? "unknown";
        var commit = configuration["Build:Commit"] is { } sha && FullSha().IsMatch(sha) ? sha : null;
        var dirty = !bool.TryParse(configuration["Build:Dirty"], out var d) || d;
        Uri? source = null;
        if (configuration["Build:SourceUrl"] is { } link && Uri.TryCreate(link, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
        {
            source = url;
        }
        else if (commit is not null && !dirty && configuration["Build:Repository"] is { } repository
            && Uri.TryCreate($"{repository.TrimEnd('/')}/tree/{commit}", UriKind.Absolute, out var tree) && tree.Scheme == Uri.UriSchemeHttps)
        {
            source = tree;
        }

        return new BuildInfo(version, commit, dirty, source);
    }

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex FullSha();
}
