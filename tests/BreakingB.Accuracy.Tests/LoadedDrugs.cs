using BreakingB.Accuracy.Tests;
using BreakingB.Engine;
using BreakingB.Ingestion.Tests;
using Xunit;

[assembly: AssemblyFixture(typeof(LoadedDrugs))]

namespace BreakingB.Accuracy.Tests;

/// <summary>A sample of the October 2026 drug files.</summary>
public sealed class LoadedDrugs : IAsyncLifetime
{
    private Snapshot _data = null!;

    public async ValueTask InitializeAsync()
    {
        var data = await Sample.LoadAsync(
            "part-b-drugs",
            FakeCms.DrugPage,
            "October 2026 Medicare Part B Payment Limit Files",
            (Files.DrugMember, Report.Read("drugs-2026-10.csv")),
            (Files.DrugListMember, Report.Read("drugs-2026-10-not-payable.csv")));
        var release = data.Drugs.Releases.Single().Data;
        _data = data with { Codes = Sample.Codes([.. release.Limits.Keys, .. release.NotPayable.Keys], ["JK"]) };
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Some units, with the deductible met.</summary>
    public IReadOnlyDictionary<AmountKind, Amount> Price(string code, decimal units, params string[] modifiers) => Sample.Price(
        new LineRequest { Id = "1", Code = code, Modifiers = modifiers, DateOfService = new DateOnly(2026, 11, 15), Units = units }, _data).Amounts;
}
