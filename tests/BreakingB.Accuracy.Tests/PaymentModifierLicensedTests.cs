using BreakingB.Admin;
using BreakingB.Engine;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Tests;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Local tier (TST-04): the payment modifiers read from the Medicare Claims Processing Manual, chapters 4 (Rev. 13978,
/// issued 2026-09-29, served 2026-12-17), 12 (Rev. 13753, issued 2026-05-07) and 23 (Rev. 13701, issued 2026-06-16), as
/// https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf, clm104c12.pdf and clm104c23.pdf
/// served them (chapters 12 and 23 on 2026-12-12), and Transmittal R14071OTN (change request 14517, 2026-12-07) as
/// https://www.cms.gov/files/document/r14071otn.pdf served it on 2026-12-16 (ADR 0021). The chapters quote CPT modifiers, so the copies live in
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
        ["repeat-by-other-practitioner"] = 1,
        ["repeat-by-same-practitioner"] = 1,
        ["return-to-operating-room"] = 1,
        ["same-day-visit-codes"] = 9,
        ["same-day-visit-modifier"] = 1,
        ["separate-payment"] = 6,
        ["surgical-care-only"] = 1,
        ["team-surgeons"] = 1,
        ["terminated-after-anesthesia"] = 1,
        ["terminated-before-anesthesia"] = 1,
        ["unusual-services"] = 1,
    };

    [Theory]
    [Trait("Req", "TST-04")]
    [Trait("Req", "CPT-07")]
    [InlineData("claims-manual-04", "clm104c04.pdf", true)]
    [InlineData("claims-manual-12", "clm104c12.pdf", true)]
    [InlineData("claims-manual-23", "clm104c23.pdf", true)]
    [InlineData("transmittal-14517", "r14071otn.pdf", false)]
    public void Every_role_is_read_from_its_section(string document, string file, bool sections)
    {
        var path = Path.Combine(Folder, file);
        LicensedFiles.Require(path);

        var chunks = Chunk.Split(DocumentText.Read(File.ReadAllBytes(path), file), sections);
        var readings = PaymentModifierReader.Read(document, chunks);
        Assert.Equal(PaymentModifiers.Roles.Where(r => r.Document == document).Select(r => r.Role), readings.Select(r => r.Role));

        // Each role finds its modifiers or codes, Level I ones among them, in the words of its section.
        var missing = readings.Where(r => r.Modifiers.Count == 0).Select(r => r.Role).ToList();
        Assert.True(missing.Count == 0, $"Not found: {string.Join(", ", missing)}.");
        Assert.All(readings, r => Assert.Contains(r.Modifiers, PaymentModifiers.Roles.Single(x => x.Role == r.Role).Codes ? CodeShape.IsLevelOne : CodeShape.IsLevelOneModifier));
        Assert.All(readings, r => Assert.Equal(Counts[r.Role], r.Modifiers.Count));
    }
}
