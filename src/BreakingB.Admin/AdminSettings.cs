using System.ComponentModel;

namespace BreakingB.Admin;

/// <summary>How long bulk jobs and their results are kept (ADM-09).</summary>
[Description("How long bulk jobs and their results are kept (ADM-09).")]
public sealed record RetentionSettings
{
    public const string Key = "retention";

    [Description("Hours a bulk job and its results are kept, from 1 to 720.")]
    public int BulkJobHours { get; init; } = 24;

    public string? Problem() => SettingsLimits.Problem("bulkJobHours", BulkJobHours);
}

/// <summary>What CPT content this instance uses, and the channels that serve it (CPT-01 to CPT-03, CPT-10).</summary>
[Description("What Current Procedural Terminology (CPT) content this instance uses, and where it is served (CPT-01 to CPT-03, CPT-10). Setup, the Licenses page and the CPT content page change it, and an import never does.")]
public sealed record CptSettings
{
    public const string Key = "cpt";

    public const string None = "none";
    public const string Download = "download";
    public const string Upload = "upload";

    [Description("none, download (codes from CMS files) or upload (also an Admin's own descriptions). Set by accepting the CPT license, in setup or on the Licenses or CPT content page.")]
    public string Mode { get; init; } = None;

    [Description("Where Level I content is served.")]
    public CptChannels Channels { get; init; } = new();

    public string? Problem() => Mode is None or Download or Upload ? null : "The CPT content mode is none, download or upload.";
}

/// <summary>Where Level I content may be served, each off until an Admin accepts the license with it ticked (CPT-10, ADR 0067).</summary>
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

    [Description("Whether AI may look up missing codes, descriptions and published rates on the web (AI-04). Needs webLookupTerms.")]
    public bool WebLookup { get; init; }

    [Description("The web lookup terms the Admin was shown when turning web lookup on: send the id from webLookupTerms in the settings. Web lookup stays off when the search backend's terms change until an Admin confirms the new ones.")]
    public string? WebLookupTerms { get; init; }

    /// <summary>Whether web lookup is on under the terms of the backend this release uses.</summary>
    public bool LookupOn => Enabled && WebLookup && WebLookupTerms == LookupTerms.Id;

    [Description("The most output tokens one AI request may use, a model's reasoning included, from 100 to 100,000 (ADM-11).")]
    public int MaxOutputTokens { get; init; } = 16000;

    [Description("AI requests a day for everything except web searches and search by meaning, across every user and client, from 1 to 100,000. Reading the pages a search found counts. An explanation takes one or two, a question up to six. The day starts at 00:00 Coordinated Universal Time (UTC). Soft: requests in flight can pass it.")]
    public int DailyAnswers { get; init; } = 1000;

    [Description("Web lookup requests one batch may send, from 1 to 500.")]
    public int BatchRequests { get; init; } = 20;

    [Description("Web lookup requests a day, across every user and client, from 1 to 100,000. The day starts at 00:00 Coordinated Universal Time (UTC).")]
    public int DailyRequests { get; init; } = 300;

    [Description("Billable searches after which a batch starts no more requests, when the search backend reports them, from 1 to 1,500. Soft: requests already sent can pass it.")]
    public int BatchSearches { get; init; } = 60;

    [Description("Billable searches after which no more web lookups start that day, when the search backend reports them, from 1 to 300,000. Soft, like the batch threshold.")]
    public int DailySearches { get; init; } = 900;

    [Description("Days a code found by web lookup is kept, from 1 to 365 (AI-16). Like the other three, for findings saved from then on, from sources whose terms permit storing them.")]
    public int CodeFindingDays { get; init; } = 90;

    [Description("Days a description found by web lookup is kept, from 1 to 365 (AI-16).")]
    public int DescriptionFindingDays { get; init; } = 90;

    [Description("Days a provider's price found by web lookup is kept, from 1 to 365 (AI-16).")]
    public int PriceFindingDays { get; init; } = 30;

    [Description("Days a Medicare rate found by web lookup is kept, from 1 to 365 (AI-16).")]
    public int RateFindingDays { get; init; } = 30;

    [Description("Object IDs of application identities that may run paid web lookups (IAM-02). Kept trimmed and in lower case.")]
    public IReadOnlyList<string> LookupApplications { get; init; } = [];

    /// <summary>
    /// First-install usage limits from a setup script (ADM-11): a JSON object with any of maxOutputTokens,
    /// dailyAnswers, batchRequests, dailyRequests, batchSearches, dailySearches and the days findings are kept, over the defaults. It
    /// never turns AI or web lookup on; an Admin does that.
    /// </summary>
    public static (AiSettings? Settings, string? Problem) Limits(string json)
    {
        AiSettings? limits;
        try
        {
            limits = System.Text.Json.JsonSerializer.Deserialize<AiSettings>(json, SettingsSections.Strict);
        }
        catch (System.Text.Json.JsonException)
        {
            return (null, "The limits are not a JSON object of known limits.");
        }

        return limits is null ? (null, "No limits were given.")
            : limits.Enabled || limits.WebLookup || limits.WebLookupTerms is not null || limits.LookupApplications.Count > 0
                ? (null, "Only usage limits can be set this way; an Admin turns AI and web lookup on in Settings.")
            : limits.Problem() is { } problem ? (null, problem)
            : (limits, null);
    }

    public string? Problem() =>
        WebLookup && !Enabled ? "Web lookup needs AI features on."
        : WebLookup && WebLookupTerms != LookupTerms.Id ? $"Read the web lookup terms, then confirm them: send webLookupTerms \"{LookupTerms.Id}\"."
        : SettingsLimits.Problem("maxOutputTokens", MaxOutputTokens)
            ?? SettingsLimits.Problem("dailyAnswers", DailyAnswers)
            ?? SettingsLimits.Problem("batchRequests", BatchRequests)
            ?? SettingsLimits.Problem("dailyRequests", DailyRequests)
            ?? SettingsLimits.Problem("batchSearches", BatchSearches)
            ?? SettingsLimits.Problem("dailySearches", DailySearches)
            ?? new[] { CodeFindingDays, DescriptionFindingDays, PriceFindingDays, RateFindingDays }.Select(d => SettingsLimits.Problem("findingDays", d)).FirstOrDefault(p => p is not null)
            ?? (BatchRequests > DailyRequests || BatchSearches > DailySearches ? "A batch cannot be allowed more than a day."
            : SettingsLimits.ObjectIdProblem(LookupApplications));

    /// <summary>The values as they are kept: object IDs trimmed and in lower case.</summary>
    public AiSettings Normalized() => this with { LookupApplications = SettingsLimits.ObjectIds(LookupApplications) };
}

/// <summary>
/// What the setup screen states before an Admin turns web lookup on (AI-04): the data-handling, display and cost terms
/// Microsoft documents for the search backend this release uses (ADR 0012). A new backend gets a new ID.
/// </summary>
public static class LookupTerms
{
    public const string Id = "web-iq-2026-12-10";

    public const string Backend = "Web IQ, through Foundry's web search tool";

    public const string Text =
        "Web lookup uses Foundry's web search tool, which is powered by Web IQ. Microsoft documents that data sent to it might " +
        "leave the Azure compliance boundary and is processed under the Web IQ terms of use and the Microsoft Privacy Statement. " +
        "Web IQ charges for each search, and one lookup can make several billable searches. Breaking B sends only the fields " +
        "each user approves, keeps only its own findings and the addresses of the pages it fetched, and shows at most 200 " +
        "characters from any one source. The terms bind whoever operates this instance.";

    public static readonly IReadOnlyList<Uri> Links =
    [
        new("https://learn.microsoft.com/azure/foundry/openai/how-to/web-search"),
        new("https://learn.microsoft.com/en-us/web-iq/resources/pricing"),
        new("https://www.microsoft.com/en-us/privacy/privacystatement"),
        new("https://www.microsoft.com/en-us/webiq/webiq-legal"),
    ];
}

/// <summary>Whether an Admin has finished first-run setup (ADM-10). Until then, the application shows only the wizard.</summary>
public sealed record SetupState
{
    public const string Key = "setup";

    public DateTimeOffset? CompletedAt { get; init; }

    public string? CompletedBy { get; init; }

    /// <summary>
    /// The Admin chose at setup to use the payment modifiers and code lists CMS's documents name as soon as each is first
    /// read (ADR 0021). One CMS changes later still waits for an Admin.
    /// </summary>
    public bool UseMedicareLists { get; init; }

    public bool Complete => CompletedAt is not null;
}
