using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// A Medicare contractor's own amounts for a service whose payment status leaves the price to it (PS-09): for a
/// participating provider, one who does not participate, and the limiting charge.
/// </summary>
/// <param name="Facility">The amount for a facility setting, which the contractor lists apart.</param>
/// <param name="CappedAtOpps">The contractor capped the technical component at the OPPS amount.</param>
public sealed record ContractorFee(decimal Par, decimal Nonpar, decimal LimitingCharge, bool Facility, bool CappedAtOpps, FileRow Row);

/// <summary>One release of a contractor's fees, by contractor, locality, code and modifier.</summary>
public sealed class ContractorFees
{
    /// <summary>The note on a row for the facility setting.</summary>
    public const string FacilityNote = "facility";

    /// <summary>The note on a technical component the contractor capped at the OPPS amount.</summary>
    public const string OppsCapNote = "opps_cap";

    private readonly FrozenDictionary<(string Contractor, string Locality, string Code, string Modifier, bool Facility), ContractorFee> _fees;
    private readonly FrozenSet<(string Contractor, string Locality)> _places;

    /// <param name="rows">The rows as loaded; a note is none, facility or opps_cap.</param>
    public ContractorFees(IEnumerable<(string Contractor, string Locality, string Code, string Modifier, string Note, decimal Par, decimal Nonpar, decimal LimitingCharge, FileRow Row)> rows)
    {
        // A row without the facility note is for every other setting; the load allows one of each (migration 0035).
        _fees = rows.ToFrozenDictionary(
            r => (r.Contractor, r.Locality, r.Code, r.Modifier, r.Note == FacilityNote),
            r => new ContractorFee(r.Par, r.Nonpar, r.LimitingCharge, r.Note == FacilityNote, r.Note == OppsCapNote, r.Row));
        _places = _fees.Keys.Select(k => (k.Contractor, k.Locality)).ToFrozenSet();
    }

    /// <summary>Whether it has fees for the contractor and locality.</summary>
    public bool Covers(Place place) => _places.Contains((place.Contractor, place.Locality));

    /// <summary>The fee for a setting: in a facility, the facility row where there is one.</summary>
    public ContractorFee? Find(Place place, string code, string modifier, bool facility) =>
        (facility ? _fees.GetValueOrDefault((place.Contractor, place.Locality, code, modifier, true)) : null)
        ?? _fees.GetValueOrDefault((place.Contractor, place.Locality, code, modifier, false));

    /// <summary>Whether the facility setting has an amount of its own.</summary>
    public bool HasFacilityFee(Place place, string code, string modifier) => _fees.ContainsKey((place.Contractor, place.Locality, code, modifier, true));
}
