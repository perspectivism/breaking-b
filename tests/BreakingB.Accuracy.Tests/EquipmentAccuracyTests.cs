using System.Globalization;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Expected amounts: the October 2026 release (DME26-D) at
/// https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d, retrieved 2026-12-08.
/// </summary>
public sealed class EquipmentAccuracyTests(LoadedEquipment equipment)
{
    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "dmepos.location")]
    [Trait("Rule", "dmepos.modifiers")]
    public void State_and_rural_amounts_match_the_grid()
    {
        var compared = new Comparison();
        foreach (var row in Report.Rows("dme26-d-grid.csv"))
        {
            string[] modifiers = [row["Mod"], row["Mod2"]];
            var (nonRural, rural) = (Published(row["NR"]), Published(row["R"]));
            compared.Add($"{row["HCPCS"]} {string.Join(' ', modifiers)} {row["State"]}", nonRural, equipment.Price(row["HCPCS"], modifiers, row["State"]));

            // Without a rural amount, the other applies (DMEREAD 2026.pdf, in the same archive).
            compared.Add($"{row["HCPCS"]} {string.Join(' ', modifiers)} {row["State"]} rural", rural ?? nonRural, equipment.Price(row["HCPCS"], modifiers, $"{row["State"]} rural"), counts: rural is not null);
        }

        compared.Check("state");
    }

    [Fact]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "dmepos.former-area")]
    public void Former_bidding_area_amounts_match() => Compare("area", "dme26-d-area-expected.csv", r => r["Area"]);

    [Fact]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "dmepos.mail-order")]
    public void Mail_order_amounts_match() => Compare("mail-order", "dme26-d-mail-order-expected.csv", _ => "AL");

    // A zero is no amount.
    private static decimal? Published(string amount) => decimal.Parse(amount, CultureInfo.InvariantCulture) is > 0 and var value ? value : null;

    private void Compare(string id, string file, Func<IReadOnlyDictionary<string, string>, string> place)
    {
        var compared = new Comparison();
        foreach (var row in Report.Rows(file))
        {
            string[] modifiers = [row["Mod"], row["Mod2"], row["Mod3"]];
            compared.Add($"{row["HCPCS"]} {string.Join(' ', modifiers)} {place(row)}", Published(row["Amount"]), equipment.Price(row["HCPCS"], modifiers, place(row)));
        }

        compared.Check(id);
    }

    private sealed class Comparison
    {
        private readonly List<string> _mismatches = [];
        private int _compared;

        /// <param name="counts">Whether CMS publishes an amount here, so that a match is evidence.</param>
        public void Add(string what, decimal? expected, decimal? actual, bool counts = true)
        {
            _compared += counts && expected is not null ? 1 : 0;
            if (expected != actual)
            {
                _mismatches.Add($"{what}: CMS {expected}, Breaking B {actual}");
            }
        }

        public void Check(string id) => Report.Check("dmepos", id, _compared, _mismatches);
    }
}
