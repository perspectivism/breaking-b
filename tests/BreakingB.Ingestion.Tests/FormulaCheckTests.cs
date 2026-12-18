using System.Globalization;
using System.Text.RegularExpressions;
using BreakingB.Ingestion.Storage;
using Xunit;

namespace BreakingB.Ingestion.Tests;

public sealed class FormulaCheckTests
{
    private static readonly DateOnly Cy2027 = new(2027, 1, 1);

    /// <summary>
    /// Every code of one locality (contractor 01112, locality 05) in the CMS CY 2027 ambulance fee schedule public use file,
    /// 508_Version_AFS2027_PUF_ext.csv, retrieved 2026-12-18 from
    /// https://www.cms.gov/medicare/payment/fee-schedules/ambulance/ambulance-fee-schedule-public-use-files.
    /// </summary>
    private static readonly AmbulanceRow[] Published =
    [
        Row("A0425", 1.00m, 9.38m, 9.57m, 9.66m, null, 14.49m),
        Row("A0426", 1.20m, 291.67m, 457.22m, 461.70m, 566.04m, null),
        Row("A0427", 1.90m, 291.67m, 723.93m, 731.03m, 896.24m, null),
        Row("A0428", 1.00m, 291.67m, 381.02m, 384.75m, 471.70m, null),
        Row("A0429", 1.60m, 291.67m, 609.63m, 615.61m, 754.74m, null),
        Row("A0430", 1.00m, 3958.16m, 4751.77m, 7127.66m, null, 7127.66m),
        Row("A0431", 1.00m, 4601.95m, 5524.65m, 8286.97m, null, 8286.97m),
        Row("A0432", 1.75m, 291.67m, 666.78m, 673.32m, null, null),
        Row("A0433", 2.75m, 291.67m, 1047.80m, 1058.07m, 1297.19m, null),
        Row("A0434", 3.25m, 291.67m, 1238.31m, 1250.45m, 1533.05m, null),
        Row("A0435", 1.00m, 11.23m, 11.23m, 16.85m, null, 16.85m),
        Row("A0436", 1.00m, 29.96m, 29.96m, 44.94m, null, 44.94m),
    ];

    [Fact]
    [Trait("Req", "ING-05")]
    public void Published_ambulance_amounts_match_the_formula()
    {
        var result = FormulaChecks.Ambulance(Published, Cy2027);
        Assert.True(result.Passed, result.Detail);
        Assert.Equal("35 amounts match the fee schedule formula.", result.Detail);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("A0428", "urban", 381.05)]
    [InlineData("A0428", "super rural", 471.73)]
    [InlineData("A0425", "rural miles 1 to 17", 14.52)]
    [InlineData("A0430", "rural", 7127.69)]
    [InlineData("A0436", "urban", 29.99)]
    public void An_amount_the_formula_does_not_reproduce_is_named(string code, string field, decimal amount)
    {
        var rows = Published.Select(r => r.Code != code ? r : field switch
        {
            "urban" => r with { Urban = amount },
            "rural" => r with { Rural = amount },
            "super rural" => r with { SuperRural = amount },
            _ => r with { FirstMiles = amount },
        }).ToArray();
        var result = FormulaChecks.Ambulance(rows, Cy2027);
        Assert.False(result.Passed);
        Assert.Contains($"01112 05 {code} {field}: {amount:0.00}", result.Detail, StringComparison.Ordinal);
        Assert.StartsWith("1 of 35 amounts differ", result.Detail, StringComparison.Ordinal);
    }

    // Chapter 15, 20.1.4 A.7 increases only "the base rate portion of the FS payment for all ground transports", and every
    // row of the 2018 to 2027 files leaves the column without an amount on mileage and air rows.
    [Theory]
    [Trait("Req", "ING-05")]
    [InlineData("A0425", "super rural")]
    [InlineData("A0430", "super rural")]
    [InlineData("A0436", "super rural")]
    [InlineData("A0428", "rural miles 1 to 17")]
    public void An_amount_in_a_column_that_does_not_apply_is_named(string code, string field)
    {
        var rows = Published.Select(r => r.Code != code ? r : field == "super rural" ? r with { SuperRural = 777m } : r with { FirstMiles = 777m }).ToArray();
        var result = FormulaChecks.Ambulance(rows, Cy2027);
        Assert.False(result.Passed);
        Assert.Contains($"01112 05 {code} {field}: 777.00, where the fee schedule has no amount", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_code_the_formula_does_not_cover_fails()
    {
        var result = FormulaChecks.Ambulance([.. Published, Row("A0999", 1, 10, 10.20m, 10.30m, null, null)], Cy2027);
        Assert.StartsWith("2 of 37 amounts differ", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_misread_column_fails_every_row()
    {
        // The rural amounts read as urban, as a renamed column could make them.
        var rows = Published.Select(r => r with { Urban = r.Rural }).ToArray();
        Assert.False(FormulaChecks.Ambulance(rows, Cy2027).Passed);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_year_after_the_known_increases_matches_with_or_without_them()
    {
        var with = FormulaChecks.Ambulance(Published, new DateOnly(2028, 1, 1));
        Assert.True(with.Passed, with.Detail);
        Assert.StartsWith("35 amounts match the fee schedule formula with the temporary increases", with.Detail, StringComparison.Ordinal);

        var without = FormulaChecks.Ambulance(WithoutIncreases(), new DateOnly(2028, 1, 1));
        Assert.True(without.Passed, without.Detail);
        Assert.StartsWith("29 amounts match the fee schedule formula without the temporary increases", without.Detail, StringComparison.Ordinal);

        Assert.False(FormulaChecks.Ambulance(Published.Select(r => r with { Urban = r.Rural }).ToArray(), new DateOnly(2028, 1, 1)).Passed);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_year_with_the_increases_in_law_fails_without_them()
    {
        Assert.False(FormulaChecks.Ambulance(WithoutIncreases(), Cy2027).Passed);
    }

    /// <summary>The same rows recomputed without the temporary increases, as a year after them could publish (derived).</summary>
    private static AmbulanceRow[] WithoutIncreases() => [.. Published.Select(r => r with
    {
        Urban = Math.Round(r.Urban!.Value / Increase(r.Code, 1.02m), 2, MidpointRounding.AwayFromZero),
        Rural = Math.Round(r.Rural!.Value / Increase(r.Code, 1.03m), 2, MidpointRounding.AwayFromZero),
        SuperRural = null,
        FirstMiles = r.Code == "A0425" ? Math.Round(r.Rural!.Value / 1.03m * 1.5m, 2, MidpointRounding.AwayFromZero) : r.FirstMiles,
    })];

    private static decimal Increase(string code, decimal increase) => code is "A0430" or "A0431" or "A0435" or "A0436" ? 1 : increase;

    private static AmbulanceRow Row(string code, decimal rvu, decimal rate, decimal urban, decimal rural, decimal? lowest, decimal? first) =>
        new("01112", "05", code, rvu, 1.401m, rate, urban, rural, lowest, first);

    /// <summary>
    /// Eleven of the 109 localities, with every column, in the CMS CY 2027 anesthesia conversion factor file updated
    /// December 16, 2026 ("..._508 sheet 1.csv"), and its shares ("..._508 sheet 2.csv"), retrieved 2026-12-18 from
    /// https://www.cms.gov/medicare/payment/fee-schedules/physician/anesthesiologists-center.
    /// </summary>
    private static readonly AnesthesiaRow[] Factors2027 =
    [
        new("10112", "00", 19.62m, 19.72m, 1.000m, 0.880m, 0.557m),
        new("02102", "01", 28.16m, 28.30m, 1.500m, 1.049m, 0.511m),
        new("03102", "00", 20.28m, 20.38m, 1.000m, 0.963m, 0.859m),
        new("01112", "58", 20.59m, 20.69m, 1.021m, 1.099m, 0.512m),
        new("01112", "66", 21.05m, 21.16m, 1.026m, 1.222m, 0.512m),
        new("10212", "01", 21.16m, 21.27m, 1.007m, 1.034m, 1.273m),
        new("14112", "99", 19.82m, 19.92m, 1.000m, 0.927m, 0.593m),
        new("14312", "40", 20.54m, 20.64m, 1.000m, 1.048m, 0.852m),
        new("12502", "01", 21.14m, 21.25m, 1.012m, 1.029m, 1.208m),
        new("03502", "09", 20.24m, 20.34m, 1.000m, 0.948m, 0.866m),
        new("03602", "21", 20.24m, 20.34m, 1.000m, 1.000m, 0.740m),
    ];

    private static readonly AnesthesiaShares Shares2027 = new(0.784m, 0.152m, 0.064m);

    /// <summary>The national factors the names of that file's two factor columns state.</summary>
    private const decimal National2027 = 20.5811m, QpNational2027 = 20.6853m;

    [Fact]
    [Trait("Req", "ING-05")]
    public void Published_anesthesia_factors_fit_one_national_factor()
    {
        var result = FormulaChecks.Anesthesia(Factors2027, [Shares2027], National2027, QpNational2027);
        Assert.True(result.Passed, result.Detail);
        var match = Regex.Match(result.Detail, @"^All 11 localities fit the national factors in their columns' names: 20\.5811, between ([\d.]+) and ([\d.]+), and 20\.6853, between ([\d.]+) and ([\d.]+), for qualifying APM participants\.$");
        Assert.True(match.Success, result.Detail);
        var bounds = match.Groups.Values.Skip(1).Select(g => decimal.Parse(g.Value, CultureInfo.InvariantCulture)).ToArray();
        Assert.InRange(National2027, bounds[0], bounds[1]);
        Assert.InRange(QpNational2027, bounds[2], bounds[3]);
    }

    [Theory]
    [Trait("Req", "ING-05")]
    [Trait("Req", "ADJ-10")]
    [InlineData(true)]
    [InlineData(false)]
    public void Swapped_factor_columns_fail_with_or_without_shares(bool withShares)
    {
        var swapped = Factors2027.Select(r => r with { ConversionFactor = r.QpConversionFactor, QpConversionFactor = r.ConversionFactor }).ToArray();
        var result = FormulaChecks.Anesthesia(swapped, withShares ? [Shares2027] : [], National2027, QpNational2027);
        Assert.False(result.Passed);
        Assert.StartsWith("11 of 11 localities have factors that do not follow the national factors in their columns' names, 20.5811 and 20.6853", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Factors_that_fit_another_national_factor_than_the_named_one_fail()
    {
        // Every index 5 percent lower, so both columns fit national factors 5 percent higher (derived from the published rows).
        var rows = Factors2027.Select(r => r with { WorkGpci = r.WorkGpci / 1.05m, PeGpci = r.PeGpci / 1.05m, MpGpci = r.MpGpci / 1.05m }).ToArray();
        var result = FormulaChecks.Anesthesia(rows, [Shares2027], National2027, QpNational2027);
        Assert.False(result.Passed);
        Assert.Contains("not the 20.5811 their column's name states", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Column_names_without_a_national_factor_fail()
    {
        Assert.False(FormulaChecks.Anesthesia(Factors2027, [Shares2027], National2027, null).Passed);
    }

    // Two localities with one adjustment cannot have factors a cent apart: no national factor rounds to both (synthetic).
    [Fact]
    [Trait("Req", "ING-05")]
    public void Factors_a_cent_apart_for_one_adjustment_share_no_national_factor()
    {
        AnesthesiaRow[] rows = [new("00001", "01", 20.00m, 20.10m, 1, 1, 1), new("00001", "02", 20.01m, 20.10m, 1, 1, 1)];
        var result = FormulaChecks.Anesthesia(rows, [new(0.5m, 0.3m, 0.2m)], 20.0050m, 20.1000m);
        Assert.False(result.Passed);
        Assert.StartsWith("1 of 2 factors do not fit", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void A_factor_off_by_a_cent_is_named()
    {
        var rows = Factors2027.Select(r => r.Locality == "58" ? r with { QpConversionFactor = 20.70m } : r).ToArray();
        var result = FormulaChecks.Anesthesia(rows, [Shares2027], National2027, QpNational2027);
        Assert.False(result.Passed);
        Assert.StartsWith("1 of 11 factors for qualifying APM participants do not fit", result.Detail, StringComparison.Ordinal);
        Assert.Contains("01112 58: 20.70, formula 20.69", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Another_years_shares_or_swapped_gpcis_do_not_fit()
    {
        // The CY 2026 shares, from the 2026 file's workbook.
        Assert.False(FormulaChecks.Anesthesia(Factors2027, [new(0.787m, 0.147m, 0.066m)], National2027, QpNational2027).Passed);
        Assert.False(FormulaChecks.Anesthesia([.. Factors2027.Select(r => r with { PeGpci = r.MpGpci, MpGpci = r.PeGpci })], [Shares2027], National2027, QpNational2027).Passed);
    }

    [Fact]
    [Trait("Req", "ING-05")]
    public void Without_shares_the_check_says_it_did_not_recompute()
    {
        var result = FormulaChecks.Anesthesia(Factors2027, [], National2027, QpNational2027);
        Assert.True(result.Passed);
        Assert.Equal("The factors follow the national factors in their columns' names. The release has no shares sheet of its own, so they were not recomputed.", result.Detail);
    }
}
