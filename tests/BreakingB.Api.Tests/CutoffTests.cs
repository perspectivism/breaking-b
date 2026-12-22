using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>A publication cutoff may be any day that is today somewhere on Earth, or earlier (ING-19).</summary>
public sealed class CutoffTests
{
    [Theory]
    [Trait("Req", "ING-19")]
    [InlineData("2026-12-21T09:59:00+00:00", "2026-12-21")]
    [InlineData("2026-12-21T10:00:00+00:00", "2026-12-22")]
    [InlineData("2026-12-21T01:00:00-10:00", "2026-12-22")]
    [InlineData("2026-12-21T23:30:00+00:00", "2026-12-22")]
    public void The_latest_cutoff_is_the_day_at_UTC_plus_14(string now, string latest) =>
        Assert.Equal(DateOnly.Parse(latest, System.Globalization.CultureInfo.InvariantCulture), FutureCutoffException.Latest(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
}
