using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>An ambulance amount as published, by where the patient is picked up.</summary>
/// <param name="SuperRural">Null where the rural amount applies.</param>
/// <param name="FirstMiles">For each of the first 17 miles of a rural ground trip.</param>
public sealed record AmbulanceRate(decimal? Urban, decimal? Rural, decimal? SuperRural, decimal? FirstMiles, FileRow Row);

/// <summary>The amounts of one ambulance release.</summary>
public sealed class AmbulanceRates(IEnumerable<(string Contractor, string Locality, string Code, AmbulanceRate Rate)> rates)
{
    private readonly FrozenDictionary<(string, string, string), AmbulanceRate> _rates = rates.ToFrozenDictionary(r => (r.Contractor, r.Locality, r.Code), r => r.Rate);

    private FrozenSet<string>? _codes;

    public FrozenSet<string> Codes => _codes ??= _rates.Keys.Select(k => k.Item3).ToFrozenSet();

    public AmbulanceRate? Find(Place place, string code) => _rates.GetValueOrDefault((place.Contractor, place.Locality, code));
}
