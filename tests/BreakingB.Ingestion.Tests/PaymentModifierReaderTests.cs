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
    public void A_document_without_payment_modifiers_is_not_read() =>
        Assert.False(PaymentModifierReader.Reads("claims-manual-15"));
}
