using System.Globalization;
using BreakingB.Engine;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Expected amounts: the grid of fees for parenteral and enteral nutrition in the January 2027 release (DME27) at
/// https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme27, retrieved 2026-12-16. The fees
/// priced are loaded from its text file. The ZIP codes are made up.
/// </summary>
public sealed class NutritionAccuracyTests
{
    [Fact]
    [Trait("Req", "TST-02")]
    [Trait("Req", "TST-07")]
    [Trait("Rule", "dmepos.nutrition")]
    public async Task Fees_match_the_grid()
    {
        var rows = Report.Rows("dme27-nutrition-grid.csv").ToList();
        var zips = rows.Select(r => r["State"]).Distinct().SelectMany(s => new[] { s, $"{s} rural" }).Select((place, i) => (place, zip: (i + 1).ToString("D5", CultureInfo.InvariantCulture))).ToDictionary(z => z.place, z => z.zip);
        var data = await Sample.LoadAsync(
            "dmepos",
            "https://www.cms.gov/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule",
            "DME27",
            // The release's other files, each with one made-up row.
            ("DMEPOS27_JAN.txt", "2027~A4216~  ~  ~J~OS~A~00~AL     ~000000.00~000000.00~000000.00~000001.00~0~0~ ~Made up\r\n"),
            ("DMEPEN27_JAN.txt", Report.Read("dme27-nutrition-text.txt")),
            ("Former CBA Fee Schedule File - JAN2027.csv", "HCPCS,Mod,Mod2,Mod3,CATG,\"Near, AL\",Description\r\nA4216,,,,OS,1.00,Made up\r\n"),
            ("Former CBA National Mail-Order DTS Fee Schedule - JAN2027.csv", "HCPCS,Mod,Mod2,Mod3,CATG,National Mail-Order,Description,,\r\nA4253,NU,KL,,SU,1.00,Made up,,\r\n"),
            ("DME Rural Zip Code Quarter 1 2027.csv", string.Join("\r\n", zips.Where(z => z.Key.EndsWith(" rural", StringComparison.Ordinal)).Select(z => $"{z.Key[..2]},{z.Value},202701").Prepend("STATE,DMEPOS RURAL ZIP CODE,YEAR/QTR")) + "\r\n"),
            ("Former CBA ZIP Code File - JAN2027.csv", "CBA State,CBA ZIP Code,CBA Name Short,CBA Name,Year/Qtr\r\nAL,99999,\"Near, AL\",\"Near, AL\",202701\r\n"));
        var rates = data.Equipment.Releases.Single().Data.Rates;
        data = data with
        {
            Codes = Sample.Codes(rates.Items.Keys, rates.Modifiers),
            Places = Sample.MadeUp("zip-locality", new Places(zips.Select(z => (z.Value, new Place(z.Key[..2], string.Empty, string.Empty, "urban"), false, Sample.MadeUpRow)), [])),
        };

        var compared = new Comparison("dmepos-nutrition", "state");
        foreach (var row in rows)
        {
            string[] modifiers = [.. new[] { row["Mod"], row["Mod2"] }.Where(m => m.Length > 0)];
            var (nonRural, rural) = (Published(row["NR"]), Published(row["R"]));
            var what = $"{row["HCPCS"]} {string.Join(' ', modifiers)} {row["State"]}";
            compared.Add(what, nonRural, Priced(row["State"]));

            // Without a rural amount, the other applies, as in the release's other file.
            compared.Add($"{what} rural", rural ?? nonRural, Priced($"{row["State"]} rural"), counts: rural is not null);

            decimal? Priced(string place) => Sample.Price(
                new LineRequest { Id = "1", Code = row["HCPCS"], Modifiers = modifiers, DateOfService = new DateOnly(2027, 1, 15), Units = 1, Zip = zips[place] }, data).Amounts[AmountKind.FeeSchedule].Value;
        }

        compared.Check();
    }

    // A zero is no amount.
    private static decimal? Published(string amount) => decimal.Parse(amount, CultureInfo.InvariantCulture) is > 0 and var value ? value : null;
}
