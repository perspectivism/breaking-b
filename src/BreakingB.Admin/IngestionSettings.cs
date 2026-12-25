using System.ComponentModel;

namespace BreakingB.Admin;

/// <summary>When data is checked, downloaded and published, and who may load it (ING-07, ING-22, ING-23).</summary>
[Description("When CMS data is checked, downloaded and published, and who may load it (ING-07, ING-13, ING-15, ING-22, ING-23).")]
public sealed record IngestionSettings
{
    public const string Key = "ingestion";

    // Hospital and surgical center rates move a little every quarter: from April to October 2026, up to 0.9 percent of
    // them more than doubled or halved, mostly drugs and new services.
    // The payment rule's addenda change once a year, so they move more than a quarter's file: from the 2026 final rule to
    // the 2027 one, up to 3.5 percent of a table's amounts more than doubled or halved.
    // Drug prices move more than the rest. From April 2023 to October 2026, up to 2.8 percent of the
    // limits in a quarter more than doubled or halved, and up to 11 percent moved over 25 percent.
    // Only the shares are measured; the limits an Admin sets on the Settings page apply to these datasets too.
    private static readonly Dictionary<string, PublicationBounds> MeasuredBounds = new()
    {
        ["asc"] = new PublicationBounds { ExtremeShare = 2 },
        ["opps"] = new PublicationBounds { ExtremeShare = 2 },
        ["opps-apc"] = new PublicationBounds { ExtremeShare = 2 },
        ["opps-rule"] = new PublicationBounds { ExtremeShare = 5 },
        ["part-b-drugs"] = new PublicationBounds { ExtremeShare = 4, LargeChangeShare = 15 },
    };

    [Description("How often each dataset is checked, as days.hours:minutes:seconds, from 1 to 744 hours (31 days).")]
    public TimeSpan CheckEvery { get; init; } = TimeSpan.FromHours(24);

    [Description("Whether a new release is downloaded when it is found.")]
    public bool AutoDownload { get; init; } = true;

    /// <summary>Whether a release that passes every check is published without asking.</summary>
    [Description("Whether a release that passes every check is published without asking.")]
    public bool AutoPublish { get; init; } = true;

    /// <summary>Calendar years loaded before the current one.</summary>
    [Description("Calendar years loaded before the current one, from 0 to 3, after the current one's files. Claims are filed within a year of the date of service (42 CFR 424.44(a)(1)); older years load on demand.")]
    public int YearsBack { get; init; } = 1;

    /// <summary>Whether a mapping pack that passes every check is applied without asking (ING-15).</summary>
    [Description("Whether a mapping pack's definitions are used without an Admin's approval.")]
    public bool ApplyMappingPacks { get; init; }

    [Description("Whether signed-in users may load releases from the catalog.")]
    public bool UserLoads { get; init; } = true;

    /// <summary>How many calendar years back users may load; null is no limit.</summary>
    [Description("How many calendar years back users may load, from 0; empty is no limit.")]
    public int? UserLoadYearsBack { get; init; }

    /// <summary>The application identities that may load data.</summary>
    [Description("Object IDs of application identities that may load releases. Kept trimmed and in lower case.")]
    public IReadOnlyList<string> LoadingApplications { get; init; } = [];

    [Description("How far a release may differ from the one before it before the difference is a warning or critical. A release is published either way.")]
    public PublicationBounds Bounds { get; init; } = new();

    [Description("Settings of one dataset, by its ID, that replace the ones above.")]
    public IReadOnlyDictionary<string, DatasetSettings> Datasets { get; init; } = new Dictionary<string, DatasetSettings>();

    /// <summary>The settings of one dataset, with its overrides.</summary>
    public DatasetSettings For(string dataset)
    {
        var own = Datasets.GetValueOrDefault(dataset) ?? new DatasetSettings();
        return own with
        {
            AutoPublish = own.AutoPublish ?? AutoPublish,
            Bounds = own.Bounds ?? (MeasuredBounds.TryGetValue(dataset, out var measured)
                ? measured with { RowChangePercent = Bounds.RowChangePercent, LargeChangePercent = Bounds.LargeChangePercent }
                : Bounds),
            YearsBack = own.YearsBack ?? YearsBack,
        };
    }

    /// <summary>The values as they are kept: object IDs trimmed and in lower case.</summary>
    public IngestionSettings Normalized() => this with { LoadingApplications = SettingsLimits.ObjectIds(LoadingApplications) };

    /// <summary>What is wrong with the values, or null. Checked when saved, never when read, so a value saved before a limit changed still reads.</summary>
    public string? Problem()
    {
        if (!SettingsLimits.Of("checkEveryHours").AllowsWithin((decimal)CheckEvery.TotalHours))
        {
            return SettingsLimits.Of("checkEveryHours").Message;
        }

        if (Datasets.Values.Select(d => d.YearsBack).OfType<int>().Prepend(YearsBack).Select(y => SettingsLimits.Problem("yearsBack", y)).FirstOrDefault(p => p is not null) is { } years)
        {
            return years;
        }

        if (UserLoadYearsBack is { } back && SettingsLimits.Problem("userLoadYearsBack", back) is { } user)
        {
            return user;
        }

        return SettingsLimits.ObjectIdProblem(LoadingApplications)
            ?? Datasets.Values.Select(d => d.Bounds).OfType<PublicationBounds>().Prepend(Bounds).Select(b => b.Problem()).FirstOrDefault(p => p is not null);
    }
}

public sealed record DatasetSettings
{
    /// <summary>Whether scheduled checks skip the dataset.</summary>
    [Description("Whether scheduled checks skip the dataset.")]
    public bool Paused { get; init; }

    [Description("As above, for this dataset.")]
    public bool? AutoPublish { get; init; }

    [Description("As above, for this dataset.")]
    public int? YearsBack { get; init; }

    [Description("As above, for this dataset. Some have limits of their own, measured on past releases: an extreme share of 2 for hospital outpatient and surgical center rates, 5 for the hospital outpatient rule, and 4 for Part B drugs, whose large-change share is 15.")]
    public PublicationBounds? Bounds { get; init; }
}

/// <summary>
/// How far a release may move from the one before it before the change is reported as a warning or as critical (ING-13,
/// ADR 0060). Removing more than half of a table's rows is always critical.
/// </summary>
public sealed record PublicationBounds
{
    [Description("The percentage of rows that may be removed before it is a warning. Added rows are only reported.")]
    public decimal RowChangePercent { get; init; } = 10;

    [Description("How many times larger or smaller an amount must become to count as extreme; above 1.")]
    public decimal ExtremeRatio { get; init; } = 2;

    /// <summary>The percentage of amounts that may grow or shrink by more than <see cref="ExtremeRatio"/>.</summary>
    [Description("The percentage of amounts that may change by more than the extreme ratio before it is critical.")]
    public decimal ExtremeShare { get; init; }

    [Description("The percentage by which an amount must move to count as a large change.")]
    public decimal LargeChangePercent { get; init; } = 25;

    /// <summary>The percentage of amounts that may move more than <see cref="LargeChangePercent"/>.</summary>
    [Description("The percentage of amounts that may make a large change before it is a warning.")]
    public decimal LargeChangeShare { get; init; } = 5;

    internal string? Problem() =>
        SettingsLimits.Problem("rowChangePercent", RowChangePercent)
        ?? SettingsLimits.Problem("extremeRatio", ExtremeRatio)
        ?? SettingsLimits.Problem("extremeShare", ExtremeShare)
        ?? SettingsLimits.Problem("largeChangePercent", LargeChangePercent)
        ?? SettingsLimits.Problem("largeChangeShare", LargeChangeShare);
}
