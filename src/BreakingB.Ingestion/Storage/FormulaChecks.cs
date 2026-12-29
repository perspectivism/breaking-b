using System.Globalization;
using System.Text.RegularExpressions;
using BreakingB.Engine;
using BreakingB.Ingestion.Reading;
using Dapper;
using Npgsql;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// Recomputes amounts CMS publishes ready-made from the inputs printed beside them, and compares (ING-05). Breaking B prices
/// from the published amounts; a row the formula does not reproduce points to a misread column, a damaged file or a
/// change in CMS's method, which a person should look at before the release is used.
/// </summary>
internal static partial class FormulaChecks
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
            return [Anesthesia([.. rows], shares, National(factors, "conversion_factor"), National(factors, "qp_conversion_factor"))];
        }

        if (tables.FirstOrDefault(t => t.Target.Table == "rate_vaccine_administration") is { } administration)
        {
            var rows = await connection.QueryAsync<VaccineAdministrationRow>(
                $"SELECT contractor, locality, code, gaf, rate FROM {administration.Name} ORDER BY contractor, locality, code");
            return [VaccineAdministration([.. rows])];
        }

        if (tables.FirstOrDefault(t => t.Target.Table == "yearly_value") is { } yearly)
        {
            var results = new List<CheckResult>();
            foreach (var row in await connection.QueryAsync<YearlyRow>($"SELECT name, amount, mileage, personnel FROM {yearly.Name}"))
            {
                var loaded = await connection.QueryFirstOrDefaultAsync<(DateOnly From, decimal Amount)?>(
                    """
                    SELECT lower(r.service_dates), v.amount FROM ref.yearly_value v JOIN release.active_releases() r ON r.id = v.release_id
                    WHERE v.name = @Name AND lower(r.service_dates) < @From ORDER BY lower(r.service_dates) DESC, r.listed DESC LIMIT 1
                    """,
                    new { row.Name, dates.From });
                results.Add(Yearly(row, dates.From, loaded));
            }

            return results;
        }

        return [];
    }

    // The deductible rose or fell by at most 15 percent a year from 2008 to 2027, and the laboratory rate per mile by 7 from
    // 2017 to 2026.
    private const decimal MostChangeInAYear = 0.25m;

    /// <summary>
    /// An amount read from the document that sets it for a year (ADR 0078): the laboratory rate per mile is the sum of the two
    /// parts printed beside it, to within the cent they are rounded by; the Part B deductible is in whole dollars (Social
    /// Security Act 1833(b)); it is what Breaking B already has for the year, where it has one; and it has not moved from the
    /// latest earlier year's by more than a misread amount would. Anything else is for a person to read.
    /// </summary>
    /// <param name="loaded">The latest earlier year's amount read from such a document, if any.</param>
    public static CheckResult Yearly(YearlyRow row, DateOnly from, (DateOnly From, decimal Amount)? loaded)
    {
        var name = $"yearly_value: {row.Name}";
        var known = Policy.BuiltIn.Parameters.Where(p => p.Name == row.Name).ToList();
        if (row is { Mileage: { } mileage, Personnel: { } personnel } && Math.Abs(mileage + personnel - row.Amount) > 0.01m)
        {
            return Failed($"The document's total, ${row.Amount:0.00##}, is not the sum of its parts, ${mileage:0.00##} and ${personnel:0.00##}.");
        }

        if (row.Name == Policy.Deductible && row.Amount != decimal.Truncate(row.Amount))
        {
            return Failed($"The document states ${row.Amount:0.00##}, and the deductible is in whole dollars.");
        }

        var same = known.FirstOrDefault(p => p.AppliesOn(from));
        if (same is not null && same.Value != row.Amount)
        {
            return Failed($"The document states ${row.Amount:0.00##}, and Breaking B has ${same.Value:0.00##} for {from.Year} from {same.Source.Title}.");
        }

        var before = known.Where(p => p.From < from).Select(p => (p.From, Amount: p.Value)).Concat(loaded is { } l ? [l] : []).OrderBy(p => p.From).LastOrDefault();
        if (before.Amount == 0)
        {
            return Failed($"Breaking B has no {row.Name} for an earlier year to compare ${row.Amount:0.00##} with.");
        }

        var most = (decimal)Math.Pow(1 + (double)MostChangeInAYear, from.Year - before.From.Year);
        return row.Amount > before.Amount * most || row.Amount < before.Amount / most
            ? Failed($"The document states ${row.Amount:0.00##} for {from.Year}, too far from ${before.Amount:0.00##} in {before.From.Year}.")
            : new CheckResult(name, true, string.Create(CultureInfo.InvariantCulture,
                $"${row.Amount:0.00##} for {from.Year}, after ${before.Amount:0.00##} in {before.From.Year}{(same is null ? "" : ", as Breaking B already has")}."));

        CheckResult Failed(FormattableString why) => new(name, false, FormattableString.Invariant(why));
    }

    /// <summary>
    /// The locality rates for giving a vaccine: the year's national amount times the locality's geographic adjustment
    /// factor (42 CFR 410.152(h)(4)(ii)), rounded to the cent, as the 2026 and 2027 files bear out on all 109 rows. Every
    /// row of a code must fit one national amount within its rounding, which a misread column does not.
    /// </summary>
    public static CheckResult VaccineAdministration(IReadOnlyList<VaccineAdministrationRow> rows)
    {
        var outliers = rows.GroupBy(r => r.Code, StringComparer.Ordinal)
            .SelectMany(g => Fit([.. g.Select(r => (r.Contractor, r.Locality, r.Gaf, r.Rate))]).Outliers)
            .ToList();
        return new CheckResult(
            "rate_vaccine_administration: formula",
            outliers.Count == 0,
            outliers.Count == 0
                ? $"Every one of {rows.Count} rates fits one national amount for its code times the locality's geographic adjustment factor."
                : $"{outliers.Count} of {rows.Count} rates do not fit the national amount the code's other rates share, such as {string.Join("; ", outliers.Take(3))}.");
    }

    /// <summary>
    /// The locality anesthesia conversion factors: the national factor times the sum of each share times its GPCI, rounded
    /// to the cent, as the file's second sheet states and as the 2026 and 2027 files bear out on all 109 rows. Every row
    /// must fit one national factor within its rounding, which a misread column, a wrong share or a row computed another
    /// way does not, and that factor must be the one the column's name states. Without the shares, the two factors of a
    /// row must still be one adjustment apart from the two national ones, which swapped columns are not.
    /// </summary>
    /// <param name="standard">The national factor the first column's name states.</param>
    /// <param name="qualifying">The one the name of the column for qualifying APM participants states.</param>
    public static CheckResult Anesthesia(IReadOnlyList<AnesthesiaRow> rows, IReadOnlyList<AnesthesiaShares> shares, decimal? standard, decimal? qualifying)
    {
        const string Name = "anesthesia_conversion: formula";
        if (standard is not { } first || qualifying is not { } second)
        {
            return new CheckResult(Name, false, "A factor column's name states no national factor, so nothing shows that the two columns are not swapped.");
        }

        var apart = rows.Where(r => !SameAdjustment(r, first, second)).ToList();
        if (apart.Count > 0)
        {
            return new CheckResult(Name, false, string.Create(CultureInfo.InvariantCulture,
                $"{apart.Count} of {rows.Count} localities have factors that do not follow the national factors in their columns' names, {first} and {second} for qualifying APM participants, such as {string.Join("; ", apart.Take(3).Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Contractor} {r.Locality}: {r.ConversionFactor:0.00} and {r.QpConversionFactor:0.00}")))}."));
        }

        const string Follow = "The factors follow the national factors in their columns' names.";
        if (shares is not [var share])
        {
            return new CheckResult(Name, true, shares.Count == 0
                ? $"{Follow} The release has no shares sheet of its own, so they were not recomputed."
                : $"{Follow} The shares sheet has {shares.Count} rows, so they were not recomputed.");
        }

        if (rows.Count == 0 || rows.Any(r => r.WorkGpci is null || r.PeGpci is null || r.MpGpci is null))
        {
            return new CheckResult(Name, true, $"{Follow} Some localities have no GPCIs, so they were not recomputed.");
        }

        var columns = new[]
        {
            (Label: "factors", Stated: first, Fit: Fit(rows, share, r => r.ConversionFactor)),
            (Label: "factors for qualifying APM participants", Stated: second, Fit: Fit(rows, share, r => r.QpConversionFactor)),
        };
        if (columns.Where(c => c.Fit.Outliers.Count > 0).ToList() is { Count: > 0 } failed)
        {
            return new CheckResult(Name, false, string.Join(" ", failed.Select(f => string.Create(CultureInfo.InvariantCulture,
                $"{f.Fit.Outliers.Count} of {rows.Count} {f.Label} do not fit the national factor of about {f.Fit.National:0.0000} that the others share, such as {string.Join("; ", f.Fit.Outliers.Take(3))}."))));
        }

        if (columns.Where(c => c.Stated < c.Fit.Low - StatedRounding || c.Stated > c.Fit.High + StatedRounding).ToList() is { Count: > 0 } other)
        {
            return new CheckResult(Name, false, string.Join(" ", other.Select(c => string.Create(CultureInfo.InvariantCulture,
                $"The {c.Label} fit a national factor between {c.Fit.Low:0.0000} and {c.Fit.High:0.0000}, not the {c.Stated} their column's name states."))));
        }

        var (standardFit, qualifyingFit) = (columns[0].Fit, columns[1].Fit);
        return new CheckResult(Name, true, string.Create(CultureInfo.InvariantCulture,
            $"All {rows.Count} localities fit the national factors in their columns' names: {first}, between {standardFit.Low:0.0000} and {standardFit.High:0.0000}, and {second}, between {qualifyingFit.Low:0.0000} and {qualifyingFit.High:0.0000}, for qualifying APM participants."));
    }

    // The names give the national factor to at least four decimals.
    private const decimal StatedRounding = 0.00005m;

    private static decimal? National(StagingTable factors, string field) =>
        factors.PublishedName(field) is { } name && Stated().Match(name) is { Success: true } match ? decimal.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    [GeneratedRegex(@" of (\d{1,4}\.\d{4,8})\s*$")]
    private static partial Regex Stated();

    // Whether one locality adjustment gives both factors from the national ones, each rounded to the cent.
    private static bool SameAdjustment(AnesthesiaRow row, decimal standard, decimal qualifying)
    {
        var (low, high) = Allowed(row.ConversionFactor, standard);
        var (qualifyingLow, qualifyingHigh) = Allowed(row.QpConversionFactor, qualifying);
        return Math.Max(low, qualifyingLow) < Math.Min(high, qualifyingHigh);

        static (decimal, decimal) Allowed(decimal factor, decimal national) =>
            ((factor - 0.005m) / (national + StatedRounding), (factor + 0.005m) / (national - StatedRounding));
    }

    /// <summary>
    /// The national factor the rows share, and the rows that do not fit it. A factor published to the cent allows any
    /// national factor within half a cent of it, divided by the locality's adjustment. Half a cent up is the next cent's, so
    /// two rows whose ranges only touch share none. When the rows allow none in common, the median row's is taken, and the
    /// rows that do not allow it are named.
    /// </summary>
    private static (decimal National, decimal Low, decimal High, List<string> Outliers) Fit(IReadOnlyList<AnesthesiaRow> rows, AnesthesiaShares share, Func<AnesthesiaRow, decimal> factor) =>
        Fit([.. rows.Select(r => (r.Contractor, r.Locality, (share.Work * r.WorkGpci!.Value) + (share.Pe * r.PeGpci!.Value) + (share.Mp * r.MpGpci!.Value), factor(r)))]);

    private static (decimal National, decimal Low, decimal High, List<string> Outliers) Fit(IReadOnlyList<(string Contractor, string Locality, decimal Adjustment, decimal Amount)> rows)
    {
        var spans = rows.Select(r => (Row: r, Low: (r.Amount - 0.005m) / r.Adjustment, High: (r.Amount + 0.005m) / r.Adjustment)).ToList();
        var low = spans.Max(s => s.Low);
        var high = spans.Min(s => s.High);
        var national = low < high ? (low + high) / 2 : spans.Select(s => (s.Low + s.High) / 2).Order().ElementAt(spans.Count / 2);
        var outliers = spans.Where(s => national < s.Low || national >= s.High)
            .Select(s => string.Create(CultureInfo.InvariantCulture,
                $"{s.Row.Contractor} {s.Row.Locality}: {s.Row.Amount:0.00}, formula {Math.Round(national * s.Row.Adjustment, 2, MidpointRounding.AwayFromZero):0.00}"))
            .ToList();
        return (national, low, high, outliers);
    }

    /// <summary>
    /// The ambulance fee schedule (Medicare Claims Processing Manual, chapter 15, 20.1.4; 42 CFR 414.610(c)). Ground base
    /// rate: the base rate times the relative value, 70 percent of it adjusted by the practice expense GPCI; air base rate:
    /// 50 percent adjusted. Mileage is not adjusted. The temporary increases of 2 percent (urban) and 3 percent (rural) for
    /// ground services, and 22.6 percent on the rural ground base rate in the lowest quartile, are in the published
    /// amounts; rural ground miles 1 to 17 are 1.5 times the rural mileage, and a rural air transport 1.5 times urban.
    /// Only a ground base rate has an amount for the lowest quartile, and only ground mileage one for miles 1 to 17, which
    /// the files repeat as the rural amount on air rows; any other amount in those columns fails the check.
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

            foreach (var (field, published) in Unexpected(row))
            {
                count++;
                misses.Add(string.Create(CultureInfo.InvariantCulture, $"{row.Contractor} {row.Locality} {row.Code} {field}: {published:0.00}, where the fee schedule has no amount"));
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

    // Amounts in columns that do not apply to the row's kind of service, and every amount of a code the formula does not cover.
    private static IEnumerable<(string Field, decimal Published)> Unexpected(AmbulanceRow row)
    {
        var kind = Kind(row.Code);
        (string, decimal?)[] fields =
        [
            ("urban", kind == AmbulanceKind.Other ? row.Urban : null),
            ("rural", kind == AmbulanceKind.Other ? row.Rural : null),
            ("super rural", AmbulanceSystem.HasSuperRuralRate(row.Code) && row.Rural is not null ? null : row.SuperRural),
            ("rural miles 1 to 17", kind is AmbulanceKind.Other or AmbulanceKind.GroundBase || row.Rural is null ? row.FirstMiles : null),
        ];
        return fields.Where(f => f.Item2 is not null).Select(f => (f.Item1, f.Item2!.Value));
    }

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
                    if (row.FirstMiles is { } repeated)
                    {
                        yield return ("rural miles 1 to 17", air * RuralAir, repeated, BaseTolerance);
                    }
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
                    if (row.FirstMiles is { } repeatedMile)
                    {
                        yield return ("rural miles 1 to 17", rate * RuralAir, repeatedMile, Tolerance);
                    }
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

/// <summary>A staged rate for giving a vaccine.</summary>
internal sealed record VaccineAdministrationRow(string Contractor, string Locality, string Code, decimal Gaf, decimal Rate);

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

/// <summary>An amount a document sets for a year, and the parts it is the sum of, where it has them.</summary>
internal sealed record YearlyRow(string Name, decimal Amount, decimal? Mileage, decimal? Personnel);
