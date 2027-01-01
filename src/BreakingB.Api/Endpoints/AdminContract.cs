using System.ComponentModel;
using System.Net;
using BreakingB.Admin;
using BreakingB.Catalog;
using BreakingB.Identity;
using BreakingB.Ingestion.Storage;
using Npgsql;

namespace BreakingB.Api.Endpoints;

/// <summary>The payment modifiers on the CPT content page (ADR 0021).</summary>
public sealed record PaymentModifiersBody(
    [property: Description("Whether CPT content is enabled. While it is not, no modifier or manual words are shown, and pricing uses none.")] bool Enabled,
    [property: Description("Every role, in key order, with what the current manual says and what an Admin confirmed.")] IReadOnlyList<PaymentModifierState> Roles,
    [property: Description("Roles that share a modifier in the lists in use, other than those the manual shares.")] IReadOnlyList<string> Warnings)
{
    [Description("Which confirmation the lists show, to send back when saving; empty before the first.")]
    public string Version { get; init; } = "";

    public static async Task<PaymentModifiersBody> ReadAsync(NpgsqlConnection connection, DateOnly today)
    {
        var states = await PaymentModifiers.ReadAsync(connection);
        return await PaymentModifiers.EnabledAsync(connection, today)
            ? new(true, states, PaymentModifiers.Warnings(PaymentModifiers.InUse(states))) { Version = PaymentModifiers.VersionOf(states) }
            : new(false, [.. states.Select(s => s with { Found = [], Words = null, Confirmed = null, ConfirmedFromCms = null })], []);
    }
}

/// <summary>The license checklist (ADR 0047): every license, none accepted for the Admin.</summary>
public sealed record LicensesBody(
    [property: Description("The AMA license, the ADA notice, then each contractor's terms, with the confirmations each needs.")] IReadOnlyList<LicenseItem> Licenses,
    [property: Description("When a removal of dental content was asked for, while ingestion has not finished it.")] DateTimeOffset? DentalRemovalPending)
{
    public static async Task<LicensesBody> ReadAsync(NpgsqlConnection connection, DateOnly today) =>
        new(
            await BreakingB.Admin.Licenses.ReadAsync(connection, await ContractorsAsync(connection), today),
            await BreakingB.Admin.Licenses.DentalRemovalPendingAsync(connection));

    /// <summary>
    /// The datasets with a license of their own, from the definitions in use: terms that are the license for their Level I
    /// rows (CPT-12), and a license CMS's license page shows for their files (ING-21).
    /// </summary>
    public static async Task<IReadOnlyList<DatasetLicense>> ContractorsAsync(NpgsqlConnection connection) =>
        [.. (await BreakingB.Ingestion.Storage.DefinitionStore.ActiveAsync(connection))
            .Where(a => a.Definition.Terms.License || a.Definition.Terms.OwnLicense)
            .Select(a => new DatasetLicense(a.Definition.Dataset, a.Definition.Title, a.Definition.Terms.Source, a.Definition.Terms.OwnLicense))];
}

/// <summary>Every role's payment modifiers, confirmed at once (ADR 0021).</summary>
public sealed record PaymentModifierConfirmation(
    [property: Description("The modifiers by role key. An empty list says the role has no modifier.")] IReadOnlyDictionary<string, IReadOnlyList<string>> Modifiers,
    [property: Description("CMS's lists as the Admin saw them: each role's found list from the GET. Refused when one was read since, so none is confirmed unseen; a role left out counts as an empty list. Without it, a list may not be blank where CMS names something.")] IReadOnlyDictionary<string, IReadOnlyList<string>>? Seen = null,
    [property: Description("The version from the GET. Refused when another Admin saved since, so nobody's lists are overwritten unseen; not compared without it.")] string? Version = null);

/// <summary>The CPT content page (ADM-02): what is in force, what the Admin chose, and what they may accept.</summary>
public sealed record CptBody(
    [property: Description("The mode in force: none, download or upload. None while no acceptance for the chosen mode holds.")] string Mode,
    [property: Description("The mode the Admin chose.")] string Chosen,
    [property: Description("CMS's license text as last read, verbatim, with its SHA-256; null until Breaking B has read it.")] LicenseText? License,
    Acceptance? Accepted,
    [property: Description("Why the acceptance no longer holds, when it does not.")] string? Withdrawn,
    [property: Description("The confirmations each mode needs, exactly as an acceptance must repeat them.")] IReadOnlyDictionary<string, IReadOnlyList<string>> Statements,
    [property: Description("The AI use lines by destination: foundry, mcp, web_search.")] IReadOnlyDictionary<string, string> AiStatements,
    CptChannels Channels,
    [property: Description("The channels serving Level I content now.")] CptChannels Serving,
    IReadOnlyList<AiLine> Ai,
    IReadOnlyList<CptUpload> Uploads,
    [property: Description("When a removal of all CPT content was asked for, while ingestion has not finished it.")] DateTimeOffset? RemovalPending,
    [property: Description("Whether a Foundry resource is connected, so that the Foundry line applies (CPT-05).")] bool FoundryConnected,
    [property: Description("Whether web lookup is on, so that the web search line applies (CPT-05).")] bool WebLookupOn)
{
    public static CptBody Of(CptState state, DateTimeOffset? removal, bool foundry, bool webLookup) => new(
        state.Mode,
        state.Settings.Mode,
        state.Current,
        state.Accepted,
        state.Withdrawn,
        new Dictionary<string, IReadOnlyList<string>>
        {
            [CptSettings.Download] = Admin.Statements.For(CptSettings.Download),
            [CptSettings.Upload] = Admin.Statements.For(CptSettings.Upload),
        },
        new Dictionary<string, string> { ["foundry"] = Admin.Statements.Foundry, ["mcp"] = Admin.Statements.Mcp, ["web_search"] = Admin.Statements.WebSearch },
        state.Settings.Channels,
        state.Serving,
        state.Ai,
        state.Uploads,
        removal,
        foundry,
        foundry && webLookup);
}

/// <summary>Where this instance's parts are (ADM-06).</summary>
public sealed record Addresses(
    Uri App,
    [property: Description("What every REST API path starts with.")] Uri Api,
    [property: Description("The OpenAPI file, for developer tools.")] Uri ApiDocs,
    Uri Mcp,
    [property: Description("Null when this instance has none, or its address is neither https nor on this computer.")] Uri? Grafana,
    [property: Description("Whether a caller of the REST API needs a Microsoft Entra access token; false on an instance with development sign-in.")] bool SignIn,
    [property: Description("Where a SQL tool on this computer reaches PostgreSQL, as address:port, on a Docker Compose instance; null elsewhere, where the database accepts no connection from outside.")] string? Database)
{
    public static Addresses Of(HttpContext context, IConfiguration configuration)
    {
        var origin = BreakingB.Mcp.PublicAddress.Origin(context, configuration);
        var grafana = Uri.TryCreate(configuration["Status:GrafanaUrl"], UriKind.Absolute, out var g) && (g.Scheme == Uri.UriSchemeHttps || (g.Scheme == Uri.UriSchemeHttp && g.IsLoopback)) ? g : null;
        var database = IPEndPoint.TryParse(configuration["Status:Database"] ?? string.Empty, out var d) && IPAddress.IsLoopback(d.Address) && d.Port > 0 ? d.ToString() : null;
        return new Addresses(new Uri(origin + "/"), new Uri(origin + "/api/v1"), new Uri(origin + "/openapi/v1.json"), new Uri(origin + "/mcp"), grafana, configuration["Authentication:Mode"] == EntraSignIn.Name, database);
    }
}

/// <summary>When a dataset is next checked, or that it is paused.</summary>
public sealed record NextCheck(string Dataset, DateTimeOffset? At, bool Paused);

/// <summary>Something an Admin should act on, with where to do it.</summary>
public sealed record Warning(
    [property: Description("held, license, notice, alert, no_admin, cpt_withdrawn, setup or ai_sign_in.")] string Kind,
    string Text,
    [property: Description("The admin screen to open, such as releases; findings is the Releases screen showing releases with findings.")] string? Screen);

/// <summary>A release in use whose last checks found something critical or worth a warning (ING-13, ADR 0060).</summary>
public sealed record ReleaseFinding(
    string Dataset,
    string DatasetTitle,
    string Release,
    [property: Description("critical or warning: the worst finding.")] string Severity,
    [property: Description("Whether the note that far more of it changed than usual still shows: no Admin has dismissed it or rolled the release back. The release is in use either way.")] bool WaitsForDecision);

/// <summary>What a published release changed the most (ADM-04, ADR 0072).</summary>
public sealed record ReleaseChangesResponse(
    [property: Description("The release it is compared with; null when there is none to compare with.")] string? ComparedWith,
    [property: Description("Whether that release starts later, as when none in use starts before this one: before is then the later release's amount.")] bool ComparedWithLater,
    [property: Description("Whether that release is this file itself, as it was before its publisher replaced it.")] bool ComparedWithEarlierCopy,
    [property: Description("Whether this file is one part of a release and is compared with the same part only.")] bool ComparedAsPart,
    [property: Description("The amounts that moved the most dollars first, one for each code or group.")] IReadOnlyList<AmountChangeBody> Largest,
    [property: Description("What the release no longer has, when its checks warn that much is gone; null otherwise.")] RemovedBody? Removed,
    [property: Description("Whether CPT codes changed as much and are left out, since this caller is not shown them (CPT-10).")] bool WithoutCpt,
    [property: Description("The publisher's page that lists the release.")] Uri? Page);

/// <summary>What a release no longer has.</summary>
public sealed record RemovedBody(
    [property: Description("How many rows of the release it is compared with are gone, or how many pairs of codes, when pairs is true.")] long Count,
    [property: Description("How many rows, or pairs of codes, of that release were compared: all, or those of the same part.")] long Of,
    [property: Description("At most ten of them, in order: the code with its modifiers and place, or the payment group. CPT codes are left out when this caller is not shown them (CPT-10).")] IReadOnlyList<string> Items,
    [property: Description("Whether pairs of codes are counted, each once however many rows it has, and gone only when none of its rows is left.")] bool Pairs,
    [property: Description("How many pairs of codes are still there but not as they were, such as with a deletion date or another modifier indicator; 0 when rows are counted.")] long Altered,
    [property: Description("Whether this file was the last of several parts to come, so that what is gone is in none of them.")] bool FromNoPart,
    [property: Description("Whether CPT codes are among them: they are counted and not named, since this caller is not shown them (CPT-10).")] bool WithoutCpt);

public sealed record AmountChangeBody(
    [property: Description("The code with its modifiers and place, or the payment group.")] string Item,
    string? Description,
    [property: Description("Which amount, such as Rate or Copayment.")] string Amount,
    [property: Description("In dollars, as a decimal string.")] string Before,
    [property: Description("In dollars, as a decimal string.")] string Now);

/// <summary>A release on hold that needs an Admin (ING-07).</summary>
public sealed record HeldRelease(
    string Dataset,
    string Release,
    [property: Description("Whether it waits only for a license nobody has accepted.")] bool WaitsForLicense);

/// <summary>The Status page (ADM-06).</summary>
public sealed record AdminStatus(
    Addresses Addresses,
    DatasetsResponse Datasets,
    [property: Description("For each payment system, the dates of service its base datasets are all loaded for; a gap between two spans has none.")] IReadOnlyList<SystemPricingDates> AvailablePricingDates,
    IReadOnlyList<NextCheck> NextChecks,
    [property: Description("Batch jobs queued and running.")] JobCounts Jobs,
    AiState Ai,
    [property: Description("Whether anyone holds the Admin role; null when Entra cannot be read (IAM-06).")] bool? HasAdmin,
    IReadOnlyList<Warning> Warnings,
    [property: Description("Releases in use with critical or warning findings, worst first.")] IReadOnlyList<ReleaseFinding> Findings)
{
    [Description("Whether this server has read the data it prices with. False for the first moments after it starts: until then datasets and availablePricingDates are empty, whatever is loaded.")]
    public required bool DataRead { get; init; }

    [Description("When a dataset was last checked for new files; null before the first check.")]
    public required DateTimeOffset? LastCheckedAt { get; init; }

    [Description("Releases on hold that need an Admin, by dataset: the ones the warnings count.")]
    public required IReadOnlyList<HeldRelease> OnHold { get; init; }

    [Description("The last check for new files an Admin asked for (ADM-06); null when nobody has.")]
    public FileCheck? FileCheck { get; init; }

    public static async Task<AdminStatus> ReadAsync(
        NpgsqlConnection connection, bool dataRead, DatasetsResponse datasets, IReadOnlyList<SystemPricingDates> dates, RoleList roles, Addresses addresses, bool foundry,
        IReadOnlyList<BreakingB.Ai.ModelLine> models, BreakingB.Ai.SignedIn signedIn, BreakingB.Ai.MeaningState meaning, TimeProvider clock)
    {
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        var ai = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
        var setup = await Settings.ReadAsync<SetupState>(connection, SetupState.Key);
        var cpt = await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        var checkedAt = await StatusQueries.CheckedAsync(connection);
        var checks = checkedAt
            .Select(d => settings.For(d.Id).Paused
                ? new NextCheck(d.Id, null, true)
                : new NextCheck(d.Id, d.CheckedAt is { } at ? at + settings.CheckEvery : clock.GetUtcNow(), false));
        var held = await StatusQueries.HeldReleasesAsync(connection);
        var notices = await StatusQueries.OpenNoticesAsync(connection);
        var alerts = await StatusQueries.OpenAlertsAsync(connection);
        var findings = await StatusQueries.FindingsAsync(connection);

        // Files that only wait for a license are counted in one line, not listed one by one (ADM-06).
        var unread = notices.Where(n => n.Message.Contains(DefinitionStore.CorrectionUnchecked, StringComparison.Ordinal)
            && n.Message.EndsWith(DefinitionStore.LicenseUnaccepted, StringComparison.Ordinal)).ToList();
        notices = [.. notices.Except(unread)];

        var warnings = new List<Warning>();
        if (!setup.Complete)
        {
            warnings.Add(new("setup", "First-run setup is not finished, so only Admins can use Breaking B.", "setup"));
        }

        if (roles.HasAdmin == false)
        {
            warnings.Add(new("no_admin", "No one holds the Admin role. Assign one in Entra to keep this instance managed.", "roles"));
        }

        if (held.Count(h => h.Reason == "license") is > 0 and var unlicensed)
        {
            warnings.Add(new("license", $"{Files(unlicensed, "waits", "wait")} for a license nobody has accepted.", "licenses"));
        }

        // Each other held release's own notice below says which and why; without one, they are counted here, once.
        if (notices.All(n => n.Kind != "held") && held.Count(h => h.Reason != "license") is > 0 and var onHold)
        {
            warnings.Add(new("held", $"{Files(onHold, "is", "are")} on hold and may need you.", "releases"));
        }

        if (cpt.Withdrawn is { } withdrawn)
        {
            warnings.Add(new("cpt_withdrawn", unread.Count == 0 ? withdrawn : $"{withdrawn} {Count(unread.Count)} can't be checked for corrections until then.", "cpt"));
        }
        else if (unread.Count > 0)
        {
            warnings.Add(new("notice", $"{Count(unread.Count)} could not be checked for corrections: no one had accepted the license. What is loaded stays in use, and the next check tries again.", "sources"));
        }

        if (ai.Enabled && signedIn.State == BreakingB.Ai.SignedIn.SignedOut)
        {
            warnings.Add(new("ai_sign_in", "AI is on but no one is signed in to Foundry: sign in again.", null));
        }
        else if (ai.Enabled && signedIn.Problem is { } identity)
        {
            warnings.Add(new("ai_sign_in", identity, null));
        }

        // A release with critical findings is published, so it is found under its findings, not among the held ones.
        warnings.AddRange(notices.Select(n => new Warning("notice", n.Message, n.Kind switch { "findings" => "findings", "landing_page" => "sources", _ => "releases" })));
        var failed = (await StatusQueries.UncheckedAsync(connection)).Where(d => !settings.For(d.Id).Paused).Select(d => d.Title).ToList();
        if (failed.Count > 0)
        {
            warnings.Add(new("notice", $"The last check for new files failed for: {string.Join(", ", failed)}. What is loaded stays in use, and Breaking B tries again every hour.", null));
        }

        warnings.AddRange(alerts.Select(a => new Warning("alert", a, null)));
        var (queued, running) = await BreakingB.Bulk.Data.JobStore.CountsAsync(connection, clock.GetUtcNow());
        return new AdminStatus(addresses, datasets, dates, [.. checks], new JobCounts(queued, running), new AiState(ai.Enabled, ai.LookupOn, foundry, models, signedIn, meaning), roles.HasAdmin, warnings,
            [.. findings.Select(f => new ReleaseFinding(f.Dataset, f.Title, f.Name, f.Severity, f.Open))])
        {
            DataRead = dataRead,
            FileCheck = await FileChecks.ReadAsync(connection),
            LastCheckedAt = checkedAt.Max(d => d.CheckedAt),
            OnHold = [.. held.Select(h => new HeldRelease(h.Dataset, h.Name, h.Reason == "license"))],
        };
    }

    private static string Count(int files) => files == 1 ? "1 file" : $"{files} files";

    private static string Files(int count, string one, string many) => count == 1 ? $"1 of Medicare's files {one}" : $"{count} of Medicare's files {many}";
}

public sealed record SystemPricingDates(string System, IReadOnlyList<string> Datasets, IReadOnlyList<DateSpan> Spans)
{
    public static IReadOnlyList<SystemPricingDates> Of(IReadOnlyList<BreakingB.Engine.SystemDates> dates) =>
        [.. dates.Select(d => new SystemPricingDates(d.System, d.Datasets, [.. d.Ranges.Select(r => new DateSpan(r.From, r.Until.AddDays(-1)))]))];
}

/// <summary>The load of Medicare's files, which runs from the moment Breaking B starts and again for what a license lets in (ADM-10).</summary>
public sealed record SetupProgress(
    [property: Description("Files loaded and in use so far.")] int Files,
    [property: Description("Datasets checked under the licenses accepted now.")] int Done,
    [property: Description("Datasets in all, without paused ones; 0 until Breaking B has begun.")] int Total,
    [property: Description("The part of the work done, from 0 to 100, by how long each dataset takes to download and save.")] int Percent,
    [property: Description("About how many minutes are left, at this instance's own speed so far; null while that is not known.")] int? MinutesLeft,
    [property: Description("The dataset being loaded for the first time.")] string? Current,
    [property: Description("Whether its file has arrived and is being checked and saved to the database, rather than downloaded.")] bool Saving,
    [property: Description("Whether the check of a first dataset has begun. License texts are read before any, so one still missing then could not be read.")] bool Checking,
    [property: Description("Each payment system, with whether it can price today yet.")] IReadOnlyList<SystemLoad> Systems,
    [property: Description("Years before this one whose files are still being loaded in the background, after everything for this year.")] IReadOnlyList<int> EarlierYears,
    [property: Description("The part of those earlier years' files that is in, from 0 to 100.")] int EarlierPercent,
    [property: Description("Next calendar year, once Medicare has published prices for it, which load by themselves; null before.")] int? NextYear,
    [property: Description("The year whose prices load first: this one, in Coordinated Universal Time (UTC).")] int Year)
{
    public const string Ready = "ready";
    public const string Loading = "loading";
    public const string Waiting = "waiting";
    public const string Missing = "missing";

    /// <param name="ready">The payment systems whose prices for today are in.</param>
    /// <param name="reads">Every dataset each payment system reads, the rules and edits included.</param>
    /// <param name="why">Why a payment system has none, once the load has ended.</param>
    public static SetupProgress Of(
        LoadProgress load, IReadOnlyList<BreakingB.Engine.SystemDates> systems, IReadOnlySet<string> ready, IReadOnlyDictionary<string, IReadOnlyList<string>> reads, Func<string, string> why)
    {
        var ended = load.Total > 0 && load.Done == load.Total;
        return new SetupProgress(
            load.Files, load.Done, load.Total, load.Percent, load.MinutesLeft, load.Current?.Title, load.Saving, load.Checking,
            [.. systems.Select(s =>
            {
                var left = (ready.Contains(s.System) ? reads[s.System] : s.Datasets).Where(load.Left.ContainsKey).ToList();
                return new SystemLoad(
                    s.System,
                    ready.Contains(s.System) ? Ready
                    : ended ? Missing
                    // Its files may be in and not in use yet, which takes moments.
                    : load.Current is { } current && s.Datasets.Contains(current.Id) || (load.Total > 0 && left.Count == 0) ? Loading
                    : Waiting,
                    left.Max(d => load.Left[d]),
                    ended && !ready.Contains(s.System) ? why(s.System) : null,
                    ready.Contains(s.System) && left.Count > 0);
            })],
            load.EarlierYears, load.EarlierPercent, load.NextYear, load.Year);
    }
}

public sealed record SystemLoad(
    string System,
    [property: Description("ready: its prices for today can be used. loading: its files are being loaded. waiting: its files come later. missing: the load ended without prices for today.")] string State,
    [property: Description("About how many minutes until its files are in, those of rulesLoading included once it is ready; null when they are, or while that is not known.")] int? MinutesLeft,
    [property: Description("For missing, why, and so what happens next. license: a license must be accepted first. review: a file is on hold until an Admin looks at it. paused: an Admin paused its loading. retrying: a file could not be loaded, and Breaking B tries again by itself. unchecked: the check for its files failed, and Breaking B tries again by itself. saving: its file is in and being saved. unpublished: Medicare has published no file for today. Null otherwise.")] string? Reason,
    [property: Description("For ready, whether files that some of its claims need, such as coding edits or a hospital's wage index, are still loading: its rates show, and such a claim waits for them.")] bool RulesLoading);

public sealed record JobCounts(int Queued, int Running);

public sealed record AiState(
    bool Enabled,
    [property: Description("Whether web lookup is on, under the current search terms.")] bool WebLookup,
    [property: Description("Whether a Foundry resource is connected.")] bool Connected,
    [property: Description("Each model role's deployment, model and status (AI-12), with its latest evaluation on this instance.")] IReadOnlyList<BreakingB.Ai.ModelLine> Models,
    [property: Description("Who the instance signs in to Foundry as, compared with the runtime identity (DS-18). Never the token.")] BreakingB.Ai.SignedIn SignedIn,
    [property: Description("How far search by meaning is.")] BreakingB.Ai.MeaningState SearchByMeaning);
