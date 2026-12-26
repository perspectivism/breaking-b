using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Engine;
using BreakingB.Ingestion.Documents;
using BreakingB.Ingestion.Reading;
using BreakingB.Ingestion.Tests;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>
/// Local tier (TST-04): the payment modifiers read from the Medicare Claims Processing Manual, chapters 4 (Rev. 13978,
/// issued 2026-09-29, served 2026-12-17), 12 (Rev. 13753, issued 2026-05-07) and 23 (Rev. 13701, issued 2026-06-16), as
/// https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c04.pdf, clm104c12.pdf and clm104c23.pdf
/// served them (chapters 12 and 23 on 2026-12-12), and Transmittal R14071OTN (change request 14517, 2026-12-07) as
/// https://www.cms.gov/files/document/r14071otn.pdf served it on 2026-12-16 (ADR 0021), Transmittal R13910OTN (change request 14464, 2026-08-14) as
/// https://www.cms.gov/files/document/r13910otn.pdf served it on 2026-12-18, and seven pages of CMS's preventive services guide (MLN006559, the addresses in
/// data/documents/documents.yaml), as served on 2026-12-18 (ADR 0052), booklet MLN1783722 (April 2026) and Transmittal R13753CP (change request 14447, 2026-05-07) at the addresses there, as served on 2026-12-26. The chapters quote CPT modifiers and the pages list CPT codes, so the copies live in
/// data/licensed/manuals/ and this is skipped where they are not, as in CI. It reports roles and counts, never a
/// modifier: an Admin confirms what is read.
/// </summary>
public sealed class PaymentModifierLicensedTests
{
    private static readonly string Folder = Path.Combine(Repository.Root, "data", "licensed", "manuals");

    // How many modifiers each role's words name in these revisions.
    private static readonly Dictionary<string, int> Counts = new()
    {
        ["anesthesia-without-time"] = 1,
        ["assistant-at-surgery"] = 4,
        ["bilateral"] = 1,
        ["co-surgeons"] = 1,
        ["distinct-service"] = 1,
        ["edit-associated"] = 8,
        ["multiple-procedures"] = 1,
        ["no-adjustment"] = 5,
        ["postoperative-only"] = 1,
        ["preoperative-only"] = 1,
        ["preventive-aortic-aneurysm"] = 1,
        ["preventive-bone-mass"] = 5,
        ["preventive-bone-strength"] = 5,
        ["preventive-colorectal"] = 7,
        ["preventive-lung-cancer"] = 1,
        ["preventive-mammography"] = 2,
        ["preventive-nutrition-therapy"] = 3,
        ["preventive-tobacco"] = 2,
        ["reduced-services"] = 1,
        ["repeat-by-other-practitioner"] = 1,
        ["repeat-by-same-practitioner"] = 1,
        ["return-to-operating-room"] = 1,
        ["same-day-visit-codes"] = 9,
        ["same-day-visit-modifier"] = 1,
        ["screening-support"] = 2,
        ["separate-payment"] = 6,
        ["surgical-care-only"] = 1,
        ["team-surgeons"] = 1,
        ["terminated-after-anesthesia"] = 1,
        ["terminated-before-anesthesia"] = 1,
        ["unusual-services"] = 1,
        ["visit-complexity-codes"] = 17,
        ["visit-complexity-services"] = 80,
    };

    [Theory]
    [Trait("Req", "TST-04")]
    [Trait("Req", "CPT-07")]
    [InlineData("claims-manual-04", "clm104c04.pdf", true)]
    [InlineData("claims-manual-12", "clm104c12.pdf", true)]
    [InlineData("claims-manual-23", "clm104c23.pdf", true)]
    [InlineData("mln-1783722", "mln1783722.pdf", false)]
    [InlineData("transmittal-12656", "r11772otn.pdf", false)]
    [InlineData("transmittal-14447", "r13753cp.pdf", false)]
    [InlineData("transmittal-14464", "r13910otn.pdf", false)]
    [InlineData("transmittal-14517", "r14071otn.pdf", false)]
    [InlineData("preventive-aortic-aneurysm", "preventive-ULTRASOUND.html", false)]
    [InlineData("preventive-bone-mass", "preventive-BONE_MASS.html", false)]
    [InlineData("preventive-colorectal", "preventive-COLO_CAN.html", false)]
    [InlineData("preventive-lung-cancer", "preventive-LUNG_CAN.html", false)]
    [InlineData("preventive-mammography", "preventive-MAMMO.html", false)]
    [InlineData("preventive-nutrition-therapy", "preventive-MNT.html", false)]
    [InlineData("preventive-tobacco", "preventive-TOBACCO.html", false)]
    public void Every_role_is_read_from_its_section(string document, string file, bool sections)
    {
        var readings = Read(document, file, sections);
        Assert.Equal(PaymentModifiers.Roles.Where(r => r.Document == document).Select(r => r.Role), readings.Select(r => r.Role));

        // Each role finds its modifiers or codes, Level I ones among them, in the words of its section.
        var missing = readings.Where(r => r.Modifiers.Count == 0).Select(r => r.Role).ToList();
        Assert.True(missing.Count == 0, $"Not found: {string.Join(", ", missing)}.");
        Assert.All(readings, r => Assert.Contains(r.Modifiers, PaymentModifiers.Roles.Single(x => x.Role == r.Role).Codes ? CodeShape.IsLevelOne : CodeShape.IsLevelOneModifier));
        Assert.All(readings, r => Assert.Equal(Counts[r.Role], r.Modifiers.Count));
    }

    /// <summary>
    /// The two lists read from booklet MLN1783722 hold every CPT modifier that CMS's outpatient code editor (version 27.3)
    /// marks as an NCCI modifier, and no other: an independent CMS source. Reports counts, never a modifier.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ENG-10")]
    [Trait("Rule", "common.ptp-edits")]
    public void The_edit_modifiers_are_those_the_outpatient_code_editor_marks()
    {
        var editor = Path.Combine(LicensedFiles.Folder, "i-oce-quarterly-data-files-v273-r0.zip");
        LicensedFiles.Require(editor);
        var read = Read("mln-1783722", "mln1783722.pdf", sections: false).SelectMany(r => r.Modifiers).ToHashSet();
        var rows = Records(editor, "Data_Modifier.txt").ToList();
        int Column(string name) => Array.IndexOf(rows[0], name);
        var (modifier, high, edits) = (Column("MODIFIER"), Column("HI_VERSION"), Column("NCCI"));
        var current = rows.Skip(1).Max(r => int.Parse(r[high], CultureInfo.InvariantCulture));
        var marked = rows.Skip(1).Where(r => r[edits] == "1" && int.Parse(r[high], CultureInfo.InvariantCulture) == current && CodeShape.IsLevelOneModifier(r[modifier])).Select(r => r[modifier]).ToHashSet();
        Assert.Equal((9, 0, 0), (marked.Count, marked.Except(read).Count(), read.Except(marked).Count()));
    }

    /// <summary>
    /// The built-in and the read lists of preventive services hold every code the physician fee schedule pays that CMS's
    /// outpatient code editor (version 27.3) marks as free of the deductible and coinsurance, an independent CMS source.
    /// Reports counts, never a code.
    /// </summary>
    [Fact]
    [Trait("Req", "TST-04")]
    [Trait("Req", "ADJ-06")]
    [Trait("Rule", "common.preventive-services")]
    public void The_lists_hold_every_paid_code_the_outpatient_code_editor_marks_as_free()
    {
        var (editor, relative) = (Path.Combine(LicensedFiles.Folder, "i-oce-quarterly-data-files-v273-r0.zip"), Path.Combine(LicensedFiles.Folder, "rvu26d-updated-08-26-2026.zip"));
        var documents = PaymentModifiers.Roles.Where(r => r.Role.StartsWith("preventive-", StringComparison.Ordinal)).Select(r => DocumentList.BuiltIn.Documents.Single(d => d.Id == r.Document))
            .ToDictionary(d => d.Id, d => (d.Part is null ? string.Empty : "preventive-") + d.Url!.Split('/')[^1]);
        LicensedFiles.Require([editor, relative, .. documents.Values.Select(f => Path.Combine(Folder, f))]);

        using var rules = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository.Root, "data", "rules", "preventive.json")));
        var listed = rules.RootElement.GetProperty("services").EnumerateArray().SelectMany(s => s.GetProperty("codes").EnumerateArray()).Select(c => c.GetString()!)
            .Concat(documents.SelectMany(d => Read(d.Key, d.Value, sections: false).Single().Modifiers)).ToHashSet();

        // The fee schedule's statuses of codes without a modifier: A, R and T have relative values, C a contractor's price.
        var paid = Records(relative, "PPRRVU2026_Oct_nonQPP.csv").Where(r => r.Length > 3 && r[0].Length == 5 && r[1].Length == 0 && r[3] is "A" or "C" or "R" or "T").ToDictionary(r => r[0], r => r[3]);
        var rows = Records(editor, "Data_HCPCS.txt").ToList();
        int Column(string name) => Array.IndexOf(rows[0], name);
        var (low, high, free) = (Column("LO_VERSION"), Column("HI_VERSION"), Column("DEDUCTIBLE_COINS_NA"));
        var current = rows.Skip(1).Max(r => int.Parse(r[low], CultureInfo.InvariantCulture));
        var marked = rows.Skip(1).Where(r => r[free] == "1" && int.Parse(r[low], CultureInfo.InvariantCulture) <= current && int.Parse(r[high], CultureInfo.InvariantCulture) >= current)
            .Select(r => r[0]).Where(paid.ContainsKey).ToHashSet();
        Assert.Equal(30, marked.Count);

        Assert.Empty(marked.Except(listed).Select(c => paid[c]));
    }

    internal static IReadOnlyList<PaymentModifierReading> Read(string document, string file, bool sections)
    {
        var path = Path.Combine(Folder, file);
        LicensedFiles.Require(path);
        var content = File.ReadAllBytes(path);
        var lines = DocumentList.BuiltIn.Documents.Single(d => d.Id == document).Part is { } part ? DocumentText.Page(content, part, file) : DocumentText.Read(content, file);
        return PaymentModifierReader.Read(document, Chunk.Split(lines, sections));
    }

    private static IEnumerable<string[]> Records(string path, string member)
    {
        using var archive = ZipFile.OpenRead(path);
        using var reader = new StreamReader(archive.Entries.Single(e => e.Name == member).Open(), Encoding.Latin1);
        foreach (var record in Csv.Read(reader))
        {
            yield return record;
        }
    }
}
