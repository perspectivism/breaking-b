namespace BreakingB.Engine;

/// <summary>One table's file in a release, as the provenance store knows it.</summary>
public sealed record SourceFile(Guid Artifact, string Table, string Member);

/// <summary>A record's place: its number in its file, from 1 (EXP-03).</summary>
public readonly record struct FileRow(SourceFile File, int Number);

/// <summary>Days from the first up to, not including, the second.</summary>
public readonly record struct DateRange(DateOnly From, DateOnly Until)
{
    public bool Contains(DateOnly day) => From <= day && day < Until;
}

/// <summary>A release in a bundle, with what was read from it.</summary>
/// <param name="Serves">The dates of service it prices.</param>
public sealed record Served<T>(Guid Release, string Name, IReadOnlyList<DateRange> Serves, T Data);

/// <summary>A release's name and dates, whatever was read from it.</summary>
public sealed record LoadedRelease(Guid Release, string Name, IReadOnlyList<DateRange> Serves);

/// <summary>A dataset's ID, title and releases, whatever its type.</summary>
public sealed record LoadedDataset(string Id, string Title, IReadOnlyList<LoadedRelease> Releases);

/// <summary>The releases of one dataset in a bundle. No two price the same date, except parts of one whole.</summary>
/// <param name="Title">What a person would call it.</param>
public sealed record Dataset<T>(string Id, string Title, IReadOnlyList<Served<T>> Releases)
{
    /// <summary>The release that prices the date, if one is loaded.</summary>
    public Served<T>? On(DateOnly day) => Releases.FirstOrDefault(r => r.Serves.Any(s => s.Contains(day)));

    /// <summary>The last release that prices only dates before the date; null when there is none.</summary>
    public Served<T>? Before(DateOnly day) => Releases.Where(r => r.Serves.Any(s => s.Until <= day)).MaxBy(r => r.Serves.Where(s => s.Until <= day).Max(s => s.Until));

    /// <summary>For a dataset published in parts that price together, every part that prices the date.</summary>
    public IReadOnlyList<Served<T>> AllOn(DateOnly day) => [.. Releases.Where(r => r.Serves.Any(s => s.Contains(day)))];

    /// <summary>Where a value in the release comes from, with the dates it is effective around the day priced (EXP-03).</summary>
    public RowSource Source(Served<T> release, FileRow row, string field, DateOnly day) =>
        new(Id, release.Release, release.Name, row, field)
        {
            Title = Title,
            Effective = Effective(release, day),
        };

    /// <summary>A rate taken from the release (EXP-09): CMS's, or a Medicare contractor's (PS-09).</summary>
    public RateSource Rate(Served<T> release, DateOnly day, RateOrigin origin = RateOrigin.CmsDataset) =>
        new(origin, Id, release.Name, true) { Title = Title, Effective = Effective(release, day) };

    /// <summary>Its ID, title and releases, without what was read from them.</summary>
    public LoadedDataset Loaded => new(Id, Title, [.. Releases.Select(r => new LoadedRelease(r.Release, r.Name, r.Serves))]);

    /// <summary>The days from which another release, or none, prices.</summary>
    public IEnumerable<DateOnly> Changes => Releases.SelectMany(r => r.Serves).SelectMany(s => new[] { s.From, s.Until });

    private static DateRange? Effective(Served<T> release, DateOnly day) =>
        release.Serves.Where(s => s.Contains(day)).Select(s => (DateRange?)s).FirstOrDefault();
}
