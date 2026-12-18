using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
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

    /// <summary>The lines of a web page's part, one for each block of text. A page has no page numbers, so all are on the first.</summary>
    /// <exception cref="ContentException">The page has no such part, or it has no text.</exception>
    public static IReadOnlyList<DocumentLine> Page(byte[] content, string part, string name)
    {
        var root = new HtmlParser().ParseDocument(Encoding.UTF8.GetString(content)).QuerySelector(part) ?? throw new ContentException($"{name} has no part {part}.");
        foreach (var element in root.QuerySelectorAll("button, form, noscript, script, style").ToList())
        {
            element.Remove();
        }

        var text = new StringBuilder();
        Append(root);

        void Append(INode node)
        {
            var block = node is IElement { LocalName: "br" or "dd" or "div" or "dl" or "dt" or "h1" or "h2" or "h3" or "h4" or "li" or "ol" or "p" or "section" or "table" or "td" or "th" or "tr" or "ul" };
            text.Append(block ? "\n" : string.Empty).Append(node is IText words ? words.Data.ReplaceLineEndings(" ") : string.Empty);
            foreach (var child in node.ChildNodes)
            {
                Append(child);
            }

            text.Append(block ? "\n" : string.Empty);
        }

        var read = Lines(text.ToString(), 1).Select(l => l with { Text = string.Join(' ', l.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) }).Where(l => l.Text.Length > 0).ToList();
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
