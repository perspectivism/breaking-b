using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>What an empty database loads by itself. Every file is made up.</summary>
public sealed class FirstRunTests
{
    private const string AscPage = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda";
    private const string AscRules = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices";

    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "OBJ-01")]
    public async Task One_check_loads_every_public_dataset()
    {
        var datasets = Sources.Definitions.BuiltIn.Select(d => d.Dataset).Order().ToArray();
        await using var bench = await Bench.CreateAsync(datasets);

        // Every row of the anesthesia base units is Level I: they load only under a license (CPT-09). The laboratory
        // files and the coding edits wait for an Admin to accept the license text (ING-20, ING-21); the edits are listed
        // here twice each, by two pages or as two parts. The ASC wage index has a year on each of two rule pages.
        var expected = datasets.Where(d => d != "anesthesia-base-units").SelectMany(d =>
            d == "clinical-lab" || d == "ncci-add-on" ? [$"{d} held license"]
            : d.StartsWith("ncci-", StringComparison.Ordinal) ? [$"{d} held license", $"{d} held license"]
            : d == "asc-wage-index" ? [$"{d} published", $"{d} published"]
            : new[] { $"{d} published" });
        Link(FakeCms.AmbulancePage, "CY 2027 File (ZIP)", "ambulance.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance()));
        Link(FakeCms.DrugPage, "October 2026 Medicare Part B Payment Limit Files", "drugs.zip", Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20\n")));
        Link(FakeCms.ZipPage, LocationTests.ZipLink, "zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal),
            // First Coast's locality 04, which its fees name.
            Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCF0910204", StringComparison.Ordinal)));
        Link(HcpcsTests.Page, "January 2027 Alpha-Numeric HCPCS File (ZIP)", "hcpcs.zip", HcpcsTests.Release(HcpcsTests.Typical));
        Link($"{LocationTests.EquipmentPage}/dme26-d", "DME26-D", "dme26-d.zip", LocationTests.Equipment());
        bench.Cms.Links(LocationTests.EquipmentPage, ("DME26-D", "/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d"));
        bench.Cms.File("/files/zip/p.zip", LocationTests.Shortage("FullyPriCare_HPSA20251105_DwPW.xlsx", "ZIPPC"));
        bench.Cms.File("/files/zip/m.zip", LocationTests.Shortage("FullyMentalHealth_HPSA_2026.xlsx", "ZIPMH"));
        bench.Cms.Links(LocationTests.ShortagePage, ("2026 Primary Care HPSA (ZIP)", "/files/zip/p.zip"), ("2026 Mental Health HPSA (ZIP)", "/files/zip/m.zip"));
        Link(PhysicianLoadTests.Page + "/rvu27a", "RVU27A - Updated 11/24/2026 (ZIP)", "rvu27a.zip", PhysicianSourceTests.Rvu(PhysicianSourceTests.Member2027, PhysicianSourceTests.Rate2027("G0130")));
        bench.Cms.Links(PhysicianLoadTests.Page, ("RVU27A", "/medicare/payment/fee-schedules/physician/pfs-relative-value-files/rvu27a"));
        bench.Cms.Links(FakeCms.LabPage, ("26CLABQ4", "/medicare/payment/fee-schedules/clinical-laboratory-fee-schedule-clfs/files/26clabq4"));
        bench.Cms.Links($"{FakeCms.LabPage}/26clabq4", ("26CLABQ4", "/apps/ama/license.asp?file=/files/zip/26clabq4.zip"));
        bench.Cms.Page("https://www.cms.gov/apps/ama/license.asp?file=/files/zip/26clabq4.zip", "<h1>The terms.</h1>");
        Link(PhysicianLoadTests.AnesthesiaPage, "2027 Anesthesia Conversion Factors", "anesthesia.zip", PhysicianLoadTests.AnesthesiaRelease());
        bench.Cms.Page(CodingEditSourceTests.MuePage, CodingEditSourceTests.MueLinks());
        bench.Cms.Page(CodingEditSourceTests.MueArchive, CodingEditSourceTests.MueArchiveLinks);
        bench.Cms.Page(CodingEditSourceTests.PtpPage, string.Concat(Enumerable.Range(1, 2).SelectMany(p =>
            new[] { CodingEditSourceTests.PtpLink("Practitioner", "ccipra", "v330r0", p), CodingEditSourceTests.PtpLink("Hospital", "ccioph", "v330r0", p) })));
        bench.Cms.Page(ContractorSourceTests.Page, """<p>Loc 04 <a href="/data/fees/2026/mpfsdb-fl04-c-2026.zip">Download</a></p>""");
        bench.Cms.Page(ContractorSourceTests.Terms, ContractorSourceTests.TermsText);
        bench.Cms.File("https://medicare.fcso.com/data/fees/2026/mpfsdb-fl04-c-2026.zip", Files.Zip(
            (ContractorSourceTests.Member, ContractorSourceTests.Text(ContractorSourceTests.Row("", "G0480", "", "12.34"))), ("padding", new byte[100_000])));
        Link(AscPage, "October 2026 ASC Approved HCPCS Code and Payment Rates", "asc.zip", Files.Zip(
            (AscSourceTests.SurgicalMember, AscSourceTests.Surgical("G0105,**,Synthetic,Y,G2,1,$100.00")),
            (AscSourceTests.AncillaryMember, AscSourceTests.Ancillary("J1100,,Synthetic,,K2,0.01,$0.69 ,")), ("padding", new byte[100_000])));
        foreach (var (rule, year) in new[] { ("cms-1834-fc", "2026"), ("cms-1850-fc", "2027") })
        {
            Link($"{AscRules}/{rule}", $"FY {year} Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, {year} Under the Revised ASC Payment System",
                $"wi{year}.zip", Files.Zip(($"{year} FR ASC Wage Index.csv", AscSourceTests.WageIndex(year[2..])), ("padding", new byte[10_000])));
        }

        bench.Cms.Links(CodingEditSourceTests.AddOnPage, ("Add-On Code Edits for Medicare effective 01012027 (ZIP)", "/files/zip/medicare-ncci-q1-add-code-edits-120126.zip"));

        await bench.CheckAsync();
        Assert.Equal(expected, await bench.ListAsync<string>("SELECT concat_ws(' ', dataset_id, status, held_reason) FROM release.release ORDER BY dataset_id"));

        void Link(string page, string text, string file, byte[] content)
        {
            bench.Cms.File($"/files/zip/{file}", content);
            bench.Cms.Links(page, (text, $"/files/zip/{file}"));
        }
    }
}
