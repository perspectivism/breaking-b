using Xunit;
using static BreakingB.Engine.Tests.Synthetic;

namespace BreakingB.Engine.Tests;

/// <summary>Estimates as of a reference date (ENG-12), by made-up rates and rules.</summary>
public sealed class ReferenceDateTests
{
    private static readonly DateRange Half = Span("2026-01-01", "2026-07-01");

    private static SyntheticSystem Rates(DateRange a, DateRange? b = null, params Adjustment[] rules) =>
        new([(A, 100, a), .. b is { } dates ? [(B, 80m, dates)] : Array.Empty<(string, decimal, DateRange)>()]) { Rules = [.. rules] };

    private static string[] Show(ReferenceOffer? offer) =>
        [.. offer!.Sets.Select(s => $"{string.Join('+', s.Lines)} {s.Date:O}{(s.Split ? string.Empty : $" base only: {s.Reason.Code}")}"), .. offer.Refused.Select(r => $"{r.Key} refused: {r.Value.Code}")];

    [Fact]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "RES-04")]
    public void Offer_names_the_date_and_accepting_it_prices()
    {
        var offered = Price(Request(Line("1")), Data(), Rates(Half));
        Assert.Equal(["1 2026-06-30"], Show(offered.Offer));
        Assert.Equal("Medicare's rates for 2026-08-10 are not loaded: The synthetic rates.", offered.Offer!.Sets[0].Reason.Text);
        Assert.Null(offered.Provisional);

        var priced = Price(Request(Line("1")).Accept("2026-06-30"), Data(), Rates(Half));
        var estimate = priced.Provisional.Estimate();
        Assert.Equal(["100.00", "100.00", "met 78.40, not met 0.00", "met 20.00, not met 100.00"], estimate.Show());
        Assert.Equal(new DateBasis(On("2026-06-30"), true), estimate.Facts.DateBasis);
        Assert.Equal(Day, estimate.Facts.DateOfService);
        Assert.Equal("Estimate with earlier rates, as of 2026-06-30, not your date of service 2026-08-10.", Assert.Single(estimate.Attention).Reason.Text);
        Assert.Contains(ReasonCodes.Provisional, priced.Provisional!.Labels.Codes());
        Assert.Equal("Synthetic release", estimate.Facts.RateSource!.Release);
        var check = Assert.Single(estimate.Checks, c => c.Rule == "common.validity");
        Assert.Equal((CheckStatus.PartiallyChecked, ReasonCodes.NearestPriorRelease), (check.Status, check.Reasons[0].Code));
        Assert.Null(priced.Offer);

        // What was asked for stays beside it.
        Assert.Equal(ReasonCodes.NoDataForDate, priced.Requested.Estimate().Show()[0]);
        Assert.False(priced.Requested.Estimate().Facts.DateBasis.Provisional);
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Nothing_is_offered_when_nothing_is_missing() =>
        Assert.Null(Price(Request(Line("1")), Data(), Rates(Always)).Offer);

    // B has no estimate on any date, and A is paid only without it: earlier rates would show the same claim again.
    [Fact]
    [Trait("Req", "ENG-12")]
    public void A_date_that_gives_the_whole_claim_nothing_is_not_offered()
    {
        var rates = new SyntheticSystem((A, 100, Half), (B, 80, Always))
        {
            Status = (line, draft) =>
            {
                if (line.Line.Code != B && line.Claim.All(l => l.Code != B))
                {
                    return false;
                }

                draft.Unavailable(line.Line.Code == B
                    ? new Reason(ReasonCodes.ContractorPriced, ("code", B))
                    : new Reason(ReasonCodes.NoDataForDate, ("source", "The synthetic rates"), ("date", line.Day.ToString("O", System.Globalization.CultureInfo.InvariantCulture))));
                return true;
            },
        };
        Assert.Equal(["1 2026-06-30"], Show(Price(Request(Line("1")), Data(), rates).Offer));
        Assert.Equal(["1 refused: no_reference_date"], Show(Price(Request(Line("1"), Line("2", B)), Data(), rates).Offer));
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Newer_data_is_never_used_for_an_older_date()
    {
        var result = Price(Request(Line("1")), Data(), Rates(Span("2026-09-01", "2026-12-01")));
        Assert.Equal(["1 refused: no_reference_date"], Show(result.Offer));
        Assert.Equal([ReasonCodes.InputInvalid], Price(Request(Line("1")).Accept("2026-09-05"), Data(), Rates(Span("2026-09-01", "2026-12-01"))).Problems.Codes());
        Assert.Equal([ReasonCodes.InputInvalid], Price(Request(Line("1")).Accept("2026-08-10"), Data(), Rates(Half)).Problems.Codes());
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Date_with_the_split_comes_before_a_newer_one_without() =>
        Assert.Equal(["1 2026-03-31"], Show(Price(Request(Line("1")), Data(policy: Policy(Span("2026-01-01", "2026-04-01"))), Rates(Half)).Offer));

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Without_any_split_the_base_amount_is_offered()
    {
        var data = Data(policy: Policy(Span("2025-01-01", "2025-02-01")));
        Assert.Equal(["1 2026-06-30 base only: no_data_for_date"], Show(Price(Request(Line("1")), data, Rates(Half)).Offer));
        Assert.Equal(["100.00", "100.00", "no_data_for_date", "no_data_for_date"], Price(Request(Line("1")).Accept("2026-06-30"), data, Rates(Half)).Provisional.Estimate().Show());
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Split_alone_can_be_provisional()
    {
        var data = Data(policy: Policy(Half));
        var result = Price(Request(Line("1")).With(DeductibleStatus.Met).Accept("2026-06-30"), data, Rates(Always));
        Assert.Equal(["100.00", "100.00", "no_data_for_date", "no_data_for_date"], result.Requested.Estimate().Show());
        Assert.Equal(["100.00", "100.00", "78.40", "20.00"], result.Provisional.Estimate().Show());

        // A base amount alone would add nothing to the one already there.
        Assert.Equal(["1 refused: no_reference_date"], Show(Price(Request(Line("1")), Data(policy: Policy(Span("2024-01-01", "2024-02-01"))), Rates(Always)).Offer));
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Gap_that_no_date_can_fill_does_not_move_the_date()
    {
        var rates = new SyntheticSystem((A, 100, Half)) { Edits = EditSetting.Practitioner };
        var data = Data().AwaitingLicense(cptContent: true);
        var result = Price(Request(Line("1")).Accept("2026-06-30"), data, rates);
        Assert.Equal(["1 2026-06-30"], Show(Price(Request(Line("1")), data, rates).Offer));
        Assert.Equal(["Procedure-to-procedure edits", "Medically unlikely edits"], result.Provisional.Estimate().Amounts[AmountKind.Allowed].BeforeEdits);
        Assert.Contains(ReasonCodes.BeforeEdits, result.Provisional!.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Refused_when_the_code_is_newer_than_the_data() =>
        Assert.Equal(["1 refused: no_reference_date"], Show(Price(Request(Line("1")), Data(entries: Code(A, added: "2026-07-15")), Rates(Half)).Offer));

    // The code set of June says A ended in March. March's rates are not offered for August, accepted or not, and B keeps
    // its own date. G2211 as of 2026-12-31 for a day in 2027 was the case found with CMS's files.
    [Fact]
    [Trait("Req", "ENG-12")]
    public void A_code_the_nearest_data_says_ended_gets_no_older_rates_and_moves_no_other_line()
    {
        var data = Data(codes: Half, entries: Code(A, last: "2026-03-31"));
        var request = Request(Line("1"), Line("2", B));
        Assert.Equal(["2 2026-06-30", "1 refused: code_ended"], Show(Price(request, data, Rates(Half, Half)).Offer));
        Assert.Equal(["1 refused: code_ended"], Show(Price(Request(Line("1")), data, Rates(Half)).Offer));
        Assert.Equal(ReasonCodes.CodeEnded, Price(Request(Line("1")).Accept("2026-03-31"), data, Rates(Half)).Provisional.Line().Unavailable!.Code);
    }

    // The last code set loaded, June's, says A or its modifier ends with it: no day without A is loaded, and August is past it.
    [Fact]
    [Trait("Req", "ENG-12")]
    public void A_code_or_modifier_that_ends_on_the_last_loaded_day_gets_no_earlier_rates()
    {
        Assert.Equal(["1 refused: code_ended"], Show(Price(Request(Line("1")), Data(codes: Half, entries: Code(A, last: "2026-06-30")), Rates(Half)).Offer));
        var world = Data(codes: Half);
        var ending = world with { Codes = Dataset("hcpcs", Release(new CodeSet([Code(A)], [Code("ZA", last: "2026-06-30")]), Half)) };
        Assert.Equal(["1 2026-06-30"], Show(Price(Request(Line("1", modifiers: "ZA")), world, Rates(Half)).Offer));
        Assert.Equal(["1 refused: modifier_ended"], Show(Price(Request(Line("1", modifiers: "ZA")), ending, Rates(Half)).Offer));
    }

    // What the nearest data says is wrong with a line is said, in words for the date of service.
    [Fact]
    [Trait("Req", "ENG-12")]
    public void A_line_the_nearest_data_refuses_says_why()
    {
        var offer = Price(Request(Line("1"), Line("2", "TEST-9999"), Line("3", modifiers: "ZZ")), Data(codes: Half), Rates(Half)).Offer!;
        Assert.Equal(["1 2026-06-30", "2 refused: code_unknown_before", "3 refused: modifier_unknown_before"], Show(offer));
        Assert.Equal("TEST-9999 is not in the code set for 2026-06-30, the latest one loaded before the date of service.", offer.Refused["2"].Text);
    }

    // A ZIP code's file is looked up on the last loaded day too, which is not the claim's date.
    [Fact]
    [Trait("Req", "ENG-12")]
    public void A_ZIP_code_the_nearest_file_does_not_list_is_said_in_words_for_the_date_of_service()
    {
        var rates = new SyntheticSystem((A, 100, Half))
        {
            Status = (line, draft) =>
            {
                if (line.Day < On("2026-07-01"))
                {
                    draft.Unavailable(new Reason(ReasonCodes.ZipUnknown, ("zip", "00099"), ("date", $"{line.Day:O}"), ("field", "zip")));
                }

                return line.Day < On("2026-07-01");
            },
        };
        var refused = Price(Request(Line("1")), Data(), rates).Offer!.Refused["1"];
        Assert.Equal("CMS's ZIP code file for 2026-06-30, the latest one loaded before the date of service, does not list 00099.", refused.Text);
    }

    // The newest codes have the code but not every rate, and the older ones do not have it: what is wrong is the ZIP code, or
    // that no date has rates for it, never that the code is on no list.
    [Theory]
    [InlineData(true, ReasonCodes.ZipUnknownBefore)]
    [InlineData(false, ReasonCodes.NoReferenceDate)]
    [Trait("Req", "ENG-12")]
    public void A_code_newer_than_the_older_rates_is_not_said_to_be_on_no_list(bool unlisted, string expected)
    {
        var rates = new SyntheticSystem((A, 100, Half))
        {
            Status = (line, draft) =>
            {
                draft.Unavailable(line.Day >= On("2026-07-01") && unlisted
                    ? new Reason(ReasonCodes.ZipUnknown, ("zip", "00099"), ("date", $"{line.Day:O}"), ("field", "zip"))
                    : new Reason(ReasonCodes.NoDataForDate, ("source", "The synthetic rates"), ("date", $"{line.Day:O}")));
                return true;
            },
        };
        CodeSet Codes(params string[] codes) => new(codes.Select(c => Code(c)), []);
        var data = Data() with { Codes = Dataset("hcpcs", Release(Codes(B), Half), Release(Codes(A, B), Span("2026-07-01", "2026-08-01"))) };

        // Another system's rates for the newest codes are missing as well.
        var other = new SyntheticSystem((A, 50, Half)) { Name = "other" };
        Assert.Equal(expected, Price(Request(Line("1")), data, rates, other).Offer!.Refused["1"].Code);
    }

    // A claim's lines can have different dates of service: each is looked up on the day before its own.
    [Fact]
    [Trait("Req", "ENG-12")]
    public void A_line_dated_before_the_others_is_not_refused_by_data_older_than_its_own()
    {
        CodeSet Codes(params string[] codes) => new(codes.Select(c => Code(c)), []);
        var data = Data() with { Codes = Dataset("hcpcs", Release(Codes(B), Half), Release(Codes(A, B), Span("2026-07-01", "2026-08-01"))) };
        var rates = new SyntheticSystem((A, 100, Half), (B, 80, Half));
        var offer = Price(Request(Line("1", on: On("2026-07-20")), Line("2", B)), data, rates).Offer;
        Assert.Equal(["2 2026-06-30", "1 refused: no_reference_date"], Show(offer));
    }

    // Lines priced on two earlier days: one without an estimate holds back an amount only where it goes with that line on
    // that line's own day.
    [Theory]
    [InlineData(null, true, ReasonCodes.LinkedLineUnavailable)]
    [InlineData("ZZ", true, ReasonCodes.LinkedLineUnavailable)]
    [InlineData(null, false, "100.00")]
    [InlineData("ZZ", false, "100.00")]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "ENG-12")]
    public void A_refused_line_is_seen_on_the_day_of_each_line_beside_it(string? modifier, bool linked, string allowed)
    {
        var rates = new SyntheticSystem((A, 100, Span("2026-03-01", "2026-07-01")), (B, 80, Always), (C, 60, Span("2026-01-01", "2026-03-01")))
        {
            Rules = [new LinksByDay(linked ? On("2026-07-01") : On("2026-03-01"))],
            Status = (line, draft) =>
            {
                if (line.Line.Code == B)
                {
                    draft.Unavailable(new Reason(ReasonCodes.ContractorPriced));
                }

                return line.Line.Code == B;
            },
        };
        var request = Request([.. new[] { Line("1"), Line("2", B, modifiers: modifier is null ? [] : [modifier]), Line("3", C) }.Select(l => l with { Setting = OppsSystem.Setting })]);
        var data = Data(codes: Half);
        var offer = Price(request, data, rates).Offer!;
        Assert.Equal([On("2026-06-30"), On("2026-02-28")], offer.Sets.Select(s => s.Date));
        var result = Price(offer.Sets.Aggregate(request, (r, s) => r.Accept($"{s.Date:O}", [.. s.Lines])), data, rates).Provisional;
        Assert.Equal(allowed, result.Estimate("1").Show()[1]);
        Assert.Equal(modifier is null ? ReasonCodes.ContractorPriced : ReasonCodes.ModifierUnknownBefore, result.Line("2").Unavailable!.Code);
    }

    // A line refused for its modifier on a date that has other rates counts on the earlier day of the line beside it too, as it
    // does on that day itself.
    [Theory]
    [InlineData("2026-08-10")]
    [InlineData("2026-06-30")]
    [Trait("Req", "ENG-11")]
    [Trait("Req", "ENG-12")]
    public void A_refused_line_that_goes_with_another_only_on_the_earlier_day_holds_it_back(string day)
    {
        var rates = new SyntheticSystem((A, 100, Half), (B, 80, Always)) { Rules = [new LinksByDay(On("2026-07-01"))] };
        var request = Request(Line("1", on: On(day)), Line("2", B, on: On(day), modifiers: "ZZ"));
        var requested = Price(request, Data(), rates);
        var result = requested.Offer is { } offer ? Price(offer.Sets.Aggregate(request, (r, s) => r.Accept($"{s.Date:O}", [.. s.Lines])), Data(), rates).Provisional : requested.Requested;
        Assert.Equal(["100.00", ReasonCodes.LinkedLineUnavailable], result.Estimate("1").Show()[..2]);
    }

    // Two systems pay for line 1, as they do a hospital and a clinician, and only one lacks rates for the date. Line 2 keeps the
    // date, where line 1 is ranked above it: it is paid half there, though the ranking is not in effect on line 1's earlier day.
    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void A_line_that_keeps_its_date_is_paid_as_with_the_whole_claim_on_that_date()
    {
        var hospital = new SyntheticSystem((A, 200, Half)) { Name = "hospital" };
        var clinician = new SyntheticSystem((A, 100, Always), (B, 80, Span("2026-07-01", "2027-01-01"))) { Name = "clinician", Rules = [new HalfAfterFirst(dates: Span("2026-07-01", "2027-01-01"))] };
        var request = Request(Line("1", session: "x"), Line("2", B, session: "x"));
        var requested = Price(request, Data(), hospital, clinician);
        Assert.Equal("40.00", requested.Requested.Estimate("2").Show()[1]);
        Assert.Equal(["1"], requested.Offer!.Sets.SelectMany(s => s.Lines));
        var result = Price(request.Accept("2026-06-30", "1"), Data(), hospital, clinician).Provisional;
        Assert.Equal(["100.00", "200.00"], result.Line("1").Estimates.Select(e => e.Show()[0]).Order());
        Assert.Equal(["80.00", "40.00"], result.Estimate("2").Show()[..2]);
    }

    // The same with rates for line 2 on another earlier day only: line 1 ranks above it on that day, though it is not priced on
    // it. Where line 1's rate for that day is not known, neither is what line 2 is paid.
    [Theory]
    [InlineData(true, "40.00")]
    [InlineData(false, ReasonCodes.NoCommonDate)]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void A_line_priced_on_another_earlier_day_counts_as_it_would_on_this_one(bool known, string allowed)
    {
        var spring = Span("2026-03-01", "2026-07-01");
        var hospital = new SyntheticSystem((A, 200, Span("2026-01-01", "2026-03-01"))) { Name = "hospital" };
        var clinician = new SyntheticSystem((A, 100, known ? Always : Span("2026-01-01", "2026-03-01")), (B, 80, spring)) { Name = "clinician", Rules = [new HalfAfterFirst(dates: spring)] };
        var request = Request(Line("1", session: "x"), Line("2", B, session: "x"));
        var result = Price(request.Accept("2026-02-28", "1").Accept("2026-06-30", "2"), Data(), hospital, clinician).Provisional;
        Assert.Equal(["100.00", "200.00"], result.Line("1").Estimates.Select(e => e.Show()[1]).Order());
        Assert.Equal(["80.00", allowed], result.Estimate("2").Show()[..2]);
    }

    // Links line 1 with line 2 as the latter is by the data before a day, like therapy that is on the clinician's claim or
    // the hospital's by what the hospital's rates say of it.
    private sealed class LinksByDay(DateOnly until) : Adjustment
    {
        public override string Rule => "synthetic.half";

        public override int Position => 1;

        public override DateRange Dates => Always;

        public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
            line.Line.Id == "1" || (line.Line.Id == "2" && line.Day < until) ? "x" : null;

        public override void Apply(IReadOnlyList<Draft> linked)
        {
        }
    }

    // The limit is 1 unit a day. A line with a modifier that is not valid is no service of that day: the other line is paid
    // with earlier rates, as it is on a date with rates. A valid second line still takes the claim over the limit.
    [Theory]
    [InlineData("2026-08-10", "ZZ", "100.00", ReasonCodes.ModifierUnknownBefore)]
    [InlineData("2026-06-30", "ZZ", "100.00", ReasonCodes.ModifierUnknown)]
    [InlineData("2026-08-10", null, "0.00", null)]
    [InlineData("2026-06-30", null, "0.00", null)]
    [Trait("Req", "ENG-12")]
    [Trait("Req", "ENG-03")]
    public void A_line_earlier_rates_leave_out_as_not_valid_counts_in_no_edit_of_the_others(string day, string? modifier, string allowed, string? why)
    {
        var rates = new SyntheticSystem((A, 100, Half)) { Edits = EditSetting.Practitioner };
        var data = Data(codes: Half).WithEdits(Pairs(), Limits(limits: (A, 1, 2)), Limits(), AddOns());
        var other = Line("2", on: On(day));
        var request = Request(Line("1", on: On(day)), modifier is null ? other : other with { Modifiers = [modifier] });
        var requested = Price(request, data, rates);
        var result = requested.Offer is { } offer ? Price(offer.Sets.Aggregate(request, (r, s) => r.Accept($"{s.Date:O}", [.. s.Lines])), data, rates).Provisional : requested.Requested;
        Assert.Equal(allowed, result.Estimate("1").Show()[1]);
        Assert.Equal(why, result.Line("2").Unavailable?.Code);
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Refused_when_the_contractor_prices_it()
    {
        var rates = new SyntheticSystem((A, 100, Span("2026-05-01", "2026-06-01")))
        {
            Status = (line, draft) =>
            {
                if (line.Day < On("2026-07-01"))
                {
                    draft.Unavailable(new Reason(ReasonCodes.ContractorPriced));
                }

                return line.Day < On("2026-07-01");
            },
        };
        Assert.Equal(["1 refused: contractor_priced"], Show(Price(Request(Line("1")), Data(), rates).Offer));
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Refused_for_a_code_or_modifier_invalid_on_the_date_of_service()
    {
        var ended = Data(entries: Code(A, last: "2026-07-31"));
        Assert.Null(Price(Request(Line("1")), ended, Rates(Half)).Offer);
        var result = Price(Request(Line("1")).Accept("2026-06-30"), ended, Rates(Half));
        Assert.Equal(ReasonCodes.CodeEnded, result.Provisional.Line().Unavailable!.Code);
        var modifier = Price(Request(Line("1") with { Modifiers = ["ZZ"] }).Accept("2026-06-30"), Data(), Rates(Half));
        Assert.Equal(ReasonCodes.ModifierUnknown, modifier.Provisional.Line().Unavailable!.Code);
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Refused_when_the_method_changed_and_is_not_implemented()
    {
        var rates = new SyntheticSystem((A, 100, Half)) { Methods = [new MethodChange(On("2026-08-01"), "the synthetic method", false)] };
        Assert.Null(Price(Request(Line("1")), Data(), rates).Offer);
        Assert.Equal(["1 refused: not_implemented_in_release"], Show(Price(Request(Line("1")), Data(codes: Half), rates).Offer));
        Assert.Equal(ReasonCodes.NotImplementedInRelease, Price(Request(Line("1")).Accept("2026-06-30"), Data(), rates).Provisional.Line().Unavailable!.Code);

        // One that came before the reference date or is implemented does not matter.
        var known = new SyntheticSystem((A, 100, Half)) { Methods = [new MethodChange(On("2026-08-01"), "the synthetic method", true)] };
        Assert.Equal(["1 2026-06-30"], Show(Price(Request(Line("1")), Data(), known).Offer));
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Validity_on_the_date_of_service_can_be_unverified()
    {
        var result = Price(Request(Line("1")).Accept("2026-06-30"), Data(codes: Half), Rates(Half));
        Assert.Contains(ReasonCodes.UnverifiedOnDate, result.Provisional.Estimate().Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.UnverifiedOnDate, Price(Request(Line("1")).Accept("2026-06-30"), Data(), Rates(Half)).Provisional.Estimate().Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Entered_deductible_counts_only_in_the_same_year()
    {
        var same = Price(Request(Line("1")).With(DeductibleStatus.Met).Accept("2026-06-30"), Data(), Rates(Half));
        Assert.Equal("20.00", same.Provisional.Estimate().Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Contains("Deductible status as entered.", same.Provisional.Estimate().Facts.Labels.Select(l => l.Text));
        Assert.DoesNotContain(ReasonCodes.ReferenceYear, same.Provisional.Estimate().Facts.Labels.Codes());

        var other = Price(Request(Line("1")).With(DeductibleStatus.Met).Accept("2025-12-31"), Data(), Rates(Span("2025-01-01", "2026-01-01")));
        Assert.Equal("met 20.00, not met 100.00", other.Provisional.Estimate().Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Contains(ReasonCodes.ReferenceYear, other.Provisional.Estimate().Facts.Labels.Codes());
        Assert.DoesNotContain(ReasonCodes.ReferenceStatusAsEntered, other.Provisional.Estimate().Facts.Labels.Codes());
        Assert.Equal(DeductibleStatus.Met, other.Request.Deductibles[2026].Status);

        // The question was answered, for the year of the service: the estimate says why it shows both cases, and asks nothing.
        var labels = other.Provisional.Estimate().Facts.Labels;
        Assert.DoesNotContain(ReasonCodes.DefaultDeductible, labels.Codes());
        Assert.Equal(
            "Your answer about the Part B deductible is for 2026. This estimate uses the amounts of 2025, so both cases are shown.",
            labels.Single(l => l.Code == ReasonCodes.ReferenceYearDeductible).Text);
        var unanswered = Price(Request(Line("1")).Accept("2025-12-31"), Data(), Rates(Span("2025-01-01", "2026-01-01")));
        Assert.Contains(ReasonCodes.DefaultDeductible, unanswered.Provisional.Estimate().Facts.Labels.Codes());
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Accepted_date_is_honored_when_the_date_of_service_became_priceable()
    {
        var result = Price(Request(Line("1")).Accept("2026-06-30"), Data(), Rates(Always));
        Assert.Equal("100.00", result.Requested.Estimate().Show()[0]);
        Assert.Equal("100.00", result.Provisional.Estimate().Show()[0]);
        Assert.Null(result.Offer);
    }

    [Fact]
    [Trait("Req", "ENG-12")]
    public void Accepted_date_that_no_longer_serves_is_not_replaced()
    {
        var result = Price(Request(Line("1")).Accept("2026-06-30"), Data(), Rates(Span("2026-01-01", "2026-04-01")));
        Assert.Equal("2026-06-30 can no longer be used for this estimate.", result.Provisional.Line().Unavailable!.Text);
        Assert.Equal(["1 2026-03-31"], Show(result.Offer));
        Assert.Equal(new NextStep(NextAction.ReferenceDate, Date: On("2026-03-31")), Assert.Single(Assert.Single(result.Provisional.Line().Attention).NextSteps));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void Encounter_prefers_one_date_even_to_newer_ones()
    {
        var rates = Rates(Half, Span("2026-01-01", "2026-03-01"));
        var request = Request(Line("1", A), Line("2", B));
        Assert.Equal(["1+2 2026-02-28"], Show(Price(request, Data(), rates).Offer));
        var result = Price(request.With(DeductibleStatus.Met).Accept("2026-02-28"), Data(), rates).Provisional;
        Assert.Equal("180.00", result.Total(AmountKind.Allowed).Amount.Show());
        Assert.Equal("36.00", result.Total(AmountKind.PatientResponsibility).Amount.Show());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void Common_date_with_base_amounts_only_does_not_override_a_split()
    {
        // Cost sharing is missing from May. Line 2 has rates only then.
        var data = Data(policy: Policy(Span("2026-01-01", "2026-05-01")));
        var rates = Rates(Half, Span("2026-05-01", "2026-07-01"));
        var request = Request(Line("1", A), Line("2", B));
        Assert.Equal(["1 2026-04-30", "2 2026-06-30 base only: no_data_for_date"], Show(Price(request, data, rates).Offer));

        var result = Price(request.Accept("2026-04-30", "1").Accept("2026-06-30", "2"), data, rates).Provisional;
        Assert.Equal(["100.00", "100.00", "met 78.40, not met 0.00", "met 20.00, not met 100.00"], result.Estimate("1").Show());
        Assert.Equal(["80.00", "80.00", "no_data_for_date", "no_data_for_date"], result.Estimate("2").Show());
        var total = result.Total(AmountKind.Allowed);
        Assert.Equal(ReasonCodes.MixedDates, total.Amount.Show());
        Assert.Equal([("100.00", On("2026-04-30")), ("80.00", On("2026-06-30"))], total.Subtotals.Select(s => (s.Amount.Show(), s.DateBasis!.Day)));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void Sets_are_honored_one_by_one()
    {
        var rates = Rates(Span("2026-05-01", "2026-07-01"), Span("2026-01-01", "2026-03-01"));
        var request = Request(Line("1", A), Line("2", B));
        Assert.Equal(["1 2026-06-30", "2 2026-02-28"], Show(Price(request, Data(), rates).Offer));
        var both = Price(request.Accept("2026-06-30", "1").Accept("2026-02-28", "2"), Data(), rates);
        Assert.Equal(ReasonCodes.MixedDates, both.Provisional.Total(AmountKind.Allowed).Amount.Show());
        Assert.Null(both.Offer);

        // The second date never had data, as after a rollback.
        var one = Price(request.With(DeductibleStatus.NotMet).Accept("2026-06-30", "1").Accept("2026-04-15", "2"), Data(), rates);
        Assert.Equal("100.00", one.Provisional.Estimate("1").Amounts[AmountKind.PatientResponsibility].Show());
        Assert.Contains("For priced lines only. Not included: line 2.", one.Provisional.Estimate("1").Facts.Labels.Select(l => l.Text));
        Assert.Equal(ReasonCodes.ReferenceDateNotEligible, one.Provisional.Line("2").Unavailable!.Code);
        Assert.Equal(["2 2026-02-28"], Show(one.Offer));
        var total = one.Provisional.Total(AmountKind.Allowed);
        Assert.Equal(ReasonCodes.LineUnavailable, total.Amount.Show());
        Assert.Equal("100.00", Assert.Single(total.Subtotals).Amount.Show());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void Linked_lines_share_a_date()
    {
        // Line 1's newest date is in June, but the two are linked and line 2's is in February. Line 3 is on its own.
        var rates = new SyntheticSystem((A, 100, Half), (B, 80, Span("2026-01-01", "2026-03-01")), (C, 60, Span("2026-05-01", "2026-06-01"))) { Rules = [new HalfAfterFirst()] };
        var request = Request(Line("1", A, session: "x"), Line("2", B, session: "x"), Line("3", C));
        Assert.Equal(["1+2 2026-02-28", "3 2026-05-31"], Show(Price(request, Data(), rates).Offer));
        var result = Price(request.Accept("2026-02-28", "1", "2").Accept("2026-05-31", "3"), Data(), rates).Provisional;
        Assert.Equal(["100.00", "40.00", "60.00"], result!.Lines.Select(l => l.Estimates[0].Amounts[AmountKind.Allowed].Show()));
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void Linked_lines_without_a_common_date_keep_their_own_amounts()
    {
        var rates = Rates(Span("2026-05-01", "2026-07-01"), Span("2026-01-01", "2026-03-01"), new HalfAfterFirst());
        var request = Request(Line("1", A, session: "x"), Line("2", B, session: "x"));
        Assert.Equal(["1 2026-06-30 base only: no_common_date", "2 2026-02-28 base only: no_common_date"], Show(Price(request, Data(), rates).Offer));
        var result = Price(request.Accept("2026-06-30", "1").Accept("2026-02-28", "2"), Data(), rates).Provisional;
        Assert.Equal(["100.00", "no_common_date", "no_common_date", "no_common_date"], result.Estimate("1").Show());
        Assert.Equal(["80.00", "no_common_date", "no_common_date", "no_common_date"], result.Estimate("2").Show());
    }

    [Fact]
    [Trait("Req", "ENG-09")]
    [Trait("Req", "ENG-12")]
    public void Line_that_nothing_can_price_does_not_stop_the_others() =>
        Assert.Equal(["1 2026-06-30"], Show(Price(Request(Line("1"), Line("2", "TEST-9999")), Data(), Rates(Half)).Offer));

    [Fact]
    [Trait("Req", "ENG-02")]
    public void Same_request_gives_the_same_result()
    {
        var request = Request(Line("1", A, session: "x"), Line("2", B, session: "x")).Accept("2026-02-28");
        var system = Rates(Half, Span("2026-01-01", "2026-03-01"), new HalfAfterFirst());
        static string Write(PricingResult result) => System.Text.Json.JsonSerializer.Serialize(new { result.Offer, result.Bundle, Lines = result.Provisional!.Lines.SelectMany(l => l.Estimates).Select(e => (string[])[.. e.Show(), .. e.Trace.Select(s => s.Substituted)]) });
        Assert.Equal(Write(Price(request, Data(), system)), Write(Price(request, Data(), system)));
        Assert.Equal(7, Price(request, Data(), system).Bundle);
    }
}
