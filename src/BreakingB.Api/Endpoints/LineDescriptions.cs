using BreakingB.Bulk.Jobs;
using BreakingB.Catalog;
using Npgsql;

namespace BreakingB.Api.Endpoints;

/// <summary>
/// The primary description of each result line's code on its date of service (DESC-05), read as lines are served. A code
/// is looked up once per date in one download, whose lines mostly repeat a few codes.
/// </summary>
/// <param name="levelOne">Whether exports serve CPT content now (CPT-10); no Level I code is described otherwise.</param>
internal sealed class LineDescriptions(NpgsqlConnection connection, bool levelOne)
{
    // Enough for any ordinary job; a longer one starts over, so memory stays bounded.
    private const int MostHeld = 20_000;

    private readonly Dictionary<(DateOnly Date, string Code), DescriptionItem?> held = [];

    public async Task<IReadOnlyList<JobLineResult>> AddAsync(IReadOnlyList<JobLineResult> lines)
    {
        if (held.Count > MostHeld)
        {
            held.Clear();
        }

        var missing = lines.Select(Key).OfType<(DateOnly Date, string Code)>().Where(k => !held.ContainsKey(k)).Distinct();
        foreach (var day in missing.GroupBy(k => k.Date).ToList())
        {
            var found = await SearchService.PrimaryAsync(connection, [.. day.Select(k => k.Code)], day.Key, levelOne);
            foreach (var key in day)
            {
                held[key] = found.GetValueOrDefault(key.Code);
            }
        }

        return
        [
            .. lines.Select(l => Key(l) is { } key && held[key] is { } description
                ? l with { Description = description.Text, DescriptionSource = description.Source }
                : l),
        ];
    }

    private static (DateOnly Date, string Code)? Key(JobLineResult line) =>
        line.Input is { Code: { Length: > 0 } code, DateOfService: { } date } ? (date, code) : null;
}
