using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>A code's bilateral kind, which the code editor takes from the physician fee schedule (IOCE specification, 5.3.1).</summary>
public enum BilateralKind
{
    /// <summary>Not a bilateral procedure.</summary>
    None,

    /// <summary>Bilateral when billed with the bilateral modifier.</summary>
    Conditional,

    /// <summary>Bilateral when billed with the bilateral modifier, each side paid in full.</summary>
    Independent,

    /// <summary>Bilateral in itself: the code covers both sides, so it is discounted like any other procedure.</summary>
    Inherent,
}

/// <summary>A code's row in the code editor's files, for the versions it applies to.</summary>
/// <param name="TerminatedDevice">A device-intensive procedure whose termination takes the device offset first.</param>
public sealed record EditorCode(int From, int To, BilateralKind Bilateral, bool TerminatedDevice, FileRow Row)
{
    /// <summary>A CT scan modifier CT lowers the payment of (IOCE specification, 5.19.1).</summary>
    public bool CtScan { get; init; }

    /// <summary>An X-ray modifiers FX and FY lower the payment of (5.19.2, 5.19.3).</summary>
    public bool XRay { get; init; }

    /// <summary>Paid in full at a nonexcepted off-campus department: excluded by code, or a preventive service (under 5.24.1).</summary>
    public bool OffCampusInFull { get; init; }

    /// <summary>Paid through another APC at a nonexcepted off-campus department (under 5.24.1).</summary>
    public bool OtherOffCampusApc { get; init; }
}

/// <summary>A modifier's row in the code editor's files, for the versions it applies to.</summary>
/// <param name="NonDiscount">The modifier excludes a line from the multiple procedure discount.</param>
public sealed record EditorModifier(int From, int To, bool NonDiscount, FileRow Row);

/// <summary>A code editor version and the days it applies to (IOCE specification, 3.1).</summary>
public sealed record EditorVersion(int Version, DateOnly From, DateOnly To, string Name);

/// <summary>
/// One release of the Integrated Outpatient Code Editor's quarterly data files (open item 93): the rows of every version
/// it lists, each found by the version that applies on the date of service.
/// </summary>
/// <param name="Filtered">Whether the release was loaded without its Level I rows (CPT-09).</param>
public sealed record CodeEditorData(IReadOnlyList<EditorVersion> Versions, FrozenDictionary<string, EditorCode[]> Codes, FrozenDictionary<string, EditorModifier[]> Modifiers, bool Filtered)
{
    /// <summary>
    /// Whether it was read with the lists of codes the imaging and off-campus modifiers apply to; a release loaded by an
    /// earlier version of Breaking B is without them until it is read again.
    /// </summary>
    public bool ReadsModifierLists { get; init; } = true;

    /// <summary>The version that applies on the day, if the release lists one.</summary>
    public EditorVersion? Version(DateOnly day) => Versions.FirstOrDefault(v => v.From <= day && day <= v.To);

    /// <summary>The code's row for the day; null when the editor does not list the code then.</summary>
    public EditorCode? Code(string code, DateOnly day) =>
        Version(day) is { } version && Codes.TryGetValue(code, out var rows) ? rows.FirstOrDefault(r => r.From <= version.Version && version.Version <= r.To) : null;

    /// <summary>The modifier's row for the day; null when the editor does not list the modifier then.</summary>
    public EditorModifier? Modifier(string modifier, DateOnly day) =>
        Version(day) is { } version && Modifiers.TryGetValue(modifier, out var rows) ? rows.FirstOrDefault(r => r.From <= version.Version && version.Version <= r.To) : null;
}
