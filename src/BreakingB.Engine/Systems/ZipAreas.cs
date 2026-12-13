using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// The CBSA a ZIP code lies in, for an area wage index where only the ZIP code is known (PS-06): the counties of the
/// Census Bureau's ZIP Code Tabulation Area (ZCTA) of the same five digits, placed in CBSAs by CMS's county to CBSA
/// crosswalk for the year. A ZCTA approximates its ZIP code's area, so the CBSA found is labeled; a ZIP code whose
/// counties lie in more than one CBSA, or that no ZCTA or crosswalk county accounts for, is placed in none.
/// </summary>
internal static class ZipAreas
{
    /// <summary>Where the CBSA was found: the ZCTA's counties, each with the crosswalk row that places it.</summary>
    internal sealed record Placed(
        string Zip,
        string Area,
        Served<FrozenDictionary<string, IReadOnlyList<ZctaCounty>>> Zctas,
        IReadOnlyList<(ZctaCounty Part, CountyArea County)> Counties);

    /// <summary>The CBSA the line's ZIP code lies in, or why none can be told, as the end of a sentence about the ZIP code.</summary>
    internal static (Placed? Placed, string? Why) Find(LineContext line, Served<AscWageIndexRelease> areas)
    {
        if (line.Line.Zip is not { Length: >= 5 } entered)
        {
            return (null, null);
        }

        var zip = entered[..5];
        if (line.Data.ZipCounties.On(line.Day) is not { } zctas)
        {
            return (null, $"ZIP code {zip} cannot be placed in a CBSA without the Census Bureau's ZIP code areas, which are not loaded for {Reason.Day(line.Day)}");
        }

        if (zctas.Data.GetValueOrDefault(zip) is not { Count: > 0 } parts)
        {
            return (null, $"ZIP code {zip} is not a Census ZIP Code Tabulation Area");
        }

        var counties = parts.Select(p => (Part: p, County: areas.Data.Counties.GetValueOrDefault(p.County))).ToList();
        if (counties.Any(c => c.County is null))
        {
            return (null, $"ZIP code {zip} lies in a county that CMS's county to CBSA crosswalk for {areas.Name} does not list, such as one of Connecticut's former counties");
        }

        var placed = counties.Select(c => (c.Part, County: c.County!)).ToList();
        return placed.Select(c => c.County.Area).Distinct().ToList() is [var area]
            ? (new Placed(zip, area, zctas, placed), null)
            : (null, $"ZIP code {zip} lies in counties of more than one CBSA");
    }

    /// <summary>Whether the line's ZIP code places it in a CBSA with a wage index, so that no CBSA need be entered.</summary>
    internal static bool Places(LineContext line) =>
        line.Data.AscWageIndex.On(line.Day) is { } areas && Find(line, areas).Placed is { } placed && areas.Data.Areas.GetValueOrDefault(placed.Area) is { Value: > 0 };

    /// <summary>The ZIP code's ZCTA and counties, as facts of the trace, with the rows they come from (EXP-03).</summary>
    internal static IReadOnlyList<TraceFact> Facts(LineContext line, Placed placed, Served<AscWageIndexRelease> areas) =>
    [
        new TraceFact("ZIP Code Tabulation Area", placed.Zip, line.Data.ZipCounties.Source(placed.Zctas, placed.Counties[0].Part.Row, "zcta", line.Day)),
        .. placed.Counties.Select(c => new TraceFact(
            "County, in CBSA " + c.County.Area,
            $"{c.County.Fips} {c.County.Name}, {c.County.State}",
            line.Data.AscWageIndex.Source(areas, c.County.Row, "cbsa", line.Day))),
    ];
}
