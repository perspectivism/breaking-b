using System.Text;
using BreakingB.Engine;
using BreakingB.Ingestion.Tests;
using BreakingB.Pricing;
using Xunit;

namespace BreakingB.Accuracy.Tests;

/// <summary>A sample of a CMS release, loaded as ingestion loads it.</summary>
internal static class Sample
{
    /// <summary>For the datasets that are made up.</summary>
    public static FileRow MadeUpRow { get; } = new(new SourceFile(Guid.Empty, "made_up", "made up"), 1);

    public static async Task<Snapshot> LoadAsync(string dataset, string page, string link, params (string Name, string Content)[] members)
    {
        await using var bench = await Bench.CreateAsync(dataset);
        bench.Cms.File("/files/zip/sample.zip", Files.Zip([("padding", new byte[100_000]), .. members.Select(m => (m.Name, Encoding.UTF8.GetBytes(m.Content)))]));
        bench.Cms.Links(page, (link, "/files/zip/sample.zip"));
        await bench.CheckAsync();
        Assert.Equal("published", await bench.StatusAsync(link));
        await using var connection = await bench.Database.Source.OpenConnectionAsync();
        return await PricingData.ReadAsync(connection, await bench.QueryAsync<long>("SELECT max(id) FROM release.bundle"));
    }

    /// <summary>The code set is another dataset: here, every code and modifier of the sample is valid.</summary>
    public static Dataset<CodeSet> Codes(IEnumerable<string> codes, IEnumerable<string> modifiers) =>
        MadeUp("hcpcs", new CodeSet(codes.Select(Entry), modifiers.Select(Entry)));

    public static Dataset<T> MadeUp<T>(string dataset, T data) => new(dataset, "made up", [new(Guid.Empty, "made up", [new(new DateOnly(2026, 1, 1), new DateOnly(2028, 1, 1))], data)]);

    public static LineEstimate Price(LineRequest line, Snapshot data) => Assert.Single(PriceLine(line, data).Estimates);

    /// <summary>The line's result, estimated or not.</summary>
    public static LineResult PriceLine(LineRequest line, Snapshot data)
    {
        var request = new PricingRequest { Lines = [line], Deductibles = new Dictionary<int, Deductible> { [line.DateOfService.Year] = new(DeductibleStatus.Met) } };
        var result = PricingEngine.Standard.Price(request, data);
        Assert.Empty(result.Problems);
        return Assert.Single(result.Requested!.Lines);
    }

    /// <summary>The results of the lines priced together, as one encounter.</summary>
    public static IReadOnlyList<LineResult> PriceLines(IReadOnlyList<LineRequest> lines, Snapshot data)
    {
        var request = new PricingRequest { Lines = [.. lines], Deductibles = new Dictionary<int, Deductible> { [lines[0].DateOfService.Year] = new(DeductibleStatus.Met) } };
        var result = PricingEngine.Standard.Price(request, data);
        Assert.Empty(result.Problems);
        return result.Requested!.Lines;
    }

    private static CodeEntry Entry(string code) => new() { Code = code, Added = DateOnly.MinValue, Row = MadeUpRow };
}

/// <summary>Amounts compared with CMS's.</summary>
internal sealed class Comparison(string system, string id)
{
    private readonly List<string> _mismatches = [];
    private int _compared;

    /// <param name="counts">Whether CMS publishes an amount here, so that a match is evidence.</param>
    public void Add(string what, decimal? expected, decimal? actual, bool counts = true)
    {
        _compared += counts && expected is not null ? 1 : 0;
        if (expected != actual)
        {
            _mismatches.Add($"{what}: CMS {expected}, Breaking B {actual}");
        }
    }

    public void Check() => Report.Check(system, id, _compared, _mismatches);
}
