using BreakingB.Bulk.Data;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// A job's totals by place (ENG-09, WS-01, BULK-11): national and local amounts of a payment system are never added
/// together, as a request's are not. The amounts are made up.
/// </summary>
public sealed class JobTotalsTests
{
    private const string Fees = "physician-fee-schedule";
    private const string OnDate = "requestedDate";

    private static TotalRow Row(string? geography, decimal? allowed, int included, int excluded) => new(Fees, OnDate, null, allowed, included, excluded, geography);

    [Fact]
    [Trait("Req", "ENG-09")]
    public void National_and_local_amounts_are_totaled_apart_each_counting_the_lines_without_one()
    {
        Assert.Equal(
            [Row("local", 60, 1, 1), Row("national", 120, 2, 1)],
            JobStore.ByPlace([Row("local", 60, 1, 1), Row("national", 120, 2, 0)]));
    }

    // A line without an amount is stored as local, the default, so it never splits a total by itself.
    [Fact]
    [Trait("Req", "ENG-09")]
    public void Lines_without_an_amount_never_split_a_total()
    {
        Assert.Equal([Row(null, 120, 2, 1)], JobStore.ByPlace([Row("local", null, 0, 1), Row("national", 120, 2, 0)]));
    }

    // A total with no line priced has no amount, never $0.00; lines priced at $0.00 make a total of $0.00 (ENG-09).
    [Fact]
    [Trait("Req", "ENG-09")]
    public void A_total_no_line_has_an_amount_for_has_none_and_a_zero_amount_stays_zero()
    {
        Assert.Equal([Row(null, null, 0, 2)], JobStore.ByPlace([Row("local", null, 0, 2)]));
        Assert.Equal([Row(null, 0, 1, 1)], JobStore.ByPlace([Row("local", 0, 1, 1)]));
    }

    // An amount that is the same everywhere goes with either, or stands on its own beside both.
    [Fact]
    [Trait("Req", "ENG-09")]
    public void A_uniform_amount_joins_one_place_or_stands_apart_beside_both()
    {
        Assert.Equal([Row(null, 125, 3, 0)], JobStore.ByPlace([Row(null, 5, 1, 0), Row("national", 120, 2, 0)]));
        Assert.Equal(
            [Row(null, 5, 1, 0), Row("local", 60, 1, 0), Row("national", 120, 2, 0)],
            JobStore.ByPlace([Row(null, 5, 1, 0), Row("local", 60, 1, 0), Row("national", 120, 2, 0)]));
    }
}
