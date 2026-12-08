namespace BreakingB.Admin;

/// <summary>When data is checked, downloaded and published, and who may load it (ING-07, ING-22, ING-23).</summary>
public sealed record IngestionSettings
{
    public const string Key = "ingestion";

    // Drug prices move more than the rest. From April 2023 to October 2026, up to 2.8 percent of the
    // limits in a quarter more than doubled or halved, and up to 11 percent moved over 25 percent.
    private static readonly Dictionary<string, PublicationBounds> MeasuredBounds = new()
    {
        ["part-b-drugs"] = new PublicationBounds { ExtremeShare = 4, LargeChangeShare = 15 },
    };

    public TimeSpan CheckEvery { get; init; } = TimeSpan.FromHours(24);

    public bool AutoDownload { get; init; } = true;

    /// <summary>Whether a release that passes every check is published without asking.</summary>
    public bool AutoPublish { get; init; } = true;

    /// <summary>Calendar years loaded before the current one.</summary>
    public int YearsBack { get; init; }

    /// <summary>Whether a mapping pack that passes every check is applied without asking (ING-15).</summary>
    public bool ApplyMappingPacks { get; init; }

    public bool UserLoads { get; init; } = true;

    /// <summary>How many calendar years back users may load; null is no limit.</summary>
    public int? UserLoadYearsBack { get; init; }

    /// <summary>The application identities that may load data.</summary>
    public IReadOnlyList<string> LoadingApplications { get; init; } = [];

    public PublicationBounds Bounds { get; init; } = new();

    public IReadOnlyDictionary<string, DatasetSettings> Datasets { get; init; } = new Dictionary<string, DatasetSettings>();

    /// <summary>The settings of one dataset, with its overrides.</summary>
    public DatasetSettings For(string dataset)
    {
        var own = Datasets.GetValueOrDefault(dataset) ?? new DatasetSettings();
        return own with
        {
            AutoPublish = own.AutoPublish ?? AutoPublish,
            Bounds = own.Bounds ?? MeasuredBounds.GetValueOrDefault(dataset) ?? Bounds,
            YearsBack = own.YearsBack ?? YearsBack,
        };
    }

    /// <summary>What is wrong with the values, or null.</summary>
    public string? Problem()
    {
        if (CheckEvery < TimeSpan.FromHours(1) || CheckEvery > TimeSpan.FromDays(31))
        {
            return "Check between every hour and every 31 days.";
        }

        if (YearsBack < 0 || UserLoadYearsBack < 0 || Datasets.Values.Any(d => d.YearsBack < 0))
        {
            return "Years cannot be negative.";
        }

        return Datasets.Values.Select(d => d.Bounds).OfType<PublicationBounds>().Append(Bounds).All(b => b.AreValid)
            ? null
            : "Percentages must be positive, and the ratio above 1.";
    }
}

public sealed record DatasetSettings
{
    /// <summary>Whether scheduled checks skip the dataset.</summary>
    public bool Paused { get; init; }

    public bool? AutoPublish { get; init; }

    public int? YearsBack { get; init; }

    public PublicationBounds? Bounds { get; init; }
}

/// <summary>How far a release may move from the one before it and still publish by itself (ING-13).</summary>
public sealed record PublicationBounds
{
    public decimal RowChangePercent { get; init; } = 10;

    public decimal ExtremeRatio { get; init; } = 2;

    /// <summary>The percentage of amounts that may grow or shrink by more than <see cref="ExtremeRatio"/>.</summary>
    public decimal ExtremeShare { get; init; }

    public decimal LargeChangePercent { get; init; } = 25;

    /// <summary>The percentage of amounts that may move more than <see cref="LargeChangePercent"/>.</summary>
    public decimal LargeChangeShare { get; init; } = 5;

    internal bool AreValid => RowChangePercent > 0 && ExtremeRatio > 1 && ExtremeShare >= 0 && LargeChangePercent > 0 && LargeChangeShare > 0;
}
