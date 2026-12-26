using BreakingB.Admin;
using BreakingB.Ingestion.Documents;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>
/// Reading the payment modifiers from CMS's manuals (ADR 0021), on synthetic text in the manuals' forms with modifiers in
/// letter-first shapes, labeled synthetic. The real chapters are read in the local tier.
/// </summary>
public sealed class PaymentModifierReaderTests
{
    [Fact]
    [Trait("Req", "DOC-01")]
    public void The_reader_has_words_for_every_role_and_no_other() =>
        Assert.Equal(PaymentModifiers.Roles.Select(r => r.Role).Order(StringComparer.Ordinal), PaymentModifierReader.Roles.Order(StringComparer.Ordinal));

    [Fact]
    [Trait("Req", "DOC-01")]
    public void Field_names_in_the_record_layout_give_their_modifiers_across_a_page_and_its_table_header()
    {
        // Synthetic: chapter 23's record layout, with its length and position columns, and a name split by a page break.
        Chunk[] chunks =
        [
            new("50.6", "Record layout", null, 3, 3, "Preoperative Percentage (Modifier QA) 6 Pic 9v9(5) 10-15\nThis field gives the share."),
            new("50.6", "Record layout", null, 4, 4, "Assistant at Surgery (Modifiers AS, QB, 1 Pic (x)1 37\n"),
            new("50.6", "Record layout", null, 5, 5, "FIELD NAME & DESCRIPTION LENGTH &\nPIC\nPosition\nQC and QD)\nThis field provides an indicator.\nTeam Surgeons (Modifier QE) 1 Pic (x)1 39"),
            new("30.2", "Elsewhere", null, 2, 2, "Co-Surgeons (Modifier QF)"),
        ];

        var read = PaymentModifierReader.Read("claims-manual-23", chunks).ToDictionary(r => r.Role);
        Assert.Equal(["QA"], read["preoperative-only"].Modifiers);
        Assert.Equal((3, "50.6"), (read["preoperative-only"].Page, read["preoperative-only"].Section));
        Assert.Equal(["AS", "QB", "QC", "QD"], read["assistant-at-surgery"].Modifiers);
        Assert.Equal(4, read["assistant-at-surgery"].Page);
        Assert.Equal("Assistant at Surgery (Modifiers AS, QB, QC and QD)", read["assistant-at-surgery"].Words);
        Assert.Equal(["QE"], read["team-surgeons"].Modifiers);

        // Only the role's own section counts, and words not found give nothing.
        Assert.Equal((0, null, null), (read["co-surgeons"].Modifiers.Count, read["co-surgeons"].Words, read["co-surgeons"].Page));
        Assert.Empty(read["bilateral"].Modifiers);
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void The_same_day_transmittal_gives_every_code_of_its_ranges_and_its_modifier()
    {
        // Synthetic: the summary of Transmittal R14071OTN, across two chunks of a document without sections, with codes in
        // a shape built at run time and a letter-first modifier.
        static string Code(int last) => new string('9', 4) + last.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Chunk[] chunks =
        [
            new(null, null, null, 1, 1, $"apply a payment reduction to office/outpatient Evaluation and Management (E/M) services, Current Procedural\nTechnology (CPT) codes {Code(0)}-{Code(2)}, {Code(5)}-"),
            new(null, null, null, 2, 2, $"{Code(6)}, and to downwardly adjust payment by 20 percent for procedures that the same physician furnishes in conjunction with an E/M visit on the same day when billed with\nmodifier QZ."),
        ];

        var read = PaymentModifierReader.Read("transmittal-14517", chunks).ToDictionary(r => r.Role);
        Assert.Equal([Code(0), Code(1), Code(2), Code(5), Code(6)], read["same-day-visit-codes"].Modifiers);
        Assert.Equal((1, null), (read["same-day-visit-codes"].Page, read["same-day-visit-codes"].Section));
        Assert.Equal(["QZ"], read["same-day-visit-modifier"].Modifiers);
        Assert.Equal(2, read["same-day-visit-modifier"].Page);

        // A range that runs backwards is a misread: nothing is found.
        Chunk[] backwards = [new(null, null, null, 1, 1, $"office/outpatient Evaluation and Management (E/M) services, Current Procedural Technology (CPT) codes {Code(5)}-{Code(2)}, and")];
        Assert.Empty(PaymentModifierReader.Read("transmittal-14517", backwards).Single(r => r.Role == "same-day-visit-codes").Modifiers);
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void The_visit_complexity_transmittal_gives_its_visits_and_the_services_of_its_table()
    {
        // Synthetic: chapter 12, 30.6.19, and attachment 1 of Transmittal R13753CP, with codes built at run time. The visits
        // are codes and ranges; the table has Level II codes too, which the engine knows, and quantities in descriptors.
        static string Code(int last) => new string('9', 4) + last.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var other = new string('8', 5);
        Chunk[] chunks =
        [
            new(null, null, null, 5, 5, $"G2211 may be reported with any O/O E/M visit level (CPT codes {Code(0)}-{Code(2)}, {Code(4)}-{Code(5)}) and\nhome or residence E/M visit level (CPT codes {Code(6)}, {Code(7)}, {other[..4]}0-\n{other[..4]}2). HCPCS"),
            new(null, null, null, 6, 6, $"HCPCS/CPT Short or Long Descriptor Status\nCode Code\n{Code(8)} Made up vaccine 0.5 ml im X\nG0444 Depression screen annual A"),
            new(null, null, null, 7, 7, $"{Code(9)} Made up screening A\nG0445 High inten beh couns std 30m A"),
        ];

        var read = PaymentModifierReader.Read("transmittal-14447", chunks).ToDictionary(r => r.Role);
        Assert.Equal([Code(0), Code(1), Code(2), Code(4), Code(5), Code(6), Code(7), other[..4] + "0", other[..4] + "1", other[..4] + "2"], read["visit-complexity-codes"].Modifiers);
        Assert.Equal(5, read["visit-complexity-codes"].Page);
        Assert.Equal([Code(8), Code(9)], read["visit-complexity-services"].Modifiers);
        Assert.Equal((6, "Short or Long Descriptor"), (read["visit-complexity-services"].Page, read["visit-complexity-services"].Words));

        // A range that runs backwards is a misread: no visit is taken from the sentence.
        Chunk[] backwards = [new(null, null, null, 5, 5, $"may be reported with any O/O E/M visit level (CPT codes {Code(5)}-{Code(2)}) and home or residence E/M visit level (CPT codes {Code(6)}).")];
        Assert.Empty(PaymentModifierReader.Read("transmittal-14447", backwards).Single(r => r.Role == "visit-complexity-codes").Modifiers);
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void Codes_named_in_a_sentence_are_read_from_it()
    {
        // Synthetic: the words of chapter 12, section 50, and of Transmittal R11772OTN, with codes built at run time.
        static string Code(int last) => new string('9', 4) + last.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Chunk[] chapter = [new("50", "Payment for Anesthesiology Services", null, 2, 2, $"The contractor does not recognize time units for CPT\ncode {Code(1)}.")];
        var untimed = PaymentModifierReader.Read("claims-manual-12", chapter).Single(r => r.Role == "anesthesia-without-time");
        Assert.Equal((Code(1), 2, "50"), (Assert.Single(untimed.Modifiers), untimed.Page, untimed.Section));

        Chunk[] transmittal = [new(null, null, null, 3, 3, $"the PT modifier is submitted on the line item with HCPCS codes {Code(2)}-{Code(9)}, G0500, {Code(3)}, or\nCPT code {Code(1)} for diagnostic colonoscopy")];
        var support = Assert.Single(PaymentModifierReader.Read("transmittal-12656", transmittal));
        Assert.Equal(("screening-support", 3), (support.Role, support.Page));
        Assert.Equal([Code(1), Code(3)], support.Modifiers.Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void Chapter_four_heads_each_discontinued_procedure_modifiers_definition_with_it()
    {
        // Synthetic: chapter 4, section 20.6.4, with letter-first modifiers and a definition broken across lines.
        Chunk[] chunks =
        [
            new("20.6.4", "Use of Modifiers for Discontinued Services", null, 7, 7, "QM: Discontinued outpatient hospital/ambulatory surgery center (ASC) procedure prior\nto the administration of anesthesia\nQN: Discontinued outpatient hospital/ambulatory surgery center (ASC) procedure after administration of anesthesia"),
            new("20.6.5", "Elsewhere", null, 8, 8, "QP: Discontinued outpatient hospital/ambulatory surgery center (ASC) procedure prior to the administration of anesthesia"),
        ];

        var read = PaymentModifierReader.Read("claims-manual-04", chunks).ToDictionary(r => r.Role);
        Assert.Equal(["QM"], read["terminated-before-anesthesia"].Modifiers);
        Assert.Equal((7, "20.6.4"), (read["terminated-before-anesthesia"].Page, read["terminated-before-anesthesia"].Section));
        Assert.Equal(["QN"], read["terminated-after-anesthesia"].Modifiers);

        // Words without the modifier and its colon before them are not a definition.
        Chunk[] mentioned = [new("20.6.4", "Use of Modifiers for Discontinued Services", null, 7, 7, "modifier QM Discontinued outpatient hospital/ambulatory surgery center (ASC) procedure after administration of anesthesia")];
        Assert.Empty(PaymentModifierReader.Read("claims-manual-04", mentioned).Single(r => r.Role == "terminated-after-anesthesia").Modifiers);
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void Chapter_four_heads_each_repeat_procedure_modifiers_definition_with_it_in_its_own_section()
    {
        // Synthetic: chapter 4, section 20.6.5, with letter-first modifiers; the next section repeats the definitions.
        Chunk[] chunks =
        [
            new("20.6.5", "Modifiers for Repeat Procedures/Services", null, 9, 9, "QM: Repeat procedure or service by same physician or other qualified health care\nprofessional\nQN: Repeat procedure by another physician or other qualified health care professional"),
            new("20.6.6", "Elsewhere", null, 10, 10, "QP: Repeat procedure or service by same physician or other qualified health care professional"),
        ];

        var read = PaymentModifierReader.Read("claims-manual-04", chunks).ToDictionary(r => r.Role);
        Assert.Equal(["QM"], read["repeat-by-same-practitioner"].Modifiers);
        Assert.Equal((9, "20.6.5"), (read["repeat-by-same-practitioner"].Page, read["repeat-by-same-practitioner"].Section));
        Assert.Equal(["QN"], read["repeat-by-other-practitioner"].Modifiers);
    }

    // Synthetic: the words of booklet MLN1783722, with letter-first modifiers, broken across lines.
    [Fact]
    [Trait("Req", "DOC-01")]
    [Trait("Req", "ENG-10")]
    public void The_booklet_gives_the_modifier_for_a_distinct_service_and_the_others_that_bypass_an_edit()
    {
        Chunk[] chunks =
        [
            new(null, null, null, 3, 3, "Definition of Modifiers QA, XE, XP, XS, XU\nThe CPT Professional Codebook defines modifier QA as:\nDistinct Procedural Service: Under certain circumstances"),
            new(null, null, null, 4, 4, "Can’t be described by 1 of the more specific anatomic NCCI PTP-associated modifiers—in other\nwords, RT, LT, E1–E4, or RI. Review Examples 1 and 2."),
            new(null, null, null, 5, 5, "that can’t be described by 1 of the more specific NCCI PTP-associated modifiers—in other words, QB,\nQC, QD, or QE. Review Example 7."),
        ];

        var read = PaymentModifierReader.Read("mln-1783722", chunks).ToDictionary(r => r.Role);
        Assert.Equal((3, "QA"), (read["distinct-service"].Page, Assert.Single(read["distinct-service"].Modifiers)));
        Assert.Equal(5, read["edit-associated"].Page);
        Assert.Equal(["QB", "QC", "QD", "QE"], read["edit-associated"].Modifiers);

        // Mentioned without the definition, it is not found.
        Assert.Empty(PaymentModifierReader.Read("mln-1783722", [new(null, null, null, 1, 1, "Modifier QA is an important NCCI PTP-associated modifier")]).Single(r => r.Role == "distinct-service").Modifiers);
    }

    // Synthetic: requirement 2.1 of Transmittal R13910OTN, with codes built at run time that end in a letter CMS's do not.
    [Theory]
    [Trait("Req", "ADJ-06")]
    [InlineData(1, "Q", 3, "Q", 3)]
    [InlineData(3, "Q", 1, "Q", 0)]
    [InlineData(1, "Q", 3, "X", 0)]
    [InlineData(1, "Q", 3, "7", 0)]
    [InlineData(1, "7", 3, "Q", 0)]
    public void The_bone_strength_transmittal_gives_every_code_of_its_range(int first, string start, int last, string end, int count)
    {
        static string Code(int number, string ending) => new string('9', 3) + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ending;
        Chunk[] chunks =
        [
            new(null, null, null, 4, 4, $"Contractors shall add codes {Code(8, "Q")} and {Code(9, "Q")} as payable. Contractors shall waive co-\ninsurance and deductible for\nbone (mineral) density\nstudies for CPT codes\n{Code(first, start)} - {Code(last, end)}, effective January 1, 2024."),
        ];

        var read = Assert.Single(PaymentModifierReader.Read("transmittal-14464", chunks));
        Assert.Equal("preventive-bone-strength", read.Role);
        Assert.Equal(Enumerable.Range(first, count).Select(n => Code(n, start)), read.Modifiers);
    }

    // Synthetic: the form of CMS's preventive services pages, whose heading is "CPT Code" or "CPT Codes".
    [Theory]
    [Trait("Req", "DOC-01")]
    [Trait("Req", "ADJ-06")]
    [InlineData("CPT Codes", "ICD-10 Codes")]
    [InlineData("CPT Code", "ICD-10 Code")]
    public void A_preventive_services_page_gives_the_codes_it_lists_where_the_patient_pays_nothing(string heading, string end)
    {
        var (first, second, noted) = (Files.LevelOneShape, Files.LevelOneShape[1..] + "T", Files.LevelOneShape[1..] + "7");
        Chunk[] Page(string pays) =>
        [
            new(null, null, null, 1, 1, $"HCPCS Codes\nG0438 — A visit\n{heading}\n{first}\n— A service\n{second} — Another (report with {noted})"),
            new(null, null, null, 1, 1, $"{end}\n{noted} — A diagnosis\nWhat’s Covered\nPatient Pays\n{pays}"),
        ];

        var read = Assert.Single(PaymentModifierReader.Read("preventive-tobacco", Page("No copayment, coinsurance, or deductible")));
        Assert.Equal("preventive-tobacco", read.Role);
        Assert.Equal([first, second], read.Modifiers);

        // Where the page says the patient pays, none of its codes is free.
        Assert.Empty(Assert.Single(PaymentModifierReader.Read("preventive-tobacco", Page("Copayment or coinsurance and the deductible apply"))).Modifiers);
    }

    [Fact]
    [Trait("Req", "DOC-01")]
    public void A_document_without_payment_modifiers_is_not_read() =>
        Assert.False(PaymentModifierReader.Reads("claims-manual-15"));
}
