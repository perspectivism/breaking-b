using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;

namespace BreakingB.Ingestion.Reading;

/// <summary>Comma- or tab-separated values. A blank line is a record too, so that record numbers hold.</summary>
public static class Csv
{
    // Far above any published value; an unclosed quote would otherwise swallow the rest of the file.
    private const int MaximumFieldLength = 100_000;

    /// <summary>The records. A malformed one throws <see cref="ContentException"/>.</summary>
    public static IEnumerable<string[]> Read(TextReader reader, char separator = ',')
    {
        using var parser = new CsvParser(reader, Configuration(separator));
        while (Next(parser) is { } record)
        {
            yield return record;
        }
    }

    public static void Write(TextWriter writer, IEnumerable<IEnumerable<string>> records)
    {
        using var csv = new CsvWriter(writer, Configuration(','), leaveOpen: true);
        foreach (var record in records)
        {
            foreach (var field in record)
            {
                csv.WriteField(field);
            }

            csv.NextRecord();
        }
    }

    private static CsvConfiguration Configuration(char separator) =>
        new(CultureInfo.InvariantCulture)
        {
            Delimiter = separator.ToString(),
            // Messages would quote the record, which could be licensed.
            ExceptionMessagesContainRawData = false,
            HasHeaderRecord = false,
            IgnoreBlankLines = false,
            MaxFieldSize = MaximumFieldLength,
        };

    private static string[]? Next(CsvParser parser)
    {
        try
        {
            return parser.Read() ? parser.Record ?? [] : null;
        }
        catch (CsvHelperException e)
        {
            throw new ContentException($"Record {parser.Row} is malformed ({e.GetType().Name}).");
        }
    }
}
