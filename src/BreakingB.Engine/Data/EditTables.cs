using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>Which edit tables a claim is tested against (ENG-10): CMS publishes one set for each.</summary>
public enum EditSetting
{
    /// <summary>Claims to an A/B Medicare Administrative Contractor (MAC) from practitioners and suppliers.</summary>
    Practitioner,

    /// <summary>
    /// Claims from ambulatory surgical centers (ASCs): tested against the practitioner tables (NCCI Policy Manual,
    /// introduction; How to Use NCCI Tools), but another provider's than the practitioner's for the same procedure.
    /// </summary>
    AmbulatorySurgicalCenter,

    /// <summary>Claims to a Durable Medical Equipment (DME) MAC.</summary>
    Supplier,
}

/// <summary>A medically unlikely edit (MUE): the most units of a code for one patient from one provider.</summary>
/// <param name="Indicator">The MUE adjudication indicator: 1 per claim line; 2 (policy) and 3 (clinical) per date of service.</param>
public sealed record UnitLimit(decimal Units, int Indicator, string Rationale, FileRow Row)
{
    public bool PerDay => Indicator != 1;
}

/// <summary>One quarter's published MUEs for a setting. A code without one may have a confidential MUE.</summary>
/// <param name="Filtered">Whether the release was loaded without its Level I rows (CPT-09).</param>
public sealed record UnitLimits(FrozenDictionary<string, UnitLimit> Limits, bool Filtered)
{
    public UnitLimit? Find(string code) => Limits.GetValueOrDefault(code);
}

/// <summary>A procedure-to-procedure (PTP) edit in effect: the column two code is denied when reported with the column one code.</summary>
/// <param name="Modifier">The correct coding modifier indicator: 0 no modifier bypasses it, 1 an NCCI-associated modifier may, 9 not applicable.</param>
public sealed record PairEdit(string ColumnOne, string ColumnTwo, DateOnly Effective, DateOnly? Deletion, char Modifier, string Rationale, FileRow Row);

/// <summary>
/// One part of a quarter's PTP edits for a setting, held compactly: there are millions. Only the rows in effect on some
/// date the release prices are loaded.
/// </summary>
public sealed class PairEdits
{
    private readonly Dictionary<string, int> _codes;
    private readonly string[] _rationales;
    private readonly long[] _pairs;
    private readonly int[] _effective;
    private readonly int[] _deletion;
    private readonly byte[] _modifier;
    private readonly byte[] _rationale;
    private readonly int[] _rows;
    private readonly SourceFile _file;

    /// <param name="rows">Column one, column two, effective, deletion (none: still in effect), indicator, rationale and row number.</param>
    /// <param name="filtered">Whether the release was loaded without its Level I rows (CPT-09).</param>
    public PairEdits(SourceFile file, IEnumerable<(string One, string Two, DateOnly Effective, DateOnly? Deletion, char Modifier, string Rationale, int Row)> rows, bool filtered)
    {
        _file = file;
        Filtered = filtered;
        _codes = [];
        var rationales = new Dictionary<string, byte>();
        var list = new List<(long Pair, int Effective, int Deletion, byte Modifier, byte Rationale, int Row)>();
        foreach (var r in rows)
        {
            if (!rationales.TryGetValue(r.Rationale, out var rationale))
            {
                rationale = rationales.Count < byte.MaxValue ? (byte)rationales.Count : throw new InvalidDataException("Too many PTP rationales.");
                rationales[r.Rationale] = rationale;
            }

            list.Add((Pair(Code(r.One), Code(r.Two)), r.Effective.DayNumber, r.Deletion?.DayNumber ?? int.MaxValue, (byte)r.Modifier, rationale, r.Row));
        }

        list.Sort((a, b) => a.Pair != b.Pair ? a.Pair.CompareTo(b.Pair) : a.Effective.CompareTo(b.Effective));
        (_pairs, _effective, _deletion, _modifier, _rationale, _rows) =
            ([.. list.Select(x => x.Pair)], [.. list.Select(x => x.Effective)], [.. list.Select(x => x.Deletion)], [.. list.Select(x => x.Modifier)], [.. list.Select(x => x.Rationale)], [.. list.Select(x => x.Row)]);
        _rationales = [.. rationales.OrderBy(r => r.Value).Select(r => r.Key)];

        int Code(string code)
        {
            if (!_codes.TryGetValue(code, out var index))
            {
                _codes[code] = index = _codes.Count;
            }

            return index;
        }
    }

    public bool Filtered { get; }

    public int Count => _pairs.Length;

    /// <summary>The edit with column one <paramref name="one"/> and column two <paramref name="two"/> in effect on the day, if any.</summary>
    public PairEdit? Find(string one, string two, DateOnly day)
    {
        if (!_codes.TryGetValue(one, out var a) || !_codes.TryGetValue(two, out var b))
        {
            return null;
        }

        var pair = Pair(a, b);
        var i = Array.BinarySearch(_pairs, pair);
        if (i < 0)
        {
            return null;
        }

        while (i > 0 && _pairs[i - 1] == pair)
        {
            i--;
        }

        var number = day.DayNumber;
        for (; i < _pairs.Length && _pairs[i] == pair; i++)
        {
            if (_effective[i] <= number && number < _deletion[i])
            {
                return new PairEdit(
                    one, two, DateOnly.FromDayNumber(_effective[i]), _deletion[i] == int.MaxValue ? null : DateOnly.FromDayNumber(_deletion[i]),
                    (char)_modifier[i], _rationales[_rationale[i]], new FileRow(_file, _rows[i]));
            }
        }

        return null;
    }

    private static long Pair(int one, int two) => ((long)one << 32) | (uint)two;
}

/// <summary>An add-on code edit: the add-on code is paid only with one of its primary codes.</summary>
/// <param name="Type">1: the primary codes are all listed. 2: the contractor lists them. 3: some are listed, and the contractor may add others.</param>
/// <param name="Primary">A listed primary code; null where the contractor defines them.</param>
public sealed record AddOnEdit(int Type, string? Primary, DateOnly Effective, DateOnly? Deletion, FileRow Row)
{
    public bool InEffect(DateOnly day) => Effective <= day && (Deletion is not { } end || day < end);
}

/// <summary>One release of the add-on code edits.</summary>
/// <param name="Filtered">Whether the release was loaded without its Level I rows (CPT-09), which can take away an add-on code's primary codes.</param>
public sealed record AddOnEdits(FrozenDictionary<string, AddOnEdit[]> ByAddOn, bool Filtered)
{
    /// <summary>The add-on code's edits in effect on the day; none if it is not an add-on code then.</summary>
    public IReadOnlyList<AddOnEdit> On(string code, DateOnly day) => ByAddOn.TryGetValue(code, out var edits) ? [.. edits.Where(e => e.InEffect(day))] : [];
}
