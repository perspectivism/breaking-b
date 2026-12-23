using System.Globalization;
using ExcelDataReader;

namespace BreakingB.Ingestion.Reading;

/// <summary>Reads an Excel workbook.</summary>
internal static class Workbook
{
    private const long MaximumBytes = 50 * 1024 * 1024;
    private const long MaximumExpandedBytes = 500 * 1024 * 1024;

    // One cell in the far corner makes every cell before it count, so a small file can hold billions.
    private const long MaximumCells = 5_000_000;

    /// <summary>The rows of its one sheet, or of the one named; a blank row counts as a row.</summary>
    /// <exception cref="ContentException">It is damaged, too large or not such a workbook.</exception>
    public static IReadOnlyList<string[]> Read(Stream workbook, string name, string? sheet = null)
    {
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = workbook.Read(buffer)) > 0;)
        {
            copy.Write(buffer, 0, read);
            if (copy.Length > MaximumBytes)
            {
                throw new ContentException($"{name} is too large.");
            }
        }

        CheckExpandedSize(copy.ToArray(), name);
        copy.Position = 0;
        try
        {
            using var reader = ExcelReaderFactory.CreateOpenXmlReader(copy);
            if (sheet is null && reader.ResultsCount != 1)
            {
                throw new ContentException($"{name} has {reader.ResultsCount} sheets.");
            }

            while (sheet is not null && reader.Name != sheet)
            {
                if (!reader.NextResult())
                {
                    throw new ContentException($"{name} has no sheet named {sheet}.");
                }
            }

            var rows = new List<string[]>();
            while (reader.Read())
            {
                if ((rows.Count + 1L) * reader.FieldCount > MaximumCells)
                {
                    throw new ContentException($"{name} is too large.");
                }

                rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => Text(reader.GetValue(i)))]);
            }

            return rows;
        }
        catch (Exception e) when (e is not (ContentException or OutOfMemoryException))
        {
            // The library has no one exception for a damaged file, and its message could quote the content.
            throw new ContentException($"{name} cannot be read as a workbook ({e.GetType().Name}).");
        }
    }

    // A workbook is a ZIP file, which the library expands without a limit.
    private static void CheckExpandedSize(byte[] workbook, string name)
    {
        using var zip = new SourceArchive(new MemoryStream(workbook), MaximumExpandedBytes);
        if (zip.ExpandedSize(MaximumExpandedBytes) > MaximumExpandedBytes)
        {
            throw new ContentException($"{name} is too large.");
        }
    }

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
