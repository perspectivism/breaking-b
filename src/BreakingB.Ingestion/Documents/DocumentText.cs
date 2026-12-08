using System.Text;
using BreakingB.Ingestion.Reading;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace BreakingB.Ingestion.Documents;

public sealed record DocumentLine(int Page, string Text);

/// <summary>The lines of a document.</summary>
public static class DocumentText
{
    /// <exception cref="ContentException">It is damaged, or has no text.</exception>
    public static IReadOnlyList<DocumentLine> Read(byte[] content, string name)
    {
        var lines = content.AsSpan().StartsWith("%PDF-"u8) ? Pdf(content, name) : Lines(Encoding.Latin1.GetString(content), 1);
        var read = lines.Where(l => l.Text.Length > 0).ToList();
        return read.Count > 0 ? read : throw new ContentException($"{name} has no text.");
    }

    private static List<DocumentLine> Pdf(byte[] content, string name)
    {
        try
        {
            using var pdf = PdfDocument.Open(content);
            return [.. pdf.GetPages().SelectMany(p => Lines(ContentOrderTextExtractor.GetText(p), p.Number))];
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The library has no one exception for a damaged file.
            throw new ContentException($"{name} cannot be read as PDF ({e.GetType().Name}).");
        }
    }

    // NUL is the one character PostgreSQL cannot store.
    private static IEnumerable<DocumentLine> Lines(string text, int page) =>
        text.Replace("\0", "", StringComparison.Ordinal).ReplaceLineEndings("\n").Split('\n').Select(l => new DocumentLine(page, l.Trim()));
}
