using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>What an empty database loads by itself. Every file is made up.</summary>
public sealed class FirstRunTests
{
    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "OBJ-01")]
    public async Task One_check_loads_every_public_dataset()
    {
        var datasets = Sources.Definitions.BuiltIn.Select(d => d.Dataset).Order().ToArray();
        await using var bench = await Bench.CreateAsync(datasets);

        // Every row of the anesthesia base units is Level I: they load only under a license (CPT-09).
        var loaded = datasets.Where(d => d != "anesthesia-base-units");
        Link(FakeCms.AmbulancePage, "CY 2027 File (ZIP)", "ambulance.zip", Files.Release(Files.AmbulanceMember, Files.Ambulance()));
        Link(FakeCms.DrugPage, "October 2026 Medicare Part B Payment Limit Files", "drugs.zip", Files.DrugRelease(Files.Drugs("J0001,d,1 MG,10.5,20\n")));
        Link(FakeCms.ZipPage, LocationTests.ZipLink, "zip.zip", Files.Zips(1_000_000, Files.ZipRow(), Files.ZipRow().Replace("ZIPCDCONTR01", "ZIPCECONTR02", StringComparison.Ordinal)));
        Link(HcpcsTests.Page, "January 2027 Alpha-Numeric HCPCS File (ZIP)", "hcpcs.zip", HcpcsTests.Release(HcpcsTests.Typical));
        Link($"{LocationTests.EquipmentPage}/dme26-d", "DME26-D", "dme26-d.zip", LocationTests.Equipment());
        bench.Cms.Links(LocationTests.EquipmentPage, ("DME26-D", "/medicare/payment/fee-schedules/dmepos/dmepos-fee-schedule/dme26-d"));
        bench.Cms.File("/files/zip/p.zip", LocationTests.Shortage("FullyPriCare_HPSA20251105_DwPW.xlsx", "ZIPPC"));
        bench.Cms.File("/files/zip/m.zip", LocationTests.Shortage("FullyMentalHealth_HPSA_2026.xlsx", "ZIPMH"));
        bench.Cms.Links(LocationTests.ShortagePage, ("2026 Primary Care HPSA (ZIP)", "/files/zip/p.zip"), ("2026 Mental Health HPSA (ZIP)", "/files/zip/m.zip"));
        Link(PhysicianLoadTests.Page + "/rvu27a", "RVU27A - Updated 11/24/2026 (ZIP)", "rvu27a.zip", PhysicianSourceTests.Rvu(PhysicianSourceTests.Member2027, PhysicianSourceTests.Rate2027("G0130")));
        bench.Cms.Links(PhysicianLoadTests.Page, ("RVU27A", "/medicare/payment/fee-schedules/physician/pfs-relative-value-files/rvu27a"));
        Link(PhysicianLoadTests.AnesthesiaPage, "2027 Anesthesia Conversion Factors", "anesthesia.zip", PhysicianLoadTests.AnesthesiaRelease());

        await bench.CheckAsync();
        Assert.Equal(loaded.Select(d => $"{d} published"), await bench.ListAsync<string>("SELECT dataset_id || ' ' || status FROM release.release ORDER BY dataset_id"));

        void Link(string page, string text, string file, byte[] content)
        {
            bench.Cms.File($"/files/zip/{file}", content);
            bench.Cms.Links(page, (text, $"/files/zip/{file}"));
        }
    }
}
