using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>A locality's rate for giving a vaccine, with the geographic adjustment factor CMS used.</summary>
public sealed record VaccineAdministrationRate(decimal Rate, decimal Factor, FileRow Row);

/// <summary>One year's vaccine administration rates, by contractor, locality and code (PS-VAX).</summary>
public sealed class VaccineAdministrationRates(IEnumerable<(string Contractor, string Locality, string Code, VaccineAdministrationRate Rate)> rates)
{
    private readonly FrozenDictionary<(string, string, string), VaccineAdministrationRate> _rates = rates.ToFrozenDictionary(r => (r.Contractor, r.Locality, r.Code), r => r.Rate);

    public VaccineAdministrationRate? Find(Place place, string code) => _rates.GetValueOrDefault((place.Contractor, place.Locality, code));

    /// <summary>The codes it has rates for.</summary>
    public FrozenSet<string> Codes { get; } = rates.Select(r => r.Code).ToFrozenSet(StringComparer.Ordinal);
}
