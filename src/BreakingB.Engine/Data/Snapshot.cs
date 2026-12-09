namespace BreakingB.Engine;

/// <summary>Everything the engine prices with. It never changes.</summary>
public sealed record Snapshot
{
    /// <summary>The bundle it holds; null when it holds what was published by <see cref="Cutoff"/>.</summary>
    public long? Bundle { get; init; }

    /// <summary>The day by which its releases were published, when the caller set one (ING-19).</summary>
    public DateOnly? Cutoff { get; init; }

    /// <summary>What <see cref="Cutoff"/> left out or cannot establish.</summary>
    public IReadOnlyList<Reason> CutoffNotes { get; init; } = [];

    public Dataset<CodeSet> Codes { get; init; } = new("hcpcs", "HCPCS codes", []);

    public Dataset<Places> Places { get; init; } = new("zip-locality", "ZIP codes", []);

    public Dataset<EquipmentRelease> Equipment { get; init; } = new("dmepos", "Equipment fee schedule", []);

    public Policy Policy { get; init; } = Policy.BuiltIn;

    /// <summary>The datasets whose latest update is held, and since when.</summary>
    public IReadOnlyDictionary<string, DateOnly> Held { get; init; } = new Dictionary<string, DateOnly>();

    /// <summary>The days on which something in it changes.</summary>
    internal IEnumerable<DateOnly> Changes => [.. Codes.Changes, .. Places.Changes, .. Equipment.Changes, .. Policy.Changes];

    /// <summary>Why a dataset does not price a day.</summary>
    internal Reason Missing<T>(Dataset<T> dataset, DateOnly day) =>
        Held.TryGetValue(dataset.Id, out var since) && dataset.Releases.SelectMany(r => r.Serves).All(s => s.Until <= day)
            ? new Reason(ReasonCodes.SourceHeld, ("source", dataset.Title), ("since", Reason.Day(since)))
            : new Reason(ReasonCodes.NoDataForDate, ("source", dataset.Title), ("date", Reason.Day(day)));
}
