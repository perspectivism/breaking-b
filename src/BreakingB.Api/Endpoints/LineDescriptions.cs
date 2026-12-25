using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Results;
using BreakingB.Catalog;
using Npgsql;

namespace BreakingB.Api.Endpoints;

/// <summary>
/// The primary description of each result or reconciliation line's code on its date of service (DESC-05), read as lines are served. A code
/// is looked up once per date in one download, whose lines mostly repeat a few codes.
/// </summary>
/// <param name="levelOne">Whether exports serve CPT content now (CPT-10); no Level I code is described otherwise.</param>
internal sealed class LineDescriptions(NpgsqlConnection connection, bool levelOne)
{
    // Enough for any ordinary job; a longer one starts over, so memory stays bounded.
    private const int MostHeld = 20_000;

    private readonly Dictionary<(string Code, DateOnly Date), DescriptionItem?> held = [];

    public Task<IReadOnlyList<JobLineResult>> AddAsync(IReadOnlyList<JobLineResult> lines) =>
        AddAsync(lines, l => Key(l.Input.Code, l.Input.DateOfService), (l, d) => l with { Description = d.Text, DescriptionSource = d.Source });

    /// <summary>A reconciliation row's code as priced; else, for a remittance line alone, as Medicare reports it.</summary>
    public Task<IReadOnlyList<ReconciliationResult>> AddAsync(IReadOnlyList<ReconciliationResult> rows) =>
        AddAsync(
            rows,
            r => r.Priced is { } priced ? Key(priced.Code, priced.DateOfService) : r.Remittance is { Qualifier: "HC" } paid ? Key(paid.Code, paid.From) : null,
            (r, d) => r with { Description = d.Text, DescriptionSource = d.Source });

    /// <summary>A code's totals, on the latest date of service among its lines.</summary>
    public async Task<IReadOnlyList<ReconciliationCode>> AddAsync(IReadOnlyList<(ReconciliationCode Code, DateOnly? Day)> codes) =>
        [.. (await AddAsync(codes, c => Key(c.Code.Code, c.Day), (c, d) => (c.Code with { Description = d.Text, DescriptionSource = d.Source }, c.Day))).Select(c => c.Code)];

    private async Task<IReadOnlyList<T>> AddAsync<T>(IReadOnlyList<T> lines, Func<T, (string Code, DateOnly Date)?> key, Func<T, DescriptionItem, T> describe)
    {
        if (held.Count > MostHeld)
        {
            held.Clear();
        }

        var missing = lines.Select(key).OfType<(string Code, DateOnly Date)>().Where(k => !held.ContainsKey(k)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var found = await SearchService.PrimaryAsync(connection, missing, levelOne);
            foreach (var one in missing)
            {
                held[one] = found.GetValueOrDefault(one);
            }
        }

        return
        [
            .. lines.Select(l => key(l) is { } one && held[one] is { } description ? describe(l, description) : l),
        ];
    }

    private static (string Code, DateOnly Date)? Key(string? code, DateOnly? day) => code is { Length: > 0 } && day is { } date ? (code, date) : null;
}
