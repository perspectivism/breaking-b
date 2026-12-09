using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>What a ZIP code decides. <see cref="State"/> is its postal abbreviation; <see cref="Area"/> is for ambulances: urban, rural or super rural.</summary>
public sealed record Place(string State, string Contractor, string Locality, string Area);

public enum PlaceOutcome
{
    Found,

    /// <summary>The ZIP code spans localities, so the four digits after it are needed.</summary>
    NeedsPlusFour,

    /// <summary>CMS lists the ZIP code, but not with those four digits.</summary>
    UnknownPlusFour,

    /// <summary>CMS does not list the ZIP code. Nothing nearby is used instead.</summary>
    Unknown,
}

/// <summary>The localities of one ZIP code release (GEO-01).</summary>
public sealed class Places
{
    private readonly FrozenDictionary<string, (Place Place, bool Split, FileRow Row)> _zips;
    private readonly FrozenDictionary<string, SplitZip> _extended;

    /// <param name="zips">Every ZIP code, and whether it spans localities.</param>
    /// <param name="extended">For those that do, every known four digits, in any order.</param>
    public Places(IEnumerable<(string Zip, Place Place, bool Split, FileRow Row)> zips, IEnumerable<(string Zip, string PlusFour, Place Place)> extended)
    {
        _zips = zips.ToFrozenDictionary(z => z.Zip, z => (z.Place, z.Split, z.Row));
        var found = new Dictionary<string, SplitZip>();
        foreach (var (zip, plusFour, place) in extended)
        {
            if (!found.TryGetValue(zip, out var entry))
            {
                found[zip] = entry = new SplitZip();
            }

            entry.Add(int.Parse(plusFour, NumberStyles.None, CultureInfo.InvariantCulture), place);
        }

        _extended = found.ToFrozenDictionary();
    }

    /// <summary>
    /// By five digits alone, as Medicare prices ambulance and everything else that is neither on the
    /// physician fee schedule nor anesthesia (Claims Processing Manual, chapter 1, 10.1.1, and chapter 15, 20.1.5).
    /// </summary>
    public Place? FindByFiveDigits(string zip) => _zips.TryGetValue(zip, out var found) ? found.Place : null;

    /// <summary>Where the files list a ZIP code that <see cref="FindByFiveDigits"/> finds.</summary>
    public FileRow RowOf(string zip) => _zips[zip].Row;

    /// <summary>The exact locality, for the physician fee schedule and anesthesia. A ZIP code in one locality ignores the other four digits.</summary>
    public (PlaceOutcome Outcome, Place? Place) Find(string zip, string? plusFour = null)
    {
        if (!_zips.TryGetValue(zip, out var found))
        {
            return (PlaceOutcome.Unknown, null);
        }

        if (!found.Split)
        {
            return (PlaceOutcome.Found, found.Place);
        }

        if (plusFour is null)
        {
            return (PlaceOutcome.NeedsPlusFour, null);
        }

        return plusFour.Length == 4 && int.TryParse(plusFour, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && _extended.GetValueOrDefault(zip)?.Find(number) is { } place
            ? (PlaceOutcome.Found, place)
            : (PlaceOutcome.UnknownPlusFour, null);
    }

    // CMS lists over a million ZIP+4 codes, but few places for each ZIP code: a byte each will do.
    private sealed class SplitZip
    {
        private readonly byte[] _index = new byte[10_000];
        private readonly List<Place> _places = [];

        public void Add(int plusFour, Place place)
        {
            var i = _places.IndexOf(place);
            if (i < 0)
            {
                _places.Add(place);
                i = _places.Count - 1;
            }

            _index[plusFour] = checked((byte)(i + 1));
        }

        public Place? Find(int plusFour) => _index[plusFour] is > 0 and var i ? _places[i - 1] : null;
    }
}

/// <summary>A former competitive bidding area.</summary>
public sealed record EquipmentArea(string Name, string FullName);

/// <summary>The ZIP codes of one equipment release that have their own prices (GEO-02).</summary>
public sealed class EquipmentAreas(IEnumerable<(string Zip, FileRow Row)> rural, IEnumerable<(string Zip, EquipmentArea Area, FileRow Row)> areas)
{
    private readonly FrozenDictionary<string, FileRow> _rural = rural.ToFrozenDictionary(r => r.Zip, r => r.Row);
    private readonly FrozenDictionary<string, (EquipmentArea Area, FileRow Row)> _areas = areas.ToFrozenDictionary(a => a.Zip, a => (a.Area, a.Row));

    /// <summary>Where the files list the ZIP code as rural, if they do.</summary>
    public FileRow? Rural(string zip) => _rural.TryGetValue(zip, out var row) ? row : null;

    public (EquipmentArea Area, FileRow Row)? FormerBiddingArea(string zip) => _areas.TryGetValue(zip, out var found) ? found : null;
}
