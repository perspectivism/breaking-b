using System.Globalization;
using System.Text;
using BreakingB.Bulk.Reading;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The 835 reader on SYNTHETIC files (EDI-05, EDI-11, RCN-04): what it reads, what it skips with its position, and what
/// it refuses. Messages never quote a value from the file (BULK-05).
/// </summary>
public sealed class RemittanceReaderTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Adjustment[] Paid = [new("CO", "45", 15m), new("PR", "2", 6m), new("CO", "253", 0.48m)];

    [Fact]
    [Trait("Req", "RCN-04")]
    [Trait("Req", "EDI-13")]
    public async Task A_remittance_line_carries_what_was_paid_its_amounts_dates_adjustments_and_remarks()
    {
        var file = Synthetic835.File(
            23.52m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m),
                "MOA***MA01",
                .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid, modifiers: "JW", units: "3", remark: "N1"),
            ],
            [Synthetic835.ProviderAdjustment("WO", -1.25m)]);
        var items = await ReadAsync(file);

        var claim = Assert.IsType<RemittanceClaim>(items[0]);
        Assert.Equal(("TESTCLAIM1", "1", 45m, 23.52m, 6m), (claim.ControlNumber, claim.Status, claim.Charge, claim.Payment, claim.PatientResponsibility));
        Assert.Equal(new DateOnly(2026, 12, 10), claim.Paid);
        Assert.Equal(["MA01"], claim.Remarks);
        Assert.Empty(claim.Adjustments);
        var line = Assert.Single(claim.Lines);
        Assert.Equal(("HC", TestWorld.Drug, 45m, 23.52m, 30m, 3m), (line.Qualifier, line.Code, line.Charge, line.Payment, line.Allowed, line.UnitsPaid));
        Assert.Equal(["JW"], line.Modifiers);
        Assert.Equal((new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 1)), (line.From, line.Through));
        Assert.Equal([new RemittanceAdjustment("CO", "45", 15m, null), new RemittanceAdjustment("CO", "253", 0.48m, null), new RemittanceAdjustment("PR", "2", 6m, null)], line.Adjustments);
        Assert.Equal(["N1"], line.Remarks);
        Assert.Null(line.OriginalCode);
        Assert.Equal(("HC", TestWorld.Drug), (line.Submitted.Qualifier, line.Submitted.Code));

        // The transaction's payment and its provider-level adjustment, apart from the claims (RCN-02); the provider and
        // the adjustment's reference are not kept.
        var payment = Assert.IsType<RemittancePayment>(items[1]);
        Assert.Equal(23.52m, payment.TotalPayment);
        Assert.Equal([new ProviderAdjustment(new DateOnly(2026, 12, 31), "WO", -1.25m)], payment.ProviderAdjustments);
        Assert.Equal(2, items.Count);
    }

    [Fact]
    [Trait("Req", "RCN-04")]
    public async Task A_line_Medicare_changed_carries_what_was_submitted_and_a_service_period_carries_both_days()
    {
        var file = Synthetic835.File(
            0m,
            [
                .. Synthetic835.Claim("TESTCLAIM1", 45m, 0m),
                $"SVC*HC:{TestWorld.Cane}:NU*45.00*0.00**1*HC:{TestWorld.Unpriced}:RR*2",
                "DTM*150*20260801",
                "DTM*151*20260803",
                "CAS*CO*TEST1*45.00",
            ]);
        var line = Assert.Single(Assert.IsType<RemittanceClaim>((await ReadAsync(file))[0]).Lines);
        Assert.Equal((TestWorld.Unpriced, 2m), (line.OriginalCode, line.OriginalUnits));
        Assert.Equal(["RR"], line.OriginalModifiers);
        Assert.Equal(TestWorld.Unpriced, line.Submitted.Code);
        Assert.Equal(["RR"], line.Submitted.Modifiers);
        Assert.Equal((new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 3)), (line.From, line.Through));
        Assert.Null(line.Allowed);
    }

    // A clearinghouse puts each payment in an interchange of its own; some programs wrap a file at a fixed width.
    [Theory]
    [Trait("Req", "EDI-06")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Several_interchanges_and_lines_cut_at_a_fixed_width_are_read_as_one_file(bool wrapped)
    {
        string One(string number) => Synthetic835.File(23.52m, [.. Synthetic835.Claim(number, 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid)]);
        var file = One("TESTCLAIM1") + One("TESTCLAIM2");
        var items = await ReadAsync(wrapped ? string.Join("\r\n", file.Chunk(80).Select(c => new string(c))) : file);
        Assert.Equal([("TESTCLAIM1", 1), ("TESTCLAIM2", 2)], items.OfType<RemittanceClaim>().Select(c => (c.ControlNumber, c.Claim)));
        Assert.Equal([1, 2], items.OfType<RemittancePayment>().Select(p => p.Transaction));
        Assert.All(items.OfType<RemittanceClaim>(), c => Assert.Equal(("MB", false), (c.Payer, c.AnotherPayer)));

        // A segment is counted through the whole file, so a position names one place.
        var at = items.OfType<RemittanceClaim>().Select(c => int.Parse(c.Position.Split("segment ")[1], CultureInfo.InvariantCulture)).ToList();
        Assert.True(at[1] > at[0] + 10);
    }

    // A claim Medicare denied as a whole has no service lines: its own adjustments take the charge.
    [Theory]
    [Trait("Req", "RCN-02")]
    [InlineData("CAS*CO*TEST1*45.00", true)]
    [InlineData("CAS*CO*TEST1*40.00", false)]
    [InlineData("CAS*OA*23*45.00", false)]
    [InlineData("CAS*PR*1*45.00", false)]
    public async Task A_claim_without_lines_is_read_only_when_its_adjustments_deny_it(string cas, bool read)
    {
        var item = Assert.Single(await ReadAsync(Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m, status: "4"), cas])), i => i is not RemittancePayment);
        if (read)
        {
            Assert.True(Assert.IsType<RemittanceClaim>(item).DeniedWhole);
            return;
        }

        var skipped = Assert.IsType<RemittanceSkipped>(item);
        Assert.Equal(("The claim has no service lines.", "TESTCLAIM1"), (skipped.Reason, skipped.ControlNumber));
    }

    [Theory]
    [Trait("Req", "EDI-07")]
    [InlineData("CLP*TESTCLAIM1*99*45.00*23.52*6.00*MB", "claim status code")]
    [InlineData("CLP*TESTCLAIM1*1*45.00*ABC*6.00*MB", "charge, payment or patient responsibility")]
    [InlineData("CLP**1*45.00*23.52*6.00*MB", "patient control number")]
    public async Task A_claim_with_an_unusable_value_is_skipped_with_its_position_and_no_value(string clp, string why)
    {
        var file = Synthetic835.File(0m, [clp, .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid), .. Synthetic835.Claim("TESTCLAIM2", 45m, 23.52m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid)]);
        var items = await ReadAsync(file);
        var skipped = Assert.IsType<RemittanceSkipped>(items[0]);
        Assert.Contains(why, skipped.Reason, StringComparison.Ordinal);
        Assert.StartsWith("remittance claim 1, segment", skipped.Position, StringComparison.Ordinal);
        Assert.DoesNotContain("ABC", skipped.Reason, StringComparison.Ordinal);
        Assert.Equal("TESTCLAIM2", Assert.IsType<RemittanceClaim>(items[1]).ControlNumber);
    }

    [Theory]
    [Trait("Req", "EDI-07")]
    [InlineData("SVC*ZZ:J0739*45.00*23.52", "code qualifier")]
    [InlineData("SVC*HC:J0739:TOOLONG*45.00*23.52", "code qualifier")]
    [InlineData("SVC*HC:J0739*45.00", "charge or payment")]
    [InlineData("SVC*HC:J0739*45.00*23.52**X", "units")]
    public async Task A_line_with_an_unusable_value_skips_its_claim(string svc, string why)
    {
        var file = Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m), svc, "DTM*472*20260801"]);
        Assert.Contains(why, Assert.IsType<RemittanceSkipped>(Assert.Single(await ReadAsync(file), i => i is not RemittancePayment)).Reason, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "EDI-07")]
    public async Task An_837_file_and_other_transactions_are_refused_with_a_message()
    {
        var claims = await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(Synthetic837.File(Synthetic837.OneDrugClaim())));
        Assert.Contains("837 claim file", claims.Message, StringComparison.Ordinal);

        var other = Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [])]).Replace("ST*835", "ST*999", StringComparison.Ordinal);
        Assert.Contains("not an 835", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(other))).Message, StringComparison.Ordinal);

        // Without its total payment, the transaction is refused (S19, BPR02).
        var unpaid = Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [])]).Replace("BPR*I*0.00", "BPR*I*X", StringComparison.Ordinal);
        Assert.Contains("BPR02", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(unpaid))).Message, StringComparison.Ordinal);

        var miscounted = Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [])]).Replace("SE*", "SE*9", StringComparison.Ordinal);
        Assert.Contains("SE", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(miscounted))).Message, StringComparison.Ordinal);

        // A transaction header naming another implementation than its group's, and an interchange trailer that miscounts its groups.
        var file = Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [])]);
        var mismatched = file.Replace("ST*835*0001*" + Synthetic835.Implementation, "ST*835*0001*005010X221", StringComparison.Ordinal);
        Assert.Contains("different implementations", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(mismatched))).Message, StringComparison.Ordinal);
        var trailer = file.Replace("IEA*1*", "IEA*2*", StringComparison.Ordinal);
        Assert.Contains("IEA", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(trailer))).Message, StringComparison.Ordinal);
    }

    // No CMS 835 source limits an interchange to one functional group, as S1 does for an 837 file, so each is read.
    [Fact]
    [Trait("Req", "EDI-07")]
    [Trait("Req", "RCN-04")]
    public async Task An_interchange_may_hold_several_functional_groups()
    {
        var file = Synthetic835.File(23.52m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid)]);
        var start = file.IndexOf("GS*", StringComparison.Ordinal);
        var end = file.IndexOf("IEA*", StringComparison.Ordinal);
        var second = file[start..end]
            .Replace("*1200*1*X*", "*1200*2*X*", StringComparison.Ordinal)
            .Replace("GE*1*1", "GE*1*2", StringComparison.Ordinal)
            .Replace("TESTCLAIM1", "TESTCLAIM2", StringComparison.Ordinal);
        var two = file[..end] + second + file[end..].Replace("IEA*1*", "IEA*2*", StringComparison.Ordinal);
        var items = await ReadAsync(two);
        Assert.Equal(["TESTCLAIM1", "TESTCLAIM2"], items.OfType<RemittanceClaim>().Select(c => c.ControlNumber));
        Assert.Equal(2, items.OfType<RemittancePayment>().Count());
    }

    [Fact]
    [Trait("Req", "EDI-11")]
    public async Task Several_claims_other_delimiters_and_line_breaks_read_the_same()
    {
        List<string> body =
        [
            .. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid),
            .. Synthetic835.Claim("TESTCLAIM2", 90m, 47.04m), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid), .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid, date: "20260802"),
        ];
        var plain = await ReadAsync(Synthetic835.File(70.56m, body));
        var other = await ReadAsync(Synthetic835.File(70.56m, body, delimiters: new Delimiters('!', '\\', '{', '\'', "\r\n")));
        Assert.Equal(3, plain.Count);
        Assert.Equal(
            plain.OfType<RemittanceClaim>().Select(c => (c.ControlNumber, c.Lines.Count, c.Lines[^1].From)),
            other.OfType<RemittanceClaim>().Select(c => (c.ControlNumber, c.Lines.Count, c.Lines[^1].From)));
    }

    [Fact]
    [Trait("Req", "EDI-10")]
    public async Task A_claim_past_the_line_or_adjustment_limit_is_skipped_and_too_many_claims_or_provider_adjustments_refuse_the_file()
    {
        var lines = Enumerable.Range(0, RemittanceAdvice.MostLinesPerClaim + 1).SelectMany(_ => Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, []));
        var big = await ReadAsync(Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. lines]));
        Assert.Contains("more than 449", Assert.IsType<RemittanceSkipped>(big[0]).Reason, StringComparison.Ordinal);

        // Adjustments and remark codes are capped per claim, so one claim cannot fill memory.
        var adjustments = Enumerable.Repeat("CAS*CO*45*0.01", RemittanceAdvice.MostEntriesPerClaim + 1);
        var adjusted = await ReadAsync(Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, []), .. adjustments]));
        Assert.Contains("adjustments and remark codes", Assert.IsType<RemittanceSkipped>(adjusted[0]).Reason, StringComparison.Ordinal);

        var provider = Synthetic835.File(
            0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [])], Enumerable.Repeat(Synthetic835.ProviderAdjustment("WO", 1m), RemittanceAdvice.MostProviderAdjustments + 1));
        Assert.Contains("provider-level adjustments", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(provider))).Message, StringComparison.Ordinal);

        // Transactions of nothing but a payment are capped too, since each one's payment is kept with the file.
        var transactions = Enumerable.Range(1, RemittanceAdvice.MostTransactions + 1).SelectMany(n =>
        {
            var number = n.ToString("D5", CultureInfo.InvariantCulture);
            return new[] { $"ST*835*{number}*{Synthetic835.Implementation}", "BPR*I*0.00*C*CHK************20261210", $"SE*3*{number}" };
        });
        var payments = Synthetic837.Envelope([$"GS*HP*TESTPAYER*TESTRECEIVER*20261210*1200*1*X*{Synthetic835.Implementation}", .. transactions, $"GE*{RemittanceAdvice.MostTransactions + 1}*1"]);
        Assert.Contains($"more than {RemittanceAdvice.MostTransactions} transactions", (await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(payments))).Message, StringComparison.Ordinal);

        var two = Synthetic835.File(0m, [.. Synthetic835.Claim("TESTCLAIM1", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, []), .. Synthetic835.Claim("TESTCLAIM2", 45m, 0m), .. Synthetic835.Line(TestWorld.Drug, 45m, 0m, 0m, [])]);
        await Assert.ThrowsAsync<UploadRejectedException>(() => ReadAsync(two, new UploadLimits { MostClaims = 1 }));
    }

    [Fact]
    [Trait("Req", "EDI-10")]
    public async Task Fuzzed_files_are_read_or_refused_never_crash_the_reader()
    {
        // A seeded fuzz: each run is the same, and a failure names the run that caused it.
        var good = Synthetic835.File(
            23.52m,
            [.. Synthetic835.Claim("TESTCLAIM1", 45m, 23.52m, 6m), "MOA***MA01", .. Synthetic835.Line(TestWorld.Drug, 45m, 23.52m, 30m, Paid, remark: "N1")],
            [Synthetic835.ProviderAdjustment("WO", -1.25m)],
            new Delimiters(LineBreak: "\n"));
        var random = new Random(835);
        var alphabet = "*:^~\n\r>|!0123456789ABCHLMPQSTV.- ";
        for (var run = 0; run < 3000; run++)
        {
            var text = new StringBuilder(good);
            for (var edits = random.Next(1, 6); edits > 0; edits--)
            {
                var at = random.Next(text.Length);
                switch (random.Next(3))
                {
                    case 0:
                        text.Remove(at, Math.Min(random.Next(1, 20), text.Length - at));
                        break;
                    case 1:
                        text.Insert(at, alphabet[random.Next(alphabet.Length)]);
                        break;
                    default:
                        text[at] = alphabet[random.Next(alphabet.Length)];
                        break;
                }
            }

            try
            {
                await ReadAsync(text.ToString(), new UploadLimits { MostSegmentCharacters = 200, MostSegments = 500 });
            }
            catch (UploadRejectedException)
            {
            }
            catch (Exception e)
            {
                Assert.Fail($"Run {run} threw {e.GetType().Name}: {e.Message}");
            }
        }
    }

    private static async Task<List<RemittanceItem>> ReadAsync(string file, UploadLimits? limits = null)
    {
        var items = new List<RemittanceItem>();
        await foreach (var item in RemittanceAdvice.ReadAsync(new StringReader(file), limits ?? UploadLimits.Standard, Cancel))
        {
            items.Add(item);
        }

        return items;
    }
}
