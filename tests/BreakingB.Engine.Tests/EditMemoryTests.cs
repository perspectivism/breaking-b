using System.Globalization;
using Xunit;

namespace BreakingB.Engine.Tests;

/// <summary>
/// What the PTP edits cost in memory (ENG-08, ADR 0036). The edits are made up, in the numbers CMS's practitioner table
/// has in effect on 2027-01-01: 1,727,946 edits over about 20,000 codes.
/// </summary>
public sealed class EditMemoryTests
{
    private const int Edits = 1_727_946;
    private const int Codes = 20_000;

    [Fact]
    [Trait("Req", "ENG-08")]
    [Trait("Rule", "common.ptp-edits")]
    public void Practitioner_ptp_edits_fit_in_their_memory_budget()
    {
        var codes = Enumerable.Range(0, Codes).Select(i => string.Create(CultureInfo.InvariantCulture, $"TEST-{i:00000}")).ToArray();
        var rationales = Enumerable.Range(0, 12).Select(i => $"Synthetic rationale {i}").ToArray();
        var file = new SourceFile(Guid.Empty, "edit_ptp", "ptp.txt");
        var start = new DateOnly(2025, 1, 1);

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var edits = new PairEdits(
            file,
            Enumerable.Range(0, Edits).Select(i => (codes[i % Codes], codes[(i / Codes + i) % Codes], start, (DateOnly?)null, i % 3 == 0 ? '0' : '1', rationales[i % 12], i + 1)),
            filtered: false);
        var held = GC.GetTotalMemory(forceFullCollection: true) - before;

        TestContext.Current.TestOutputHelper?.WriteLine($"{Edits} PTP edits hold {held / 1_048_576.0:0.0} MiB.");
        Assert.Equal(Edits, edits.Count);
        Assert.InRange(held, 1, 100L * 1_048_576);
        Assert.NotNull(edits.Find(codes[5], codes[5], new DateOnly(2027, 1, 5)));
        GC.KeepAlive(edits);
    }
}
