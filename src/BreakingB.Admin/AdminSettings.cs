using System.ComponentModel;

namespace BreakingB.Admin;

/// <summary>How long bulk jobs and their results are kept (ADM-09).</summary>
[Description("How long bulk jobs and their results are kept (ADM-09).")]
public sealed record RetentionSettings
{
    public const string Key = "retention";

    [Description("Hours a bulk job and its results are kept, from 1 to 720.")]
    public int BulkJobHours { get; init; } = 24;

    public string? Problem() => BulkJobHours is < 1 or > 720 ? "Keep bulk jobs between 1 and 720 hours." : null;
}

/// <summary>What CPT content this instance uses, and the channels that serve it (CPT-01 to CPT-03, CPT-10).</summary>
[Description("What Current Procedural Terminology (CPT) content this instance uses, and where it is served (CPT-01 to CPT-03, CPT-10). Only the CPT content page changes it, and an import never does.")]
public sealed record CptSettings
{
    public const string Key = "cpt";

    public const string None = "none";
    public const string Download = "download";
    public const string Upload = "upload";

    [Description("none, download (codes from CMS files) or upload (also an Admin's own descriptions). Changed on the CPT content page, under an accepted license.")]
    public string Mode { get; init; } = None;

    [Description("Where Level I content is served.")]
    public CptChannels Channels { get; init; } = new();

    public string? Problem() => Mode is None or Download or Upload ? null : "The CPT content mode is none, download or upload.";
}

/// <summary>Where Level I content may be served, each off until an Admin turns it on (CPT-10).</summary>
public sealed record CptChannels
{
    [Description("In the web app.")]
    public bool Web { get; init; }

    [Description("To other REST clients.")]
    public bool Rest { get; init; }

    [Description("In bulk results and exports.")]
    public bool Exports { get; init; }

    [Description("As downloads of original licensed files.")]
    public bool ArchivedFiles { get; init; }

    [Description("To MCP clients; also needs the attestation for AI use on MCP.")]
    public bool Mcp { get; init; }

    /// <summary>The channels that are on, by their JSON names.</summary>
    public IReadOnlyList<string> Names() =>
        [.. new (bool On, string Name)[] { (ArchivedFiles, "archivedFiles"), (Exports, "exports"), (Mcp, "mcp"), (Rest, "rest"), (Web, "web") }.Where(c => c.On).Select(c => c.Name)];
}

/// <summary>Whether AI features and web lookup are on (ADM-10); off until an Admin turns them on.</summary>
[Description("Whether artificial intelligence (AI) features and web lookup are on (ADM-10).")]
public sealed record AiSettings
{
    public const string Key = "ai";

    [Description("Whether AI features are on. Needs a Foundry endpoint.")]
    public bool Enabled { get; init; }

    [Description("Whether AI may look up missing codes and published rates on the web. Not available in this version: it comes with its search tool and that tool's data-handling and cost terms (AI-04).")]
    public bool WebLookup { get; init; }

    [Description("The most output tokens one AI request may use, from 100 to 16,000 (ADM-11).")]
    public int MaxOutputTokens { get; init; } = 1500;

    [Description("Web lookup requests one batch may send, from 1 to 500.")]
    public int BatchRequests { get; init; } = 20;

    [Description("Web lookup requests a day, across every user and client, from 1 to 100,000. The day starts at 00:00 Coordinated Universal Time (UTC).")]
    public int DailyRequests { get; init; } = 100;

    [Description("Billable searches after which a batch starts no more requests, when the search backend reports them. Soft: requests already sent can pass it.")]
    public int BatchSearches { get; init; } = 60;

    [Description("Billable searches after which no more web lookups start that day, when the search backend reports them. Soft, like the batch threshold.")]
    public int DailySearches { get; init; } = 300;

    [Description("Object IDs of application identities that may run paid web lookups (IAM-02).")]
    public IReadOnlyList<string> LookupApplications { get; init; } = [];

    public string? Problem() =>
        WebLookup ? "Web lookup is not available in this version."
        : MaxOutputTokens is < 100 or > 16_000 ? "Allow from 100 to 16,000 output tokens a request."
        : BatchRequests is < 1 or > 500 ? "Allow from 1 to 500 web lookup requests a batch."
        : DailyRequests is < 1 or > 100_000 ? "Allow from 1 to 100,000 web lookup requests a day."
        : BatchSearches < 1 || DailySearches < 1 ? "Search thresholds must be at least 1."
        : BatchRequests > DailyRequests || BatchSearches > DailySearches ? "A batch cannot be allowed more than a day."
        : null;
}

/// <summary>Whether an Admin has finished first-run setup (ADM-10). Until then, the application shows only the wizard.</summary>
public sealed record SetupState
{
    public const string Key = "setup";

    public DateTimeOffset? CompletedAt { get; init; }

    public string? CompletedBy { get; init; }

    public bool Complete => CompletedAt is not null;
}
