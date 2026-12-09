namespace BreakingB.Engine;

/// <param name="Dates">The dates of service it is for.</param>
public sealed record LeftOutRelease(string Name, DateOnly FirstObserved, DateRange Dates);

/// <summary>Everything the engine prices with. It never changes.</summary>
public sealed record Snapshot
{
    /// <summary>The bundle it holds; null when it holds what was published by <see cref="Cutoff"/>.</summary>
    public long? Bundle { get; init; }

    /// <summary>The day by which its releases were published, when the caller set one (ING-19).</summary>
    public DateOnly? Cutoff { get; init; }

    /// <summary>The releases that may have been published by <see cref="Cutoff"/>, though nothing shows it.</summary>
    public IReadOnlyList<LeftOutRelease> LeftOut { get; init; } = [];

    /// <summary>The first day anything in it was published, when <see cref="Cutoff"/> is before that.</summary>
    public DateOnly? FirstPublished { get; init; }

    public Dataset<CodeSet> Codes { get; init; } = new("hcpcs", "HCPCS codes", []);

    public Dataset<Places> Places { get; init; } = new("zip-locality", "ZIP codes", []);

    public Dataset<AmbulanceRates> Ambulance { get; init; } = new("ambulance", "Ambulance fee schedule", []);

    public Dataset<DrugRelease> Drugs { get; init; } = new("part-b-drugs", "Part B drug payment limits", []);

    public Dataset<EquipmentRelease> Equipment { get; init; } = new("dmepos", "Equipment fee schedule", []);

    public Policy Policy { get; init; } = Policy.BuiltIn;

    /// <summary>The datasets whose latest update is held, and since when.</summary>
    public IReadOnlyDictionary<string, DateOnly> Held { get; init; } = new Dictionary<string, DateOnly>();

    /// <summary>The days on which something in it changes.</summary>
    internal IEnumerable<DateOnly> Changes => [.. Codes.Changes, .. Places.Changes, .. Ambulance.Changes, .. Drugs.Changes, .. Equipment.Changes, .. Policy.Changes];

    /// <summary>Why a dataset does not price a day.</summary>
    /// <summary>The place a five-digit ZIP code decides on a day, or why there is none (GEO-04). Nothing nearby is used instead.</summary>
    public (Place? Place, Reason? Reason) Locate(string zip, DateOnly day) =>
        Places.On(day) is not { } places ? (null, Missing(Places, day))
        : places.Data.FindByFiveDigits(zip) is { } place ? (place, null)
        : (null, new Reason(ReasonCodes.ZipUnknown, ("zip", zip), ("date", Reason.Day(day)), ("field", "zip")));

    internal Reason Missing<T>(Dataset<T> dataset, DateOnly day) =>
        Held.TryGetValue(dataset.Id, out var since) && dataset.Releases.SelectMany(r => r.Serves).All(s => s.Until <= day)
            ? new Reason(ReasonCodes.SourceHeld, ("source", dataset.Title), ("since", Reason.Day(since)))
            : new Reason(ReasonCodes.NoDataForDate, ("source", dataset.Title), ("date", Reason.Day(day)));
}
