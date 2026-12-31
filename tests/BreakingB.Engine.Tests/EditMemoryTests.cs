using System.Globalization;
using Xunit;

namespace BreakingB.Engine.Tests;

/// <summary>
/// What the PTP edits cost in memory (ENG-08, ADR 0036). The edits are made up, in the numbers CMS's tables have in effect
/// on 2027-01-15, counted in the licensed tier: 1,727,946 for practitioners and 1,401,233 for hospitals, over about 20,000
/// codes. Their dates and rationales repeat, as CMS's do.
/// </summary>
public sealed class EditMemoryTests
{
    private const int Codes = 20_000;

    [Theory]
    [Trait("Req", "ENG-08")]
    [Trait("Rule", "common.ptp-edits")]
    [InlineData("practitioners", 1_727_946)]
    [InlineData("hospitals", 1_401_233)]
    public void Ptp_edits_fit_in_their_memory_budget(string setting, int count)
    {
        var codes = Enumerable.Range(0, Codes).Select(i => string.Create(CultureInfo.InvariantCulture, $"TEST-{i:00000}")).ToArray();
        var rationales = Enumerable.Range(0, 12).Select(i => $"Synthetic rationale {i}").ToArray();
        var file = new SourceFile(Guid.Empty, "edit_ptp", "ptp.txt");
        var start = new DateOnly(2025, 1, 1);

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var edits = new PairEdits(
            file,
            Enumerable.Range(0, count).Select(i => (codes[i % Codes], codes[(i / Codes + i) % Codes], start.AddMonths(3 * (i % 8)), (DateOnly?)null, i % 3 == 0 ? '0' : '1', rationales[i % 12], i + 1)),
            filtered: false);
        var held = GC.GetTotalMemory(forceFullCollection: true) - before;

        TestContext.Current.TestOutputHelper?.WriteLine($"{count} PTP edits for {setting} hold {held / 1_048_576.0:0.0} MiB.");
        Assert.Equal(count, edits.Table.Count);
        Assert.InRange(held, 1, 40L * 1_048_576);
        Assert.NotNull(edits.Find(codes[5], codes[5], new DateOnly(2027, 1, 15)));
        GC.KeepAlive(edits);
    }
}
