using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>Rates the caller supplies (ENG-13), by made-up rates and rules.</summary>
public sealed class SuppliedRateTests
{
    private static readonly SuppliedRate Rate = new() { Amount = 50, System = "synthetic" };

    private static SyntheticSystem System(params Adjustment[] rules) => new((A, 100, Always), (B, 80, Span("2026-01-01", "2026-02-01"))) { Rules = [.. rules] };

    private static Reason? Refused(LineRequest line, SyntheticSystem? system = null, Snapshot? data = null)
    {
        var result = Price(Request(line), data ?? Data(), system ?? System());
        Assert.Equal(result.Supplied is null, result.RefusedRates.ContainsKey("1"));
        return result.RefusedRates.GetValueOrDefault("1");
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Req", "EXP-09")]
    [Trait("Rule", "common.supplied-rate")]
    public void Encounter_is_priced_again_beside_the_default()
    {
        var request = Request(Line("1", A, session: "x"), Line("2", B, session: "x") with { SuppliedRate = Rate, Units = 3 }).With(DeductibleStatus.NotMet);
        var result = Price(request, Data(), System(new HalfAfterFirst()));

        // The default: line 2 has no rate, so what depends on it is withheld.
        Assert.Equal(["100.00", "linked_line_unavailable", "linked_line_unavailable", "linked_line_unavailable"], result.Requested.Estimate("1").Show());
        Assert.Equal("no_data_for_date", result.Requested.Estimate("2").Show()[0]);

        // With it, 3 x 50 ranks first, so line 1 is halved; and line 1 draws 50 of the deductible, line 2 the other 50.
        Assert.Equal(["100.00", "50.00", "0.00", "50.00"], result.Supplied.Estimate("1").Show());
        Assert.Equal(["150.00", "150.00", "78.40", "70.00"], result.Supplied.Estimate("2").Show());
        Assert.Equal("Estimate using your supplied rate.", Assert.Single(result.Supplied.Estimate("2").Attention).Reason.Text);
        Assert.Equal("Includes supplied rates.", Assert.Single(result.Supplied.Total(AmountKind.Allowed).Labels).Text);
        Assert.Equal("200.00", result.Supplied.Total(AmountKind.Allowed).Amount.Show());
        Assert.Equal(new RateSource(RateOrigin.User, null, null, false), result.Supplied.Estimate("2").Facts.RateSource);
        Assert.Equal(RateOrigin.CmsDataset, result.Supplied.Estimate("1").Facts.RateSource!.Origin);
        Assert.IsType<SuppliedSource>(result.Supplied.Estimate("2").Trace[0].Inputs[0].Source);
    }

    [Theory]
    [Trait("Req", "ENG-13")]
    [InlineData(true)]
    [InlineData(false)]
    public void Choosing_a_web_rate_does_not_verify_it(bool verified)
    {
        var rate = Rate with { Finding = "finding-1", Verified = verified };
        var source = Price(Request(Line("1", B) with { SuppliedRate = rate }), Data(), System()).Supplied.Estimate().Facts.RateSource;
        Assert.Equal(new RateSource(RateOrigin.WebLookup, null, "finding-1", verified), source);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Code_must_be_known_on_the_date()
    {
        Assert.Equal(ReasonCodes.RateCodeUnknown, Refused(Line("1", "TEST-9999") with { SuppliedRate = Rate })!.Code);
        Assert.Equal(ReasonCodes.RateCodeUnknown, Refused(Line("1", B) with { SuppliedRate = Rate }, data: Data(codes: Span("2026-01-01", "2026-02-01")))!.Code);
        Assert.Null(Refused(Line("1", B) with { SuppliedRate = Rate }));
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Rules_for_the_date_must_be_known()
    {
        var system = new SyntheticSystem((B, 80, Span("2026-01-01", "2026-02-01"))) { Methods = [new MethodChange(On("2026-06-01"), "the synthetic method", false)] };
        Assert.Equal(ReasonCodes.RateRulesMissing, Refused(Line("1", B) with { SuppliedRate = Rate }, system)!.Code);
    }

    [Theory]
    [Trait("Req", "ENG-13")]
    [InlineData("system")]
    [InlineData("type")]
    [InlineData("setting")]
    [InlineData("state")]
    public void Rate_must_match_the_line(string mismatch)
    {
        var line = Line("1", B) with { Setting = "elsewhere", State = "XX" };
        var rate = Rate with { Setting = "elsewhere", State = "XX" };
        Assert.Null(Refused(line with { SuppliedRate = rate }));
        var wrong = mismatch switch
        {
            "system" => rate with { System = "other" },
            "type" => rate with { Represents = "cash_price" },
            "setting" => rate with { Setting = "facility" },
            _ => rate with { State = "YY" },
        };
        Assert.Equal(ReasonCodes.RateMismatch, Refused(line with { SuppliedRate = wrong })!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Rate_without_a_setting_fits_a_system_whose_rates_have_none_in_any_setting()
    {
        var system = new SyntheticSystem((B, 80, Span("2026-01-01", "2026-02-01"))) { Within = _ => [null] };
        Assert.Null(Refused(Line("1", B) with { Setting = "facility", SuppliedRate = Rate }, system));
        Assert.Equal(ReasonCodes.RateMismatch, Refused(Line("1", B) with { Setting = "facility", SuppliedRate = Rate with { Setting = "facility" } }, system)!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Rate_without_a_setting_does_not_fit_a_line_that_could_be_in_two()
    {
        var system = new SyntheticSystem((B, 80, Span("2026-01-01", "2026-02-01"))) { Within = _ => ["facility", "elsewhere"] };
        Assert.Equal(ReasonCodes.RateMismatch, Refused(Line("1", B) with { SuppliedRate = Rate }, system)!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Web_rate_must_be_traceable()
    {
        Assert.Equal(ReasonCodes.RateNotTraceable, Refused(Line("1", B) with { SuppliedRate = Rate with { Finding = "finding-1", Traceable = false } })!.Code);
        Assert.Null(Refused(Line("1", B) with { SuppliedRate = Rate with { Finding = "finding-1" } }));
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    public void Rate_is_refused_where_there_is_one()
    {
        var result = Price(Request(Line("1", A) with { SuppliedRate = Rate }), Data(), System());
        Assert.Equal(ReasonCodes.RateNotNeeded, result.RefusedRates["1"].Code);
        Assert.Null(result.Supplied);
        Assert.Equal("100.00", result.Requested.Estimate().Show()[0]);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Rule", "common.supplied-rate")]
    public void Rate_replaces_only_the_rate()
    {
        var rate = Line("1", B) with { SuppliedRate = Rate };
        Assert.Equal(["50.00", "50.00", "no_data_for_date", "no_data_for_date"], Price(Request(rate), Data(policy: Policy(null, Policy.Coinsurance)), System()).Supplied.Estimate().Show());
        Assert.Equal("45.00", Price(Request(rate), Data(), System(new Reduction(Always))).Supplied.Estimate().Show()[1]);
    }

    [Fact]
    [Trait("Req", "ENG-13")]
    [Trait("Req", "PS-03")]
    public void Contractor_priced_code_takes_a_rate()
    {
        var result = Price(Request(Line("1", C) with { SuppliedRate = Rate }).With(DeductibleStatus.Met), Data(entries: Code(C, pricing: "46")), System());
        Assert.Equal(ReasonCodes.ContractorPriced, result.Requested.Line().Unavailable!.Code);
        Assert.Equal(["50.00", "50.00", "39.20", "10.00"], result.Supplied.Estimate().Show());
    }
}
