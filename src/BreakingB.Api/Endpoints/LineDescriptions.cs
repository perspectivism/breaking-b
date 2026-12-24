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

    private readonly Dictionary<(string Code, DateOnly Date), DescriptionItem?> held = [];

    public async Task<IReadOnlyList<JobLineResult>> AddAsync(IReadOnlyList<JobLineResult> lines)
    {
        if (held.Count > MostHeld)
        {
            held.Clear();
        }

        var missing = lines.Select(Key).OfType<(string Code, DateOnly Date)>().Where(k => !held.ContainsKey(k)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var found = await SearchService.PrimaryAsync(connection, missing, levelOne);
            foreach (var key in missing)
            {
                held[key] = found.GetValueOrDefault(key);
            }
        }

        return
        [
            .. lines.Select(l => Key(l) is { } key && held[key] is { } description
                ? l with { Description = description.Text, DescriptionSource = description.Source }
                : l),
        ];
    }

    private static (string Code, DateOnly Date)? Key(JobLineResult line) =>
        line.Input is { Code: { Length: > 0 } code, DateOfService: { } date } ? (code, date) : null;
}
