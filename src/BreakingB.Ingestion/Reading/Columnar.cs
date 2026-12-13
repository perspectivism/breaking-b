using System.Globalization;
using Parquet;
using Parquet.Serialization;

namespace BreakingB.Ingestion.Reading;

/// <summary>Reads an Apache Parquet file as rows of text, its column names first, like a workbook's sheet.</summary>
internal static class Columnar
{
    private const long MaximumBytes = 100 * 1024 * 1024;

    // Compressed pages expand: the footer's cell count and uncompressed size are checked before any page is read. Every
    // cell is then held in memory, so the cells are bounded too. Design values: the July 2026 outpatient file declares
    // 2,240,898 cells and 2,265,787 bytes uncompressed.
    private const long MaximumCells = 10_000_000;
    private const long MaximumExpandedBytes = 200 * 1024 * 1024;

    /// <exception cref="ContentException">It is damaged, too large or not a Parquet file.</exception>
    public static IReadOnlyList<string[]> Read(Stream file, string name)
    {
        // The reader seeks to the footer, so it needs the whole file.
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = file.Read(buffer)) > 0;)
        {
            copy.Write(buffer, 0, read);
            if (copy.Length > MaximumBytes)
            {
                throw new ContentException($"{name} is too large.");
            }
        }

        copy.Position = 0;
        try
        {
            return ReadAsync(copy, name).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is not (ContentException or OutOfMemoryException))
        {
            // The library's messages could quote the content.
            throw new ContentException($"{name} cannot be read as a Parquet file ({e.GetType().Name}).");
        }
    }

    private static async Task<IReadOnlyList<string[]>> ReadAsync(Stream stream, string name)
    {
        // The footer states each row group's rows and uncompressed size, so a file that says it would expand too far is
        // refused before any page is decompressed. The sizes are the file's own statements; the files come only from
        // the dataset's official host.
        await using (var reader = await ParquetReader.CreateAsync(stream, leaveStreamOpen: true))
        {
            // Each statement is bounded before any is added or multiplied, so no stated size can overflow the totals.
            var columns = reader.Schema.GetDataFields().Length;
            var groups = reader.Metadata?.RowGroups ?? [];
            static bool InRange(long value, long most) => value is >= 0 && value <= most;
            if (!groups.All(g => InRange(g.NumRows, MaximumCells) && InRange(g.TotalByteSize, MaximumExpandedBytes)
                && g.Columns.All(c => InRange(c.MetaData?.TotalUncompressedSize ?? 0, MaximumExpandedBytes))))
            {
                throw new ContentException($"{name} is too large.");
            }

            try
            {
                var cells = checked(groups.Sum(g => g.NumRows * columns));
                var expanded = checked(groups.Sum(g => Math.Max(g.TotalByteSize, g.Columns.Sum(c => c.MetaData?.TotalUncompressedSize ?? 0))));
                if (cells > MaximumCells || expanded > MaximumExpandedBytes)
                {
                    throw new ContentException($"{name} is too large.");
                }
            }
            catch (OverflowException)
            {
                throw new ContentException($"{name} is too large.");
            }
        }

        stream.Position = 0;
        var table = await ParquetSerializer.DeserializeUntypedAsync(stream);
        var fields = table.Schema.GetDataFields();
        if (table.Schema.Fields.Count != fields.Length)
        {
            throw new ContentException($"{name} has nested columns.");
        }

        if ((long)table.Data.Count * fields.Length > MaximumCells)
        {
            throw new ContentException($"{name} is too large.");
        }

        var rows = new List<string[]>(table.Data.Count + 1) { fields.Select(f => f.Name).ToArray() };
        rows.AddRange(table.Data.Select(row => fields.Select(f => Text(row.TryGetValue(f.Name, out var value) ? value : null)).ToArray()));
        return rows;
    }

    // Dates as YYYYMMDD, which date fields read; numbers in the invariant culture.
    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        DateTime date => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        float number => number.ToString("R", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
