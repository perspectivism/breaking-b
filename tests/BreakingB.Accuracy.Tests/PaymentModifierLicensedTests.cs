using BreakingB.Admin;
using BreakingB.Engine;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Tests;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Local tier (TST-04): the payment modifiers read from the Medicare Claims Processing Manual, chapters 12 (Rev. 13753,
/// issued 2026-05-07) and 23 (Rev. 13701, issued 2026-06-16), as
/// https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c12.pdf and clm104c23.pdf served them
/// on 2026-12-12 (ADR 0021). The chapters quote CPT modifiers, so the copies live in
/// data/licensed/manuals/ and this is skipped where they are not, as in CI. It reports roles and counts, never a
/// modifier: an Admin confirms what is read.
/// </summary>
public sealed class PaymentModifierLicensedTests
{
    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed", "manuals");

    // How many modifiers each role's words name in these revisions.
    private static readonly Dictionary<string, int> Counts = new()
    {
        ["assistant-at-surgery"] = 4,
        ["bilateral"] = 1,
        ["co-surgeons"] = 1,
        ["multiple-procedures"] = 1,
        ["no-adjustment"] = 5,
        ["postoperative-only"] = 1,
        ["preoperative-only"] = 1,
        ["reduced-services"] = 1,
        ["return-to-operating-room"] = 1,
        ["separate-payment"] = 6,
        ["surgical-care-only"] = 1,
        ["team-surgeons"] = 1,
        ["unusual-services"] = 1,
    };

    [Theory]
    [Trait("Req", "TST-04")]
    [Trait("Req", "CPT-07")]
    [InlineData("claims-manual-12", "clm104c12.pdf")]
    [InlineData("claims-manual-23", "clm104c23.pdf")]
    public void Every_role_is_read_from_its_section(string document, string file)
    {
        var path = Path.Combine(Folder, file);
        Assert.SkipUnless(File.Exists(path), "The manual is not in data/licensed/manuals/.");

        var chunks = Chunk.Split(DocumentText.Read(File.ReadAllBytes(path), file), sections: true);
        var readings = PaymentModifierReader.Read(document, chunks);
        Assert.Equal(PaymentModifiers.Roles.Where(r => r.Document == document).Select(r => r.Role), readings.Select(r => r.Role));

        // Each role finds its modifiers, Level I ones among them, in the words of its section.
        var missing = readings.Where(r => r.Modifiers.Count == 0).Select(r => r.Role).ToList();
        Assert.True(missing.Count == 0, $"Not found: {string.Join(", ", missing)}.");
        Assert.All(readings, r => Assert.Contains(r.Modifiers, CodeShape.IsLevelOneModifier));
        Assert.All(readings, r => Assert.Equal(Counts[r.Role], r.Modifiers.Count));
    }
}
