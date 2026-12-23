using BreakingB.Admin;
using BreakingB.Ingestion.Sources;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>What the bar says of a first load (ADM-10): the part done and the time left, from this instance's own speed.</summary>
public sealed class LoadProgressTests
{
    private static readonly (string, bool)[] Half = [("a", true), ("b", false), ("c", false)];

    [Fact]
    [Trait("Req", "ADM-10")]
    public void Nothing_and_everything_have_no_time_left()
    {
        Assert.Equal(0, LoadProgress.Estimate([], null, null).Percent);
        var ended = LoadProgress.Estimate([("a", true)], null, At(5, 0));
        Assert.Equal((100, 0), (ended.Percent, ended.Left.Count));
        Assert.Null(LoadProgress.Estimate(Half, null, null).Left["c"]);
    }

    [Fact]
    [Trait("Req", "ADM-10")]
    public void A_long_set_moves_the_part_done_on_and_never_the_time_left_up()
    {
        (string, bool)[] load = [("hcpcs", true), ("zip-locality", false), ("dmepos", false)];
        var seen = Enumerable.Range(0, 40).Select(i => LoadProgress.Estimate(load, "zip-locality", At(21, i * 10))).ToList();
        Assert.Equal(seen.Select(s => s.Percent).Order(), seen.Select(s => s.Percent));
        Assert.Equal(seen.Select(s => s.Left["dmepos"]).OrderDescending(), seen.Select(s => s.Left["dmepos"]));
        Assert.True(seen[^1].Percent > seen[0].Percent);
        // However long it takes, it is not called done before it is.
        Assert.True(seen[^1].Left["zip-locality"] >= 1);
        Assert.All(seen, s => Assert.True(s.Left["zip-locality"] <= s.Left["dmepos"]));
    }

    [Fact]
    [Trait("Req", "ADM-10")]
    public void A_slower_instance_is_told_a_longer_time() =>
        Assert.True(LoadProgress.Estimate(Half, null, At(3600, 0)).Left["c"] > LoadProgress.Estimate(Half, null, At(10, 0)).Left["c"]);

    // A dataset is checked against those it depends on, so they load before it.
    [Fact]
    [Trait("Req", "ADM-10")]
    [Trait("Req", "ING-05")]
    public void What_a_dataset_is_checked_against_loads_before_it() =>
        Assert.All(Definitions.BuiltIn.SelectMany(d => d.DependsOn.Select(on => (Dataset: d.Dataset, On: on))), d => Assert.True(
            LoadProgress.OrderOf(d.On) < LoadProgress.OrderOf(d.Dataset), $"{d.On} loads after {d.Dataset}."));

    private static LoadProgress.Pace At(int before, int running) => new(TimeSpan.FromSeconds(before), TimeSpan.FromSeconds(running));
}
