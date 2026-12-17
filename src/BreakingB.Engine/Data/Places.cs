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
    /// <param name="extended">For those that do, every known four digits, in any order, with the row that lists them.</param>
    public Places(IEnumerable<(string Zip, Place Place, bool Split, FileRow Row)> zips, IEnumerable<(string Zip, string PlusFour, Place Place, FileRow Row)> extended)
    {
        _zips = zips.ToFrozenDictionary(z => z.Zip, z => (z.Place, z.Split, z.Row));
        var found = new Dictionary<string, SplitZip>();
        foreach (var (zip, plusFour, place, row) in extended)
        {
            if (!found.TryGetValue(zip, out var entry))
            {
                found[zip] = entry = new SplitZip();
            }

            entry.Add(ushort.Parse(plusFour, NumberStyles.None, CultureInfo.InvariantCulture), place, row);
        }

        foreach (var entry in found.Values)
        {
            entry.Seal();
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

    /// <summary>
    /// The exact locality, for the physician fee schedule and anesthesia, with the row that gives it: the ZIP code's own,
    /// or for one that spans localities, the row of its nine digits. A ZIP code in one locality ignores the other four digits.
    /// </summary>
    public (PlaceOutcome Outcome, Place? Place, FileRow? Row) Find(string zip, string? plusFour = null)
    {
        if (!_zips.TryGetValue(zip, out var found))
        {
            return (PlaceOutcome.Unknown, null, null);
        }

        if (!found.Split)
        {
            return (PlaceOutcome.Found, found.Place, found.Row);
        }

        if (plusFour is null)
        {
            return (PlaceOutcome.NeedsPlusFour, null, null);
        }

        return plusFour.Length == 4 && ushort.TryParse(plusFour, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && _extended.GetValueOrDefault(zip)?.Find(number) is var (place, row)
            ? (PlaceOutcome.Found, place, row)
            : (PlaceOutcome.UnknownPlusFour, null, null);
    }

    // CMS lists over a million ZIP+4 codes, but few places and files for each ZIP code: sorted four digits, with a byte for
    // the place, a byte for the file and the row's number, about 8 bytes each.
    private sealed class SplitZip
    {
        private readonly List<Place> _places = [];
        private readonly List<SourceFile> _files = [];
        private List<(ushort PlusFour, byte Place, byte File, int Number)>? _adding = [];
        private ushort[] _plusFours = [];
        private byte[] _placeOf = [];
        private byte[] _fileOf = [];
        private int[] _numbers = [];

        public void Add(ushort plusFour, Place place, FileRow row) =>
            _adding!.Add((plusFour, IndexOf(_places, place), IndexOf(_files, row.File), row.Number));

        public void Seal()
        {
            var sorted = _adding!.OrderBy(a => a.PlusFour).ToArray();
            (_plusFours, _placeOf, _fileOf, _numbers) = ([.. sorted.Select(a => a.PlusFour)], [.. sorted.Select(a => a.Place)], [.. sorted.Select(a => a.File)], [.. sorted.Select(a => a.Number)]);
            _adding = null;
        }

        public (Place Place, FileRow Row)? Find(ushort plusFour) =>
            Array.BinarySearch(_plusFours, plusFour) is >= 0 and var at ? (_places[_placeOf[at]], new FileRow(_files[_fileOf[at]], _numbers[at])) : null;

        private static byte IndexOf<T>(List<T> known, T item)
        {
            var i = known.IndexOf(item);
            if (i < 0)
            {
                known.Add(item);
                i = known.Count - 1;
            }

            return checked((byte)i);
        }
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
