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

    /// <summary>Medicare pays it in full, without the deductible (5.11; payment adjustment flag 9).</summary>
    public bool NoCostSharing { get; init; }

    /// <summary>Never packaged into a comprehensive APC (5.6.3).</summary>
    public bool OutsideComprehensive { get; init; }

    /// <summary>Planning and preparation for cranial radiosurgery, not packaged into its comprehensive APC (5.6.3).</summary>
    public bool RadiosurgeryPlanning { get; init; }

    /// <summary>Packaged into critical care (5.4).</summary>
    public bool CriticalCareAncillary { get; init; }

    /// <summary>Packaged with a service with status indicator S, T or V (5.4.1).</summary>
    public bool StvPackaged { get; init; }

    /// <summary>An inpatient-only procedure that is a separate procedure: only its line is rejected beside another procedure (edit 45).</summary>
    public bool SeparateProcedure { get; init; }

    /// <summary>A service the physician fee schedule pays when a therapist provides it under a therapy plan (5.4).</summary>
    public bool TherapyConditional { get; init; }

    /// <summary>Advance care planning, which the physician fee schedule pays on the date of an annual wellness visit.</summary>
    public bool AdvanceCarePlanning { get; init; }

    /// <summary>An annual wellness visit.</summary>
    public bool AnnualWellnessVisit { get; init; }

    /// <summary>A software add-on code, denied without its primary procedure on the claim (edit 106).</summary>
    public bool SoftwareAddOn { get; init; }
}

/// <summary>A value the code editor's files give a code for a range of versions, such as its comprehensive rank.</summary>
public sealed record EditorValue(int From, int To, decimal Value, FileRow Row);

/// <summary>A procedure a software add-on code goes with, for a range of versions.</summary>
public sealed record EditorAddOn(int From, int To, string Primary, FileRow Row);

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

    /// <summary>
    /// Whether it was read with the lists packaging needs, such as what a comprehensive APC leaves out; a release loaded by
    /// an earlier version of Breaking B is without them until it is read again.
    /// </summary>
    public bool ReadsPackagingLists { get; init; } = true;

    /// <summary>The comprehensive procedures' ranks.</summary>
    public FrozenDictionary<string, EditorValue[]> Ranks { get; init; } = FrozenDictionary<string, EditorValue[]>.Empty;

    /// <summary>The device part of a device-intensive procedure's rate, in dollars.</summary>
    public FrozenDictionary<string, EditorValue[]> DeviceOffsets { get; init; } = FrozenDictionary<string, EditorValue[]>.Empty;

    /// <summary>The procedures each software add-on code goes with.</summary>
    public FrozenDictionary<string, EditorAddOn[]> SoftwareAddOns { get; init; } = FrozenDictionary<string, EditorAddOn[]>.Empty;

    /// <summary>The comprehensive procedure's rank for the day, if the editor gives one.</summary>
    public EditorValue? Rank(string code, DateOnly day) => On(Ranks, code, day);

    /// <summary>The device part of the procedure's rate for the day, in dollars, if the editor gives one.</summary>
    public EditorValue? DeviceOffset(string code, DateOnly day) => On(DeviceOffsets, code, day);

    /// <summary>The procedures a software add-on code goes with on the day.</summary>
    public IEnumerable<string> SoftwarePrimaries(string code, DateOnly day) =>
        Version(day) is { } version && SoftwareAddOns.TryGetValue(code, out var rows) ? rows.Where(r => r.From <= version.Version && version.Version <= r.To).Select(r => r.Primary) : [];

    private EditorValue? On(FrozenDictionary<string, EditorValue[]> values, string code, DateOnly day) =>
        Version(day) is { } version && values.TryGetValue(code, out var rows) ? rows.FirstOrDefault(r => r.From <= version.Version && version.Version <= r.To) : null;

    /// <summary>The version that applies on the day, if the release lists one.</summary>
    public EditorVersion? Version(DateOnly day) => Versions.FirstOrDefault(v => v.From <= day && day <= v.To);

    /// <summary>The code's row for the day; null when the editor does not list the code then.</summary>
    public EditorCode? Code(string code, DateOnly day) =>
        Version(day) is { } version && Codes.TryGetValue(code, out var rows) ? rows.FirstOrDefault(r => r.From <= version.Version && version.Version <= r.To) : null;

    /// <summary>The modifier's row for the day; null when the editor does not list the modifier then.</summary>
    public EditorModifier? Modifier(string modifier, DateOnly day) =>
        Version(day) is { } version && Modifiers.TryGetValue(modifier, out var rows) ? rows.FirstOrDefault(r => r.From <= version.Version && version.Version <= r.To) : null;
}
