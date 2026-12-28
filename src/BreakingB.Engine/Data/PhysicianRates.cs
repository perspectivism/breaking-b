using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// The three relative value units the OPPS imaging cap is calculated with (Deficit Reduction Act of 2005, section
/// 5102(b)); all zero for a service without a cap.
/// </summary>
public sealed record OppsValues(decimal PeNonfacility, decimal PeFacility, decimal Malpractice)
{
    public bool Caps => PeNonfacility > 0 || PeFacility > 0 || Malpractice > 0;
}

/// <summary>
/// One code and modifier of the relative value file, with the indicators as published (RVU<yy><L>.pdf). The
/// conversion factor and imaging-cap values are those for clinicians who are not qualifying APM participants.
/// </summary>
public sealed record PhysicianRate
{
    public required string Status { get; init; }

    /// <summary>
    /// Whether the contractor sets the amount: status C, or status R without relative values, which CMS's file layout says
    /// the contractor prices if the service is covered (RVU27A.pdf) and for which the national payment amount file has no row.
    /// </summary>
    public bool ContractorPriced => Status == "C" || (Status == "R" && Work == 0 && PeNonfacility == 0 && PeFacility == 0 && Malpractice == 0);

    public required decimal Work { get; init; }

    public required decimal PeNonfacility { get; init; }

    /// <summary>"Rarely or never performed" outside a facility.</summary>
    public required bool NonfacilityNa { get; init; }

    public required decimal PeFacility { get; init; }

    /// <summary>"Rarely or never performed" in a facility.</summary>
    public required bool FacilityNa { get; init; }

    public required decimal Malpractice { get; init; }

    public required string Pctc { get; init; }

    public required string GlobalDays { get; init; }

    /// <summary>
    /// The shares of the global surgical package for preoperative, intraoperative and postoperative care (chapter 12,
    /// 40.4); null for rows loaded before they were read.
    /// </summary>
    public GlobalShares? Shares { get; init; }

    public required string MultipleProcedure { get; init; }

    public required string Bilateral { get; init; }

    public required string Assistant { get; init; }

    public required string CoSurgeons { get; init; }

    public required string Team { get; init; }

    public string? EndoscopyBase { get; init; }

    public required string ImagingFamily { get; init; }

    public required decimal ConversionFactor { get; init; }

    public required OppsValues Opps { get; init; }

    public required FileRow Row { get; init; }
}

/// <summary>The shares of a global surgical package, as fractions: all zero where split care does not apply.</summary>
public sealed record GlobalShares(decimal Preoperative, decimal Intraoperative, decimal Postoperative);

/// <summary>For qualifying APM participants (ADJ-10): their conversion factor and imaging-cap values.</summary>
public sealed record QpRate(decimal ConversionFactor, OppsValues Opps, FileRow Row);

/// <summary>A locality's Geographic Practice Cost Indices.</summary>
public sealed record Gpci(decimal Work, decimal PracticeExpense, decimal Malpractice, FileRow Row);

/// <summary>One physician fee schedule release: relative values, the factors for qualifying participants, and indices.</summary>
public sealed class PhysicianRelease(
    IEnumerable<(string Code, string Modifier, PhysicianRate Rate)> rates,
    IEnumerable<(string Code, string Modifier, QpRate Rate)> qualifying,
    IEnumerable<(string Contractor, string Locality, Gpci Gpci)> indices)
{
    private readonly FrozenDictionary<(string, string), PhysicianRate> _rates = rates.ToFrozenDictionary(r => (r.Code, r.Modifier), r => r.Rate);
    private readonly FrozenDictionary<(string, string), QpRate> _qualifying = qualifying.ToFrozenDictionary(r => (r.Code, r.Modifier), r => r.Rate);
    private readonly FrozenDictionary<(string, string), Gpci> _indices = indices.ToFrozenDictionary(g => (g.Contractor, g.Locality), g => g.Gpci);

    private FrozenSet<string>? _codes;
    private FrozenDictionary<string, string>? _professional;
    private FrozenDictionary<string, (string Code, PhysicianRate Rate)>? _technical;

    /// <summary>Every code with a row, with any modifier.</summary>
    public FrozenSet<string> Codes => _codes ??= _rates.Keys.Select(k => k.Item1).ToFrozenSet();

    /// <summary>A modifier is empty for the global service.</summary>
    public PhysicianRate? Find(string code, string modifier = "") => _rates.GetValueOrDefault((code, modifier));

    /// <summary>
    /// The modifier of the professional component's row: for a code with both components (PC/TC indicator 1), the one beside
    /// the technical component's. Null when the release has none, as when it was loaded without its Level I rows.
    /// </summary>
    public string? Professional(string code) =>
        (_professional ??= _rates.Where(r => r.Key.Item2 is not ("" or PhysicianSystem.TechnicalComponent) && r.Value.Pctc == "1")
            .GroupBy(r => r.Key.Item1, r => r.Key.Item2).Where(g => g.Count() == 1).ToFrozenDictionary(g => g.Key, g => g.Single()))
        .GetValueOrDefault(code);

    /// <summary>
    /// The technical-only code (PC/TC indicator 3) of a test billed whole by a code of its own (indicator 4), when it has
    /// exactly one. The file does not name it, but lists a test's component codes right after it, and "the total RVUs for
    /// global procedure only codes equals the sum of the total RVUs for the professional and technical components only
    /// codes combined" (RVU27A.pdf): so it is taken from the codes that follow only when each of their relative values
    /// adds up to the test's. Null when they do not, or when the test has several technical codes.
    /// </summary>
    public (string Code, PhysicianRate Rate)? TechnicalOnly(string code) =>
        (_technical ??= Split().ToFrozenDictionary(t => t.Whole, t => t.Technical)).TryGetValue(code, out var technical) ? technical : null;

    private IEnumerable<(string Whole, (string Code, PhysicianRate Rate) Technical)> Split()
    {
        var rows = _rates.Where(r => r.Key.Item2.Length == 0).Select(r => (Code: r.Key.Item1, Rate: r.Value)).OrderBy(r => r.Rate.Row.Number).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            var (code, whole) = rows[i];
            // Rows without values, which the contractor prices, would add up to anything.
            if (whole.Pctc != "4" || whole.ContractorPriced)
            {
                continue;
            }

            var parts = rows.Skip(i + 1).TakeWhile(r => r.Rate.Pctc is "2" or "3" && r.Rate.Row.File == whole.Row.File && r.Rate.Row.Number > whole.Row.Number).ToList();
            var count = Enumerable.Range(2, Math.Max(parts.Count - 1, 0)).FirstOrDefault(n => AddUp(whole, parts.Take(n)));
            var technical = parts.Take(count).Where(p => p.Rate.Pctc == "3").ToList();
            if (technical.Count == 1)
            {
                yield return (code, technical[0]);
            }
        }

        static bool AddUp(PhysicianRate whole, IEnumerable<(string Code, PhysicianRate Rate)> parts)
        {
            var rates = parts.Select(p => p.Rate).ToList();
            return rates.Sum(r => r.Work) == whole.Work && rates.Sum(r => r.PeNonfacility) == whole.PeNonfacility
                && rates.Sum(r => r.PeFacility) == whole.PeFacility && rates.Sum(r => r.Malpractice) == whole.Malpractice;
        }
    }

    public QpRate? Qualifying(string code, string modifier = "") => _qualifying.GetValueOrDefault((code, modifier));

    /// <summary>Whether the release has values for qualifying APM participants: CMS's do from 2026 (ADJ-10).</summary>
    public bool HasQualifying => _qualifying.Count > 0;

    public Gpci? Indices(Place place) => _indices.GetValueOrDefault((place.Contractor, place.Locality));

    /// <summary>Every locality, for a national amount.</summary>
    public IEnumerable<Gpci> AllIndices => _indices.Values;

    /// <summary>Every contractor and locality with indices.</summary>
    public IEnumerable<(string Contractor, string Locality)> Localities => _indices.Keys;
}

/// <summary>A locality's anesthesia conversion factors.</summary>
/// <param name="Qualifying">For qualifying APM participants; null in a year without a separate factor for them.</param>
public sealed record AnesthesiaFactor(decimal Standard, decimal? Qualifying, FileRow Row);

/// <summary>One year's anesthesia conversion factors, by contractor and locality.</summary>
public sealed class AnesthesiaFactors(IEnumerable<(string Contractor, string Locality, AnesthesiaFactor Factor)> factors)
{
    private readonly FrozenDictionary<(string, string), AnesthesiaFactor> _factors = factors.ToFrozenDictionary(f => (f.Contractor, f.Locality), f => f.Factor);

    /// <summary>Whether the year has separate factors for qualifying APM participants.</summary>
    public bool HasQualifying { get; } = factors.Any(f => f.Factor.Qualifying is not null);

    public AnesthesiaFactor? Find(Place place) => _factors.GetValueOrDefault((place.Contractor, place.Locality));
}

/// <summary>The base units of each anesthesia code.</summary>
public sealed class BaseUnits(IEnumerable<(string Code, decimal Units, FileRow Row)> units)
{
    private readonly FrozenDictionary<string, (decimal Units, FileRow Row)> _units = units.ToFrozenDictionary(u => u.Code, u => (u.Units, u.Row));

    public (decimal Units, FileRow Row)? Find(string code) => _units.TryGetValue(code, out var found) ? found : null;
}
