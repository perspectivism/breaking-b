using BreakingB.Api.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The application side of LIC-07: what build-metadata.json says decides the commit and the source link.
/// scripts/build/test-build-metadata.sh covers the image side, from git archive to that file.
/// </summary>
public sealed class BuildInfoTests : IDisposable
{
    private static readonly string Sha = string.Concat(Enumerable.Repeat("0123456789", 4));
    private readonly string directory = Directory.CreateTempSubdirectory("build-info-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private BuildInfo Read(string? json, string? sourceUrl = null)
    {
        var path = Path.Combine(directory, BuildInfo.FileName);
        if (json is not null)
        {
            File.WriteAllText(path, json);
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(sourceUrl is null ? [] : [new("Build:SourceUrl", sourceUrl)])
            .Build();
        return BuildInfo.From(configuration, path);
    }

    [Fact]
    [Trait("Req", "LIC-07")]
    public void A_snapshot_build_links_its_commit()
    {
        var build = Read($$"""{"commit": "{{Sha}}", "repository": "https://example.com/breaking-b"}""");
        Assert.False(build.LocalBuild);
        Assert.False(build.Dirty);
        Assert.Equal(Sha, build.Commit);
        Assert.Equal(new Uri($"https://example.com/breaking-b/tree/{Sha}"), build.Source);
    }

    [Theory]
    [Trait("Req", "LIC-07")]
    [InlineData(null)]
    [InlineData("""{"commit": null, "repository": null}""")]
    [InlineData("""{"commit": "not-a-commit", "repository": "https://example.com/breaking-b"}""")]
    [InlineData("not json")]
    public void Any_other_build_is_a_local_build_with_no_link(string? json)
    {
        var build = Read(json);
        Assert.True(build.LocalBuild);
        Assert.True(build.Dirty);
        Assert.Null(build.Commit);
        Assert.Null(build.Source);
    }

    [Fact]
    [Trait("Req", "LIC-07")]
    public void A_snapshot_without_a_repository_has_no_link()
    {
        var build = Read($$"""{"commit": "{{Sha}}", "repository": null}""");
        Assert.Equal(Sha, build.Commit);
        Assert.Null(build.Source);
    }

    [Theory]
    [Trait("Req", "LIC-07")]
    [InlineData(true)]
    [InlineData(false)]
    public void The_operator_link_replaces_the_commit_link(bool snapshot)
    {
        var build = Read(
            snapshot ? $$"""{"commit": "{{Sha}}", "repository": "https://example.com/breaking-b"}""" : null,
            "https://example.org/fork/archive.tar.gz");
        Assert.Equal(new Uri("https://example.org/fork/archive.tar.gz"), build.Source);
        Assert.Equal(!snapshot, build.LocalBuild);
    }

    [Fact]
    [Trait("Req", "LIC-07")]
    public void An_operator_link_that_is_not_https_is_ignored()
    {
        Assert.Null(Read(null, "http://example.org/fork").Source);
    }
}
