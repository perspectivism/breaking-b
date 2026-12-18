using System.Globalization;
using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// Recomputes amounts CMS publishes ready-made from the inputs printed beside them, and compares (ING-05). Breaking B prices
/// from the published amounts; a row the formula does not reproduce points to a misread column, a damaged file or a
/// change in CMS's method, which a person should look at before the release is used.
/// </summary>
internal static class FormulaChecks
{
    public static async Task<IReadOnlyList<CheckResult>> RunAsync(NpgsqlConnection connection, string dataset, IReadOnlyList<StagingTable> tables, DateSpan dates)
    {
        if (dataset == "ambulance" && tables.FirstOrDefault(t => t.Target.Table == "rate_ambulance") is { } rates)
        {
            var rows = await connection.QueryAsync<AmbulanceRow>(
                $"""
                SELECT contractor, locality, code, relative_value AS RelativeValue, practice_cost_index AS PracticeCostIndex, base_rate AS BaseRate,
                  urban, rural, super_rural AS SuperRural, rural_miles_1_to_17 AS FirstMiles
                FROM {rates.Name} ORDER BY contractor, locality, code
                """,
                commandTimeout: 0);
            return [Ambulance([.. rows], dates.From)];
        }

        if (dataset == "anesthesia" && tables.FirstOrDefault(t => t.Target.Table == "anesthesia_conversion") is { } factors)
        {
            var rows = await connection.QueryAsync<AnesthesiaRow>(
                $"""
                SELECT contractor, locality, conversion_factor AS ConversionFactor, qp_conversion_factor AS QpConversionFactor,
                  work_gpci AS WorkGpci, pe_gpci AS PeGpci, mp_gpci AS MpGpci
                FROM {factors.Name} ORDER BY contractor, locality
                """);
            var shares = tables.FirstOrDefault(t => t.Target.Table == "anesthesia_share") is { } sheet
                ? [.. await connection.QueryAsync<AnesthesiaShares>($"SELECT work, pe, mp FROM {sheet.Name}")]
                : new List<AnesthesiaShares>();
            return [Anesthesia([.. rows], shares)];
        }

        return [];
    }

    /// <summary>
    /// The locality anesthesia conversion factors: the national factor times the sum of each share times its GPCI, rounded
    /// to the cent, as the file's second sheet states and as the 2026 and 2027 files bear out on all 109 rows. The national
    /// factor is in a column's name, which is not loaded; instead every row must fit one national factor within its
    /// rounding, which a misread column, a wrong share or a row computed another way does not.
    /// </summary>
    public static CheckResult Anesthesia(IReadOnlyList<AnesthesiaRow> rows, IReadOnlyList<AnesthesiaShares> shares)
    {
        const string Name = "anesthesia_conversion: formula";
        if (shares is not [var share])
        {
            return new CheckResult(Name, true, shares.Count == 0
                ? "The release has no shares sheet of its own, so the factors were not recomputed."
                : $"The shares sheet has {shares.Count} rows, so the factors were not recomputed.");
        }

        if (rows.Count == 0 || rows.Any(r => r.WorkGpci is null || r.PeGpci is null || r.MpGpci is null))
        {
            return new CheckResult(Name, true, "Some localities have no GPCIs, so the factors were not recomputed.");
        }

        var standard = Fit(rows, share, r => r.ConversionFactor);
        var qualifying = Fit(rows, share, r => r.QpConversionFactor);
        var failed = new[] { ("factors", standard), ("factors for qualifying APM participants", qualifying) }.Where(f => f.Item2.Outliers.Count > 0).ToList();
        return failed.Count == 0
            ? new CheckResult(Name, true, string.Create(CultureInfo.InvariantCulture,
                $"All {rows.Count} localities fit one national factor each: between {standard.Low:0.0000} and {standard.High:0.0000}, and between {qualifying.Low:0.0000} and {qualifying.High:0.0000} for qualifying APM participants."))
            : new CheckResult(Name, false, string.Join(" ", failed.Select(f => string.Create(CultureInfo.InvariantCulture,
                $"{f.Item2.Outliers.Count} of {rows.Count} {f.Item1} do not fit the national factor of about {f.Item2.National:0.0000} that the others share, such as {string.Join("; ", f.Item2.Outliers.Take(3))}."))));
    }

    /// <summary>
    /// The national factor the rows share, and the rows that do not fit it. A factor published to the cent allows any
    /// national factor within half a cent of it, divided by the locality's adjustment; when the rows allow none in common,
    /// the median row's is taken, and the rows that do not allow it are named.
    /// </summary>
    private static (decimal National, decimal Low, decimal High, List<string> Outliers) Fit(IReadOnlyList<AnesthesiaRow> rows, AnesthesiaShares share, Func<AnesthesiaRow, decimal> factor)
    {
        var spans = rows.Select(r =>
        {
            var adjustment = (share.Work * r.WorkGpci!.Value) + (share.Pe * r.PeGpci!.Value) + (share.Mp * r.MpGpci!.Value);
            return (Row: r, Adjustment: adjustment, Low: (factor(r) - 0.005m) / adjustment, High: (factor(r) + 0.005m) / adjustment);
        }).ToList();
        var low = spans.Max(s => s.Low);
        var high = spans.Min(s => s.High);
        var national = low <= high ? (low + high) / 2 : spans.Select(s => (s.Low + s.High) / 2).Order().ElementAt(spans.Count / 2);
        var outliers = spans.Where(s => national < s.Low || national > s.High)
            .Select(s => string.Create(CultureInfo.InvariantCulture,
                $"{s.Row.Contractor} {s.Row.Locality}: {factor(s.Row):0.00}, formula {Math.Round(national * s.Adjustment, 2, MidpointRounding.AwayFromZero):0.00}"))
            .ToList();
        return (national, low, high, outliers);
    }

    /// <summary>
    /// The ambulance fee schedule (Medicare Claims Processing Manual, chapter 15, 20.1.4; 42 CFR 414.610(c)). Ground base
    /// rate: the base rate times the relative value, 70 percent of it adjusted by the practice expense GPCI; air base rate:
    /// 50 percent adjusted. Mileage is not adjusted. The temporary increases of 2 percent (urban) and 3 percent (rural) for
    /// ground services, and 22.6 percent on the rural ground base rate in the lowest quartile, are in the published
    /// amounts; rural ground miles 1 to 17 are 1.5 times the rural mileage, and a rural air transport 1.5 times urban.
    /// CMS does not state its intermediate rounding: the 2018 to 2027 files match to within $0.02 on base rates and to the
    /// cent elsewhere, the tolerances used. The increases end with 2027 unless the law extends them again, as it has before,
    /// so a later year may match either way, and the result says which.
    /// </summary>
    public static CheckResult Ambulance(IReadOnlyList<AmbulanceRow> rows, DateOnly from)
    {
        const string Name = "rate_ambulance: formula";
        var (count, misses) = Compare(rows, Increases);
        if (from > IncreasesEnd)
        {
            var (_, without) = Compare(rows, None);
            if (misses.Count == 0 || without.Count == 0)
            {
                return new CheckResult(Name, true, string.Create(CultureInfo.InvariantCulture,
                    $"{count} amounts match the fee schedule formula {(misses.Count == 0 ? "with" : "without")} the temporary increases, which 42 CFR 414.610(c) sets through {IncreasesEnd:yyyy-MM-dd}."));
            }
        }

        return new CheckResult(
            Name,
            misses.Count == 0,
            misses.Count == 0
                ? $"{count} amounts match the fee schedule formula."
                : $"{misses.Count} of {count} amounts differ from the fee schedule formula, such as {string.Join("; ", misses.Take(3))}.");
    }

    private static (int Count, List<string> Misses) Compare(IReadOnlyList<AmbulanceRow> rows, Adjustments adjustments)
    {
        var misses = new List<string>();
        var count = 0;
        foreach (var row in rows)
        {
            foreach (var (field, formula, published, tolerance) in Expected(row, adjustments))
            {
                count++;
                if (Math.Abs(Math.Round(formula, 2, MidpointRounding.AwayFromZero) - published) > tolerance)
                {
                    misses.Add(string.Create(CultureInfo.InvariantCulture, $"{row.Contractor} {row.Locality} {row.Code} {field}: {published:0.00}, formula {formula:0.00}"));
                }
            }
        }

        return (count, misses);
    }

    /// <summary>The temporary increases: urban, rural, and the rural ground base rate in the lowest quartile.</summary>
    private sealed record Adjustments(decimal Urban, decimal Rural, decimal LowestQuartile);

    private static readonly Adjustments Increases = new(1.02m, 1.03m, 1.226m);
    private static readonly Adjustments None = new(1, 1, 1);
    private static readonly DateOnly IncreasesEnd = new(2027, 12, 31);
    private const decimal RuralMiles = 1.5m, RuralAir = 1.5m;
    private const decimal BaseTolerance = 0.02m, Tolerance = 0.01m;

    private static IEnumerable<(string Field, decimal Formula, decimal Published, decimal Tolerance)> Expected(AmbulanceRow row, Adjustments adjustments)
    {
        var (Urban, Rural, LowestQuartile) = (adjustments.Urban, adjustments.Rural, adjustments.LowestQuartile);
        if (row.BaseRate is not { } rate)
        {
            yield break;
        }

        switch (Kind(row.Code))
        {
            case AmbulanceKind.GroundBase when row is { RelativeValue: { } rvu, PracticeCostIndex: { } gpci }:
                var adjusted = rate * rvu * ((0.70m * gpci) + 0.30m);
                if (row.Urban is { } urban)
                {
                    yield return ("urban", adjusted * Urban, urban, BaseTolerance);
                }

                if (row.Rural is { } rural)
                {
                    yield return ("rural", adjusted * Rural, rural, BaseTolerance);
                    if (row.SuperRural is { } lowest)
                    {
                        yield return ("super rural", rural * LowestQuartile, lowest, Tolerance);
                    }
                }

                break;
            case AmbulanceKind.GroundMileage:
                if (row.Urban is { } urbanMile)
                {
                    yield return ("urban", rate * Urban, urbanMile, Tolerance);
                }

                if (row.Rural is { } ruralMile)
                {
                    yield return ("rural", rate * Rural, ruralMile, Tolerance);
                    if (row.FirstMiles is { } first)
                    {
                        yield return ("rural miles 1 to 17", ruralMile * RuralMiles, first, Tolerance);
                    }
                }

                break;
            case AmbulanceKind.AirBase when row.PracticeCostIndex is { } index:
                var air = rate * (row.RelativeValue ?? 1) * ((0.50m * index) + 0.50m);
                if (row.Urban is { } urbanAir)
                {
                    yield return ("urban", air, urbanAir, BaseTolerance);
                }

                if (row.Rural is { } ruralAir)
                {
                    yield return ("rural", air * RuralAir, ruralAir, BaseTolerance);
                }

                break;
            case AmbulanceKind.AirMileage:
                if (row.Urban is { } urbanAirMile)
                {
                    yield return ("urban", rate, urbanAirMile, Tolerance);
                }

                if (row.Rural is { } ruralAirMile)
                {
                    yield return ("rural", rate * RuralAir, ruralAirMile, Tolerance);
                }

                break;
        }
    }

    private static AmbulanceKind Kind(string code) => code switch
    {
        "A0425" => AmbulanceKind.GroundMileage,
        "A0426" or "A0427" or "A0428" or "A0429" or "A0432" or "A0433" or "A0434" => AmbulanceKind.GroundBase,
        "A0430" or "A0431" => AmbulanceKind.AirBase,
        "A0435" or "A0436" => AmbulanceKind.AirMileage,
        _ => AmbulanceKind.Other,
    };

    private enum AmbulanceKind
    {
        Other,
        GroundBase,
        GroundMileage,
        AirBase,
        AirMileage,
    }
}

/// <summary>A staged locality anesthesia conversion factor row.</summary>
internal sealed record AnesthesiaRow(
    string Contractor,
    string Locality,
    decimal ConversionFactor,
    decimal QpConversionFactor,
    decimal? WorkGpci,
    decimal? PeGpci,
    decimal? MpGpci);

/// <summary>The work, practice expense and malpractice shares of a year's anesthesia factors.</summary>
internal sealed record AnesthesiaShares(decimal Work, decimal Pe, decimal Mp);

/// <summary>A staged ambulance fee schedule row.</summary>
internal sealed record AmbulanceRow(
    string Contractor,
    string Locality,
    string Code,
    decimal? RelativeValue,
    decimal? PracticeCostIndex,
    decimal? BaseRate,
    decimal? Urban,
    decimal? Rural,
    decimal? SuperRural,
    decimal? FirstMiles);
