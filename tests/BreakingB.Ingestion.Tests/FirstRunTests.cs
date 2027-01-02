using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>What an empty database loads by itself. Every file is made up.</summary>
public sealed class FirstRunTests
{
    private const string AscPage = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-payment-rates-addenda";
    private const string AscRules = "https://www.cms.gov/medicare/payment/prospective-payment-systems/ambulatory-surgical-center-asc/asc-regulations-and-notices";
    private const string OppsPage = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient-pps/quarterly-addenda-updates";
    private const string OppsRules = "https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/regulations-notices";
    private const string OpsfPage = "https://www.cms.gov/medicare/payment/prospective-payment-systems/provider-specific-data-public-use-parquet-format";
    private const string IppsRules = "https://www.cms.gov/medicare/payment/prospective-payment-systems/acute-inpatient-pps";

    [Fact]
    [Trait("Req", "ING-08")]
    [Trait("Req", "OBJ-01")]
    public async Task One_check_loads_every_public_dataset()
    {
        var datasets = Sources.Definitions.BuiltIn.Select(d => d.Dataset).Order().ToArray();
        await using var bench = await Bench.CreateAsync(datasets);

        // Every row of the anesthesia base units and the seasonal vaccines is Level I: they load only under a license (CPT-09). The laboratory
        // files, the COVID-19 vaccine administration rates, the ASC code pairs, the coding edits, the outpatient code editor's files and the hospital outpatient addenda wait for an Admin to accept the license text (ING-20,
        // ING-21), and First Coast's fee files for an Admin to accept its terms (CPT-12); the edits are listed here twice each, by two pages or as two parts. The ASC wage index, the outpatient
        // rule addenda, the hospital impact file and the inpatient wage index tables have a year on each of two rule pages.
        // The taxonomy crosswalk is not even listed until an Admin confirms the NUCC notice (ADR 0047).
        var expected = datasets.Where(d => d is not ("anesthesia-base-units" or "provider-taxonomy" or "seasonal-vaccines")).SelectMany(d =>
            d is "asc-code-pairs" or "asc-rule" or "clinical-lab" or "contractor-fees-first-coast" or "covid-vaccine-administration" or "ioce" or "ncci-add-on" or "opps" or "opps-apc" or "opps-drug-costs" ? [$"{d} held license"]
            : d.StartsWith("ncci-", StringComparison.Ordinal) || d == "opps-rule" ? [$"{d} held license", $"{d} held license"]
            // Last year's transmittal is listed and not loaded.
            : d == "lab-travel-rate" ? [$"{d} discovered", $"{d} published"]
            : d is "asc-wage-index" or "ipps-wage-index" or "opps-hospitals" or "opps-wage-index" ? [$"{d} published", $"{d} published"]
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
        bench.Cms.Page(IoceSourceTests.Page, IoceSourceTests.Links(("October 2026", "V273.R0")));
        bench.Cms.Page(IoceSourceTests.License("V273.R0"), "<h1>The terms.</h1>");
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
            (AscSourceTests.DeviceMember, AscSourceTests.Devices("G0105,,Synthetic,G2,5311,0.00%,$300.00,0.00%,$0.00")),
            (AscSourceTests.AncillaryMember, AscSourceTests.Ancillary("J1100,,Synthetic,,K2,0.01,$0.69 ,")), ("padding", new byte[100_000])));
        // The 2027 rule's page lists its ASC rates too, through CMS's license page.
        bench.Cms.Page("https://www.cms.gov/license/ama?file=/files/zip/2027-fr-asc.zip", "<h1>The terms.</h1>");
        foreach (var (rule, year) in new[] { ("cms-1834-fc", "2026"), ("cms-1850-fc", "2027") })
        {
            Link($"{AscRules}/{rule}", $"FY {year} Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, {year} Under the Revised ASC Payment System",
                $"wi{year}.zip", Files.Zip(
                    ($"{year} FR ASC Wage Index.csv", AscSourceTests.WageIndex(year[2..])),
                    ($"{year} FR ASC Wage Index County to CBSA Crosswalk- FR {year} ASC Wage Index.csv", ZipCbsaSourceTests.Crosswalk(ZipCbsaSourceTests.County(year))),
                    ("padding", new byte[10_000])));
        }

        bench.Cms.Links($"{AscRules}/cms-1850-fc",
            ("FY 2027 Pre-reclass Wage Index for Use in Calculating Payments Effective for Services Furnished Beginning January 1, 2027 Under the Revised ASC Payment System", "/files/zip/wi2027.zip"),
            ("2027 FR Addendum AA,BB, DD1, DD2, EE, and FF - Updated 11/19/2026", "/license/ama?file=/files/zip/2027-fr-asc.zip"));

        // The Census Bureau's ZCTAs by county, a plain file in a folder of them.
        bench.Cms.Page(ZipCbsaSourceTests.CensusFolder, $"""<a href="{ZipCbsaSourceTests.CensusFile}">{ZipCbsaSourceTests.CensusFile}</a>""");
        bench.Cms.Page("https://www.census.gov/about/policies/open-gov.html", ZipCbsaSourceTests.CensusTerms);
        bench.Cms.Text(ZipCbsaSourceTests.CensusFolder + ZipCbsaSourceTests.CensusFile, ZipCbsaSourceTests.Census(
            [.. Enumerable.Range(1, 20_000).Select(i => $"{i}|{ZipCbsaSourceTests.Five(i)}|ZCTA5|1|0|G6350|B5|S|1|{ZipCbsaSourceTests.Five(1001)}|Somewhere County|1|0|G4020|H1|A|1|0")]));

        // The hospital outpatient addenda, each quarter's on its own page, through CMS's license page.
        bench.Cms.Links(OppsPage, ("October 2026 - Updated 10/15/2026", $"{OppsPage}/october-2026-addendum-b"), ("October 2026 - Updated 10/15/2026", $"{OppsPage}/october-2026-addendum"));
        bench.Cms.Links($"{OppsPage}/october-2026-addendum-b", ("Addendum B - Updated 10/15/2026", "/apps/ama/license.asp?file=/files/zip/october-2026-opps-addendum-b.zip"));
        bench.Cms.Links($"{OppsPage}/october-2026-addendum", ("Addendum A - Updated 10/15/2026", "/apps/ama/license.asp?file=/files/zip/october-2026-opps-addendum-a.zip"));
        foreach (var file in new[] { "october-2026-opps-addendum-b", "october-2026-opps-addendum-a" })
        {
            bench.Cms.Page($"https://www.cms.gov/apps/ama/license.asp?file=/files/zip/{file}.zip", "<h1>The terms.</h1>");
        }

        foreach (var (rule, year, kind) in new[] { ("cms-1834-fc", "2026", "NFRM"), ("cms-1850-fc", "2027", "FR") })
        {
            var addenda = $"/files/zip/{year}-opps-addenda.zip";
            bench.Cms.Page($"https://www.cms.gov/license/ama?file={addenda}", "<h1>The terms.</h1>");
            bench.Cms.File($"/files/zip/{year}-impacts.zip", Files.Zip(
                ($"{year} {kind} OPPS Hospital Impact File.csv", OppsSourceTests.Impact(year == "2027" ? "Cost of Living Adjustment," : "", $"990001,Synthetic Medical Center,99,1,0,{(year == "2027" ? "1," : "")}1.0,1,RURAL,ESC,1%,0.2,$1.00,$1.00,$1.00,1,NONE,3,N,1")),
                ("padding", new byte[100_000])));
            bench.Cms.Links($"{OppsRules}/{rule}", ($"{year} {kind} OPPS Addenda", $"/license/ama?file={addenda}"), ($"{year} {kind} OPPS Facility Specific Impacts", $"/files/zip/{year}-impacts.zip"),
                // The drug cost statistics are read from 2027, and wait for the license too.
                ($"{year} {kind} OPPS Cost Statistics Files", $"/license/ama?file=/files/zip/{year}-costs.zip"));
            bench.Cms.Page($"https://www.cms.gov/license/ama?file=/files/zip/{year}-costs.zip", "<h1>The terms.</h1>");

            // The year's wage index lists, on its policy files page (ADR 0090).
            Link($"https://www.cms.gov/medicare/payment/prospective-payment-systems/hospital-outpatient/annual-policy-files/{(year == "2026" ? "2026-1" : year)}", $"{year} FR OPPS Supplemental Wage Index and Transitional Wage Index File", $"{year}-wage-lists.zip", Files.Zip(
                ("508-Version-Supplemental Wage Index.csv", System.Text.Encoding.UTF8.GetBytes($"Provider,Supplemental Wage Index Flag,Supplemental Wage Index (CY {int.Parse(year, System.Globalization.CultureInfo.InvariantCulture) - 1} wage used in CY {year} wage index calculation),\n990001,1,1.0,\n")),
                ("508-Version-Transitional Exception WI.csv", System.Text.Encoding.UTF8.GetBytes($"Provider,Supplemental Wage Index Flag,Supplemental Wage Index (CY {int.Parse(year, System.Globalization.CultureInfo.InvariantCulture) - 1} wage used in CY {year} wage index calculation),Special Payment Indicator,Special Wage Index,\n990002,1,1.0,1,0.9,\n")),
                ("padding", new byte[100_000])));
        }

        Link(OpsfPage, "PSF Parquet (July 2026)", "psf-parquet-july-2026.zip", Files.Zip(
            ("2026Q3/" + OppsSourceTests.ProviderMember, await OppsSourceTests.Parquet(new OppsSourceTests.ProviderRecord { providerCcn = "990001", effectiveDate = new DateTime(2025, 10, 1) })),
            ("padding", new byte[1_000_000])));

        // The inpatient wage index tables, each fiscal year's on its rule page (PS-06).
        foreach (var (year, rule) in new[] { ("2026", "1833"), ("2027", "1849") })
        {
            Link($"{IppsRules}/fy-{year}-ipps-final-rule-home-page", $"FY {year} Tables 2, 3 and 4A and 4B (Wage Index Tables)(Final Rule) (ZIP)", $"fy{year}-ipps-fr-tables-2-3-4a-4b.zip", Files.Zip(
                ($"CMS-{rule}-F Tables 3.txt", IppsSourceTests.Table3($"FY {year}")), ($"CMS-{rule}-F Tables 4a.txt", IppsSourceTests.Table4A($"FY {year}")), ("padding", new byte[100_000])));
        }

        // CMS's taxonomy crosswalk and hospital enrollments, listed in data.cms.gov's catalog; the taxonomy codes are made
        // up (EDI-01), and so are the hospitals (PS-06).
        bench.Cms.Json(ProviderTaxonomySourceTests.Catalog, ProviderTaxonomySourceTests.CatalogOf(
            ProviderTaxonomySourceTests.Entry("Medicare Provider and Supplier Taxonomy Crosswalk : 2026-08-01", "2026-08-24", ProviderTaxonomySourceTests.Csv("2026-08/a/Crosswalk_August_2026.csv")),
            ProviderTaxonomySourceTests.Entry("Hospital Enrollments : 2026-11-01", "2026-11-12", ProviderTaxonomySourceTests.Csv("2026-11/b/Hospital_Enrollments_2026.11.12.csv")),
            ProviderTaxonomySourceTests.Entry(ServiceGroupSourceTests.Title, "2026-09-28", ProviderTaxonomySourceTests.Csv(ServiceGroupSourceTests.Path))));
        bench.Cms.Csv("https://data.cms.gov/sites/default/files/" + ServiceGroupSourceTests.Path, ServiceGroupSourceTests.Taxonomy());
        bench.Cms.Csv("https://data.cms.gov/sites/default/files/2026-08/a/Crosswalk_August_2026.csv", System.Text.Encoding.UTF8.GetBytes(
            ProviderTaxonomySourceTests.Header + "\r\n" + string.Concat(Enumerable.Range(1, 400).Select(i => $"50,Nurse Practitioner,SYN-NP-{i},Synthetic\r\n"))));
        bench.Cms.Csv("https://data.cms.gov/sites/default/files/2026-11/b/Hospital_Enrollments_2026.11.12.csv", IppsSourceTests.Enrollments(
            [.. Enumerable.Range(1, 2_000).Select(i => IppsSourceTests.Enrollment($"O2000000000{i:D4}", $"99{i:D4}", $"SYNTHETIC HOSPITAL {i}", ""))]));

        // A year's vaccine administration rates; the COVID-19 ones wait for the license.
        bench.Cms.File("/files/zip/vaccines.zip", VaccineAdministrationTests.Rates("CONTR,XX,01,SOMEWHERE,0.950,$28.50 ,$28.50 ,$28.50 ,$38.00 ,,\n"));
        bench.Cms.Links(VaccineAdministrationTests.Page, (VaccineAdministrationTests.Link, "/files/zip/vaccines.zip"), (VaccineAdministrationTests.CovidLink, "/files/zip/covid.zip"));
        bench.Cms.Page(VaccineAdministrationTests.License, "<h1>The terms.</h1>");
        bench.Cms.Links(AscCodePairTests.Page, ("January 2026 ASC Code Pairs", " " + AscCodePairTests.License("january")));
        bench.Cms.Page(AscCodePairTests.License("january"), "<h1>The terms.</h1>");

        // The amounts read from a document of their own (ADR 0078).
        YearlyValueSourceTests.ServeTerms(bench.Cms);
        bench.Cms.Json(YearlyValueSourceTests.Deductible.LandingPages[0], YearlyValueSourceTests.Search((2027, "2026-23601", "2026-11-19")));
        bench.Cms.Whole(YearlyValueSourceTests.Text("2026-23601", "2026-11-19"), YearlyValueSourceTests.Notice(2027, "292.00"));
        bench.Cms.Page(YearlyValueSourceTests.Transmittals + "2025-transmittals", YearlyValueSourceTests.Table(YearlyValueSourceTests.Row("R13037CP", "2025-01-10", YearlyValueSourceTests.Subject, "2025-01-06")));
        bench.Cms.Page(YearlyValueSourceTests.Transmittals + "2026-transmittals", YearlyValueSourceTests.Table(YearlyValueSourceTests.Row("R13576CP", "2026-01-08", YearlyValueSourceTests.Subject, "2026-01-05")));
        bench.Cms.Links(YearlyValueSourceTests.Transmittals + "2026-transmittals/r13576cp", ("R13576CP", "/files/document/r13576cp.pdf"));
        bench.Cms.Pdf("/files/document/r13576cp.pdf", YearlyValueSourceTests.Transmittal(2026, "0.725", "0.52", "1.25"));

        bench.Cms.Links(CodingEditSourceTests.AddOnPage, ("Add-On Code Edits for Medicare effective 01012027 (ZIP)", "/files/zip/medicare-ncci-q1-add-code-edits-120126.zip"));

        await bench.CheckAsync();
        Assert.Equal(expected, await bench.ListAsync<string>("SELECT concat_ws(' ', dataset_id, status, held_reason) FROM release.release ORDER BY dataset_id, status, held_reason"));

        void Link(string page, string text, string file, byte[] content)
        {
            bench.Cms.File($"/files/zip/{file}", content);
            bench.Cms.Links(page, (text, $"/files/zip/{file}"));
        }
    }
}
