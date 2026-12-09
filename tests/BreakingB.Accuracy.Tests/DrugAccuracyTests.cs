using System.Globalization;
using BreakingB.Engine;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Expected amounts: the October 2026 files at https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files,
/// retrieved 2026-12-08.
/// </summary>
public sealed class DrugAccuracyTests(LoadedDrugs drugs)
{
    // Insulin's coinsurance has another limit.
    private static readonly string[] Insulin = ["J1811", "J1813", "J1817"];

    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "part-b-drugs.limit")]
    public void Payment_limits_match()
    {
        var compared = new Comparison("part-b-drugs", "limit");
        foreach (var row in Report.Rows("drugs-2026-10-expected.csv"))
        {
            // A thousand units show all three decimals of the limit.
            decimal? limit = row["Limit"].Length == 0 ? null : decimal.Parse(row["Limit"], CultureInfo.InvariantCulture);
            compared.Add(row["HCPCS"], limit * 1000, drugs.Price(row["HCPCS"], 1000)[AmountKind.FeeSchedule].Value);
        }

        compared.Check();
    }

    [Fact]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "part-b-drugs.coinsurance")]
    public void Coinsurance_matches()
    {
        var compared = new Comparison("part-b-drugs", "coinsurance");
        foreach (var row in Report.Rows("drugs-2026-10-expected.csv").Where(r => r["Limit"].Length > 0 && !Insulin.Contains(r["HCPCS"])))
        {
            var allowed = decimal.Parse(row["Limit"], CultureInfo.InvariantCulture) * 1000;
            var share = decimal.Parse(row["Coinsurance"], CultureInfo.InvariantCulture) / 100;
            compared.Add(row["HCPCS"], decimal.Round(allowed * share, 2, MidpointRounding.AwayFromZero), drugs.Price(row["HCPCS"], 1000)[AmountKind.PatientResponsibility].Value);
        }

        compared.Check();
    }

    [Fact]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "part-b-drugs.not-payable")]
    public void Drugs_not_payable_are_not_paid() =>
        Assert.All(Report.Rows("drugs-2026-10-not-payable.csv"), r => Assert.Equal(0, drugs.Price(r["HCPCS Code"], 1)[AmountKind.MedicarePayment].Value));
}
