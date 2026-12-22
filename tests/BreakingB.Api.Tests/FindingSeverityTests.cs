using BreakingB.Admin;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>The severities of the change checks (ADR 0060) at their bounds: a limit is a share that must be exceeded.</summary>
public sealed class FindingSeverityTests
{
    [Theory]
    [Trait("Req", "ING-13")]
    [InlineData(50, 100, false, Findings.Warning)]
    [InlineData(51, 100, false, Findings.Critical)]
    [InlineData(10, 100, false, Findings.Info)]
    [InlineData(11, 100, false, Findings.Warning)]
    [InlineData(11, 100, true, Findings.Info)]
    [InlineData(50, 100, true, Findings.Info)]
    [InlineData(51, 100, true, Findings.Critical)]
    [InlineData(0, 0, false, Findings.Info)]
    public void Rows_a_release_lacks_are_critical_above_half_and_a_warning_above_the_setting(long missing, long before, bool later, string severity) =>
        Assert.Equal(severity, Findings.ForRows(missing, before, rowChangePercent: 10, later));

    [Theory]
    [Trait("Req", "ING-13")]
    [InlineData(5, 100, Findings.Info)]
    [InlineData(6, 100, Findings.Warning)]
    [InlineData(1, 3, Findings.Warning)]
    [InlineData(0, 0, Findings.Info)]
    public void A_share_of_amounts_takes_its_severity_only_above_the_setting(long count, long total, string severity) =>
        Assert.Equal(severity, Findings.ForShare(count, total, share: 5, Findings.Warning));
}
