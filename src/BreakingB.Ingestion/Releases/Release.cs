namespace BreakingB.Ingestion.Releases;

/// <summary>A release's record (ING-06).</summary>
public sealed class Release
{
    public Guid Id { get; init; }

    public required string DatasetId { get; init; }

    public required string Name { get; init; }

    public int Revision { get; init; }

    public required string Status { get; init; }

    public string? HeldReason { get; init; }

    public string? HeldDetail { get; init; }

    public int Year { get; init; }

    public int? Month { get; init; }

    public int? StatedYear { get; init; }

    /// <summary>For a replacing release, the day its page says it takes effect, within the period its link names (ING-22).</summary>
    public DateOnly? StartsOn { get; init; }

    /// <summary>How it ranks among releases that replace the one for the same period; 0 for none.</summary>
    public int Replaces { get; init; }

    public DateOnly? PublisherDate { get; init; }

    public required string LandingUrl { get; init; }

    public required string Link { get; init; }

    public string? FileUrl { get; init; }

    public bool NeedsLicense { get; init; }

    public int? DefinitionVersion { get; init; }

    public Guid? DuplicateOf { get; init; }
}

/// <summary>A file of a release, as retrieved.</summary>
public sealed class Artifact
{
    public Guid Id { get; init; }

    public required string Sha256 { get; init; }

    public string? FilteredSha256 { get; init; }

    public string? Etag { get; init; }

    public DateTime? LastModified { get; init; }

    public DateTime RetrievedAt { get; init; }

    /// <summary>How many rows with a dental code the file has, once its filtered copy is written (CPT-11).</summary>
    public int? DentalRows { get; init; }

    /// <summary>Whether the filtered copy keeps the dental rows, as it does while the ADA license holds (CPT-11).</summary>
    public bool FilteredDental { get; init; }

    /// <summary>Whether the rows published from the file include its dental rows (CPT-11).</summary>
    public bool DentalPublished { get; init; }

    /// <summary>Whether the rows published from the file include its descriptions of Level I codes (CPT-02).</summary>
    public bool LevelOneDescriptions { get; init; }

    /// <summary>The archived copy.</summary>
    public string ArchivedSha256 => FilteredSha256 ?? Sha256;
}

public static class ReleaseStatus
{
    public const string Discovered = "discovered";
    public const string Downloaded = "downloaded";
    public const string Parsed = "parsed";
    public const string Validated = "validated";
    public const string Staged = "staged";
    public const string Published = "published";
    public const string Held = "held";
    public const string Rejected = "rejected";
    public const string RolledBack = "rolled_back";
}

public static class HeldReason
{
    /// <summary>Publication waits for an Admin.</summary>
    public const string Approval = "approval";

    /// <summary>Something went wrong that is not known to be the file's fault. Every check tries again.</summary>
    public const string Error = "error";

    /// <summary>The file is missing, wrong or unreadable.</summary>
    public const string File = "file";

    public const string Layout = "layout";

    /// <summary>Nobody has accepted the license text its page shows, or a license was withdrawn while it loaded.</summary>
    public const string License = "license";

    /// <summary>Its link has no form Breaking B knows (ING-21).</summary>
    public const string Link = "link";

    public const string Terms = "terms";

    public const string Validation = "validation";
}

/// <summary>An Admin's approval, of one file and of the checks it had failed by one step of its release.</summary>
internal sealed record Approval(string Sha256, long ReviewedEvent);

/// <summary>Stops a load: the release waits at the stage, for the reason.</summary>
internal sealed class HoldException(string stage, string reason, string detail) : Exception(detail)
{
    public string Stage { get; } = stage;

    public string Reason { get; } = reason;
}
