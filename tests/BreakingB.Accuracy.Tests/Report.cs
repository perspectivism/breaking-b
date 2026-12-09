using System.Globalization;
using System.Text.Json;
using BreakingB.Ingestion.Tests;
using CsvHelper;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>The comparisons docs/accuracy.md reports.</summary>
internal static class Report
{
    private static readonly string Root = Path.Combine(Repository.Root, "tests", "BreakingB.Accuracy.Tests");

    public static string Read(string file) => File.ReadAllText(Path.Combine(Root, "Data", file));

    /// <summary>The records of a file, each by column name.</summary>
    public static IEnumerable<IReadOnlyDictionary<string, string>> Rows(string file)
    {
        using var csv = new CsvReader(new StringReader(Read(file)), CultureInfo.InvariantCulture);
        csv.Read();
        csv.ReadHeader();
        while (csv.Read())
        {
            yield return csv.HeaderRecord!.ToDictionary(h => h, h => csv[h]!);
        }
    }

    /// <summary>Fails unless every amount matched, and as many were compared as the report says.</summary>
    public static void Check(string system, string comparison, int compared, IReadOnlyList<string> mismatches)
    {
        Assert.Empty(mismatches);
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "accuracy.json")));
        var entry = report.RootElement.GetProperty("systems").EnumerateArray().Single(s => s.GetProperty("id").ValueEquals(system))
            .GetProperty("comparisons").EnumerateArray().Single(c => c.GetProperty("id").ValueEquals(comparison));
        Assert.Equal(entry.GetProperty("count").GetInt32(), compared);
    }
}
