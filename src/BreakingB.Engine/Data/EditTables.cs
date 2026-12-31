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

    /// <summary>A hospital's claims for outpatient services: tables of their own, applied within one claim (IOCE specification, 4.1).</summary>
    OutpatientHospital,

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
/// <param name="FirstListedIn">The earlier release whose file the row is of, when the edit was in that one already; null when it is the one asked.</param>
public sealed record PairEdit(string ColumnOne, string ColumnTwo, DateOnly Effective, DateOnly? Deletion, char Modifier, string Rationale, FileRow Row, string? FirstListedIn);

/// <summary>
/// One part of a quarter's PTP edits for a setting: one list of a <see cref="PairTable"/>, which the lists of the other
/// quarters share.
/// </summary>
/// <param name="list">Which of the table's lists.</param>
/// <param name="filtered">Whether the release was loaded without its Level I rows (CPT-09).</param>
public sealed class PairEdits(PairTable table, int list, bool filtered)
{
    /// <summary>The edits of one file.</summary>
    /// <param name="rows">Column one, column two, effective, deletion (none: still in effect), indicator, rationale and row number.</param>
    /// <param name="filtered">Whether the release was loaded without its Level I rows (CPT-09).</param>
    public PairEdits(SourceFile file, IEnumerable<(string One, string Two, DateOnly Effective, DateOnly? Deletion, char Modifier, string Rationale, int Row)> rows, bool filtered)
        : this(OneFile(file, rows), 1, filtered)
    {
    }

    public bool Filtered => filtered;

    /// <summary>The table it is a list of.</summary>
    public PairTable Table => table;

    /// <summary>The edit with column one <paramref name="one"/> and column two <paramref name="two"/> in effect on the day, if any.</summary>
    public PairEdit? Find(string one, string two, DateOnly day) => table.Find(list, one, two, day);

    private static PairTable OneFile(SourceFile file, IEnumerable<(string One, string Two, DateOnly Effective, DateOnly? Deletion, char Modifier, string Rationale, int Row)> rows)
    {
        var builder = new PairTable.Builder();
        var known = new Dictionary<PairTerms, int>();
        foreach (var r in rows)
        {
            var terms = new PairTerms(r.Effective, r.Deletion, r.Modifier, r.Rationale, 1, null);
            if (!known.TryGetValue(terms, out var index))
            {
                known[terms] = index = builder.Terms(terms);
            }

            builder.Add(r.One, r.Two, index, r.Row);
        }

        return new PairTable(new Dictionary<int, (SourceFile, string)> { [1] = (file, string.Empty) }, builder);
    }
}

/// <summary>What many PTP edits have in common: CMS changes a table once a quarter, with one of a few rationales.</summary>
/// <param name="ListedFrom">The first list that has the edit.</param>
/// <param name="ListedUntil">The first later list that does not; null while the last one loaded has it.</param>
public sealed record PairTerms(DateOnly Effective, DateOnly? Deletion, char Modifier, string Rationale, int ListedFrom, int? ListedUntil);

/// <summary>
/// The PTP edits of one part of CMS's table in every quarter loaded, held compactly: there are millions, and a quarter's are
/// nearly all the last one's again, so each is held once with the lists that have it (ADR 0086).
/// </summary>
public sealed class PairTable
{
    private readonly FrozenDictionary<string, ushort> _codes;
    private readonly PairTerms[] _terms;
    private readonly uint[] _pairs;
    private readonly int[] _termsOf;
    private readonly int[] _rows;
    private readonly IReadOnlyDictionary<int, (SourceFile File, string Release)> _lists;

    /// <param name="lists">Each list's file, and its release's name.</param>
    public PairTable(IReadOnlyDictionary<int, (SourceFile File, string Release)> lists, Builder rows)
    {
        _lists = lists;
        (_codes, _terms, _pairs, _termsOf, _rows) = rows.Sorted();
    }

    /// <summary>Takes the edits one at a time, so the rows are never all held as text.</summary>
    public sealed class Builder
    {
        private readonly Dictionary<string, ushort> _codes = [];
        private readonly List<PairTerms> _terms = [];
        private readonly List<(uint Pair, int Terms, int Row)> _edits = [];

        /// <summary>Takes what edits have in common, and gives the number to add them with.</summary>
        public int Terms(PairTerms terms)
        {
            _terms.Add(terms);
            return _terms.Count - 1;
        }

        public void Add(string one, string two, int terms, int row) => _edits.Add((Pair(Code(one), Code(two)), terms, row));

        internal (FrozenDictionary<string, ushort> Codes, PairTerms[] Terms, uint[] Pairs, int[] TermsOf, int[] Rows) Sorted()
        {
            _edits.Sort((a, b) => a.Pair != b.Pair ? a.Pair.CompareTo(b.Pair) : _terms[a.Terms].Effective.CompareTo(_terms[b.Terms].Effective));
            return (_codes.ToFrozenDictionary(), [.. _terms], [.. _edits.Select(e => e.Pair)], [.. _edits.Select(e => e.Terms)], [.. _edits.Select(e => e.Row)]);
        }

        // Two codes make one 32-bit key: CMS's tables name about 20,000, and there are fewer than 65,536 numbers.
        private ushort Code(string code)
        {
            if (!_codes.TryGetValue(code, out var index))
            {
                _codes[code] = index = _codes.Count <= ushort.MaxValue ? (ushort)_codes.Count : throw new InvalidDataException("Too many codes in the PTP edits.");
            }

            return index;
        }
    }

    /// <summary>How many edits it holds, for all its lists.</summary>
    public int Count => _pairs.Length;

    internal PairEdit? Find(int list, string one, string two, DateOnly day)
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

        for (; i < _pairs.Length && _pairs[i] == pair; i++)
        {
            var terms = _terms[_termsOf[i]];
            if (terms.Effective <= day && (terms.Deletion is not { } end || day < end) && terms.ListedFrom <= list && (terms.ListedUntil is not { } until || list < until))
            {
                var (file, release) = _lists[terms.ListedFrom];
                return new PairEdit(one, two, terms.Effective, terms.Deletion, terms.Modifier, terms.Rationale, new FileRow(file, _rows[i]), terms.ListedFrom == list ? null : release);
            }
        }

        return null;
    }

    private static uint Pair(ushort one, ushort two) => ((uint)one << 16) | two;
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
