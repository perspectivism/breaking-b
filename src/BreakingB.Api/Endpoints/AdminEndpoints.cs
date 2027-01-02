using System.ComponentModel;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Api.Hosting;
using BreakingB.Catalog;
using BreakingB.Identity;
using BreakingB.Ingestion.Download;
using BreakingB.Ingestion.Sources;
using BreakingB.Ingestion.Storage;
using BreakingB.Pricing;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace BreakingB.Api.Endpoints;

/// <summary>
/// Administration (spec section 11): Admins only, and only with the web app's own token (ADR 0011), never over MCP.
/// Every change is audited with the Admin's object ID (ADM-08).
/// </summary>
public static class AdminEndpoints
{
    public const string Path = "/api/v1/admin";
    public const string UploadPath = Path + "/cpt/uploads";

    /// <summary>The largest CMS file an Admin may supply (ING-21): the largest any built-in source definition expects.</summary>
    public static readonly long ImportMostBytes = Definitions.BuiltIn.Max(d => d.Download.MaximumBytes);

    /// <summary>The words an Admin types to remove all CPT content (CPT-06), since it cannot be undone.</summary>
    public const string RemovalConfirmation = "remove all CPT content";

    public static void MapAdmin(this WebApplication app)
    {
        var admin = app.MapGroup(Path)
            .RequireAuthorization(Policies.Admin)
            .WithMetadata(new ChannelMetadata(Channel.WebApp))
            .WithTags("Administration")
            .AddEndpointFilter(Refusals)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        admin.MapGet("/setup", SetupAsync).WithSummary("First-run setup: whether it is done, and the choices it offers (ADM-10)");
        admin.MapGet("/setup/progress", SetupProgressAsync).AddEndpointFilter(ApiEndpoints.Guard).WithSummary("How far the load of Medicare's files is; it starts before setup (ADM-10)");
        admin.MapPost("/setup", FinishSetupAsync).WithSummary("Finish first-run setup with the Admin's choices (ADM-10)");
        admin.MapGet("/status", StatusAsync).WithSummary("Addresses, data in use, checks and warnings (ADM-06)");
        admin.MapGet("/ai/search-by-meaning", MeaningAsync).WithSummary("How far search by meaning is (ADM-06)");
        admin.MapPost("/checks", CheckFilesAsync).WithSummary("Check every dataset for new files now, not at its next scheduled check (ADM-06)");
        admin.MapGet("/settings", SettingsAsync).WithSummary("Every settings section, saved or default (ADM-01)");
        admin.MapPut("/settings/{section}", SaveSettingsAsync).WithSummary("Save one settings section, checked against its schema (ADM-01)");
        admin.MapGet("/settings/export", ExportAsync).WithSummary("The settings as a JSON file, for backup and migration (ADM-01)");
        admin.MapPost("/settings/import", ImportAsync).WithSummary("Apply settings from an exported file (ADM-01)");
        admin.MapGet("/audit", AuditAsync).WithSummary("Admin actions, newest first, with who and the old and new values (ADM-08)");
        admin.MapGet("/releases", ReleasesAsync).WithSummary("Every release with its state and checks (ADM-04)");
        admin.MapGet("/releases/{id:guid}/changes", ChangesAsync)
            .WithSummary("The amounts a published release changed the most, against the release before it (ADM-04)")
            .WithDescription("At most 10, those that moved the most dollars first, of the amounts that moved by more than the extreme ratio in the settings: by default, more than doubled or halved. CPT codes are listed only where the web app shows them.");
        admin.MapPost("/releases/{id:guid}/import", ImportFileAsync).DisableAntiforgery()
            .WithSummary("Supply the CMS file for a held release that has none; ingestion checks and loads it like a download (ING-21)");
        admin.MapPost("/releases/{id:guid}/commands", CommandAsync).WithSummary("Approve, reject, retry or roll back a release, or dismiss the note about its large changes (keep); ingestion carries it out (ADM-04)");
        admin.MapPost("/releases/{id:guid}/proposal", ProposeMappingAsync)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Ask Foundry to propose a mapping for a release held by a layout change (AI-05)")
            .WithDescription("The proposal changes only how files are read. It is saved as a waiting source definition and tried on the release at once; an Admin approves or rejects it as any edit. 503 with reason when AI is unavailable.");
        admin.MapGet("/documents", DocumentsAsync)
            .WithSummary("CMS documents Breaking B keeps, and how many passages of each newest version changed (AI-06)");
        admin.MapPost("/documents/{id}/analysis", AnalyzeAsync)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Ask Foundry which rules a document's changed passages may affect (AI-06)")
            .WithDescription("Sends at most 8 changed passages without CPT content, and the rule list. The analysis is kept for review and changes nothing. 503 with reason when AI is unavailable.");
        admin.MapGet("/policy-analyses", async (BreakingB.Ai.PolicyAnalyses analyses) => TypedResults.Ok(new PolicyAnalysesResponse(await analyses.ListAsync())))
            .WithSummary("Policy change analyses, newest first (AI-06)");
        admin.MapPost("/policy-analyses/{id:guid}/dismiss", DismissAnalysisAsync).WithSummary("Set aside a reviewed analysis (AI-06)");
        admin.MapGet("/sources", SourcesAsync).WithSummary("Where each dataset's releases are listed, and which definition version is in use (ING-17)");
        admin.MapPut("/sources/{dataset}/landing-pages", MoveAsync).WithSummary("Move a dataset to the publisher's new landing pages, on the official site it is published on (ING-17)");
        admin.MapPost("/sources/{dataset}/location-search", LocateAsync)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Search the web for a dataset's moved landing page, and propose the first official page that lists its releases (AI-15)")
            .WithDescription("Only for a dataset whose landing pages cannot be read, and only with web lookup on. Without approved, returns what would be sent. A proposal waits under mappings for an Admin to approve or reject. 503 with reason when web lookup is unavailable.");
        admin.MapGet("/sources/{dataset}/definition", DefinitionAsync)
            .Produces<string>(StatusCodes.Status200OK, "application/yaml")
            .WithSummary("The source definition in use, as YAML, to keep or contribute back (ING-17)");
        admin.MapGet("/mappings", MappingsAsync).WithSummary("Source definitions from mapping packs and edits that wait for an Admin (ADM-05)");
        admin.MapPost("/mappings", EditMappingAsync).WithSummary("Save an edited source definition, to approve next (ADM-05)");
        admin.MapPost("/mappings/{id:guid}/trial", TryMappingAsync)
            .WithSummary("Try a waiting source definition on a held release before deciding; ingestion runs every check and changes nothing (ING-17)");
        admin.MapPost("/mappings/{id:guid}/decision", DecideMappingAsync).WithSummary("Approve or reject a waiting source definition (ADM-05)");
        admin.MapGet("/webhooks", WebhooksAsync).WithSummary("Registered webhooks, each address masked (ADR 0017)");
        admin.MapPost("/webhooks", AddWebhookAsync).WithSummary("Register a webhook for notices: a public https:// address (ADR 0017)");
        admin.MapDelete("/webhooks/{id:guid}", RemoveWebhookAsync).WithSummary("Remove a webhook");
        admin.MapPost("/webhooks/{id:guid}/test", TestWebhookAsync).WithSummary("Send a test event to a webhook, and say how it answered");
        admin.MapGet("/roles", RolesAsync).WithSummary("Who holds which app role, read from Entra (ADM-07)");
        admin.MapGet("/licenses", LicensesAsync).WithSummary("Every license this instance can accept, in one checklist: its text, confirmations and state (ADR 0047)");
        admin.MapPost("/licenses/acceptances", AcceptLicensesAsync)
            .WithSummary("Accept the licenses chosen on the checklist at once, each with its confirmations (CPT-04, CPT-11, CPT-12)");
        admin.MapDelete("/licenses/{license}/acceptance", WithdrawLicenseAsync).WithSummary("Withdraw one license (CPT-10, CPT-11, CPT-12)");
        admin.MapGet("/cpt", CptAsync).WithSummary("CPT content: mode, license text, attestations, channels and uploads (ADM-02)");
        admin.MapPost("/cpt/acceptance", AcceptAsync).WithSummary("Accept CMS's license text for a mode, with its confirmations (CPT-04)");
        admin.MapDelete("/cpt/acceptance", WithdrawAsync).WithSummary("Withdraw the license; CPT content stops being used at once (CPT-10)");
        admin.MapPut("/cpt/channels", ChannelsAsync).WithSummary("Choose the channels that serve CPT content (CPT-10)");
        admin.MapPost("/cpt/ai", AttestAiAsync).WithSummary("Allow CPT content to go to one AI destination (CPT-05)");
        admin.MapDelete("/cpt/ai/{destination}", WithdrawAiAsync).WithSummary("Withdraw one AI use of CPT (CPT-05)");
        admin.MapPost("/cpt/uploads", UploadAsync).DisableAntiforgery().WithSummary("Upload descriptions from an AMA data file (CPT-03)");
        admin.MapGet("/cpt/payment-modifiers", PaymentModifiersAsync)
            .WithSummary("The modifiers that trigger a payment rule, as CMS's manuals name them and as an Admin confirmed them (ADR 0021)")
            .WithDescription("CPT content: while it is not enabled, no modifier is shown.");
        admin.MapPut("/cpt/payment-modifiers", ConfirmModifiersAsync)
            .WithSummary("Confirm every role's payment modifiers at once (ADR 0021)")
            .WithDescription("Each modifier is two letters or digits; a role that takes one modifier gets at most one. Refused while CPT content is not enabled. Refused when CMS's lists are not those seen, and a role left blank that no document names yet stays unconfirmed. The audit log names the roles that changed, never the modifiers.");
        admin.MapPost("/cpt/removal", RemoveAsync).WithSummary("Remove all CPT content (CPT-06)");
    }

    private static async Task<Ok<SetupResponse>> SetupAsync(NpgsqlDataSource database, IConfiguration configuration, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(await SetupBodyAsync(connection, configuration, clock));
    }

    private static async Task<Ok<SetupProgress>> SetupProgressAsync(NpgsqlDataSource database, Snapshots snapshots, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync();
        var load = await LoadProgress.ReadAsync(connection, clock.GetUtcNow());
        // Refused until this server has read the files in use: the load bar asks again, rather than say that prices are
        // missing. A new installation has none, and its setup waits for nothing.
        var data = load.Files > 0 ? snapshots.Require() : snapshots.Current ?? new BreakingB.Engine.Snapshot();
        var engine = BreakingB.Engine.PricingEngine.Standard;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var reasons = await MissingPrices.ReadAsync(connection, today);
        return TypedResults.Ok(SetupProgress.Of(
            load, engine.PricingDates(data), engine.Ready(data, today), engine.Datasets,
            system => MissingPrices.Of(engine.Missing(data, today, system).Select(d => reasons.GetValueOrDefault(d, MissingPrices.Unpublished)))));
    }

    private static async Task<SetupResponse> SetupBodyAsync(NpgsqlConnection connection, IConfiguration configuration, TimeProvider clock)
    {
        var setup = await Settings.ReadAsync<SetupState>(connection, SetupState.Key);
        var all = await SettingsSections.ReadAllAsync(connection);
        return new SetupResponse(
            setup.Complete, setup.CompletedAt, setup.CompletedBy, await CptBodyAsync(connection, Today(clock), configuration),
            (IngestionSettings)all[IngestionSettings.Key], (AiSettings)all[AiSettings.Key], FoundryConnected(configuration), WebLookupTermsBody.Current);
    }

    private static async Task<Results<Ok<SetupResponse>, ProblemHttpResult>> FinishSetupAsync(
        SetupBody body, NpgsqlDataSource database, IConfiguration configuration, TimeProvider clock, HttpContext context)
    {
        var actor = Caller.From(context.User).Id;
        var today = Today(clock);
        await using var connection = await database.OpenConnectionAsync();
        if ((await Settings.ReadAsync<SetupState>(connection, SetupState.Key)).Complete)
        {
            return Refused("Setup is already finished. Change each choice on its own page.");
        }

        // Each choice is checked before any is saved, so a refused one leaves everything as it was.
        if (body.Ingestion?.Problem() is { } ingestion)
        {
            return Refused(ingestion);
        }

        if (body.Ai is { } ai && (ai.Problem() ?? AiProblem(ai, configuration)) is { } aiProblem)
        {
            return Refused(aiProblem);
        }

        if (body.CptMode is not (CptSettings.None or CptSettings.Download or CptSettings.Upload))
        {
            return Refused("Choose No CPT codes, CPT codes from CMS files, or CPT codes from CMS files and your own AMA file.");
        }

        if (body.CptMode != CptSettings.None && body.Acceptance is null)
        {
            return Refused("Read and accept the license to use CPT content, or choose None.");
        }

        if (body.Webhook is { Length: > 0 } address && Webhooks.Problem(address) is { } webhookProblem)
        {
            return Refused(webhookProblem);
        }

        // One transaction: a choice refused while saving leaves everything as it was. Two Admins finishing at once take
        // turns, and the second is refused rather than overwriting the first.
        await using var transaction = await connection.BeginTransactionAsync();
        if (await Settings.TakeSetupTurnAsync(connection, transaction))
        {
            return Refused("Setup is already finished. Change each choice on its own page.");
        }

        if (body.CptMode != CptSettings.None)
        {
            await CptActions.AcceptAsync(connection, actor, body.CptMode, body.Acceptance!.TextSha256, body.Acceptance.Confirmed, body.Acceptance.EndsOn, today, transaction);
            await CptActions.SetChannelsAsync(connection, actor, body.Channels ?? new CptChannels(), today, transaction);
            foreach (var line in body.AiUse ?? [])
            {
                await CptActions.AttestAiAsync(connection, actor, line.Destination, line.Confirmed, today, transaction);
            }
        }

        if (body.Ingestion is { } settings)
        {
            await Settings.SaveAsync(connection, IngestionSettings.Key, settings, actor, transaction);
        }

        if (body.Ai is { } aiSettings)
        {
            await Settings.SaveAsync(connection, AiSettings.Key, aiSettings, actor, transaction);
        }

        if (body.Webhook is { Length: > 0 } webhook)
        {
            await Webhooks.AddAsync(connection, actor, webhook, transaction);
        }

        await Settings.SaveAsync(connection, SetupState.Key, new SetupState { CompletedAt = clock.GetUtcNow(), CompletedBy = actor, UseMedicareLists = body.UseMedicareLists }, actor, transaction);
        await transaction.CommitAsync();
        await Refresh(context);
        return TypedResults.Ok(await SetupBodyAsync(connection, configuration, clock));
    }

    private static async Task<Ok<AdminStatus>> StatusAsync(
        NpgsqlDataSource database, CatalogService catalog, Snapshots snapshots, RoleDirectory roles, BreakingB.Ai.Foundry foundry, IConfiguration configuration, TimeProvider clock,
        HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        // Before the first snapshot loads, the status says so and still shows everything else.
        var snapshot = snapshots.Current;
        var datasets = snapshot is null ? new DatasetsResponse(null, []) : await catalog.DatasetsAsync(snapshot);
        var dates = snapshot is null ? [] : SystemPricingDates.Of(BreakingB.Engine.PricingEngine.Standard.PricingDates(snapshot));
        return TypedResults.Ok(await AdminStatus.ReadAsync(
            connection, snapshot is not null, datasets, dates, await roles.ListAsync(context.RequestAborted), Addresses.Of(context, configuration), FoundryConnected(configuration),
            await BreakingB.Ai.Evaluations.ModelsAsync(connection, foundry.Models), await foundry.SignedInAsync(context.RequestAborted),
            await BreakingB.Ai.MeaningState.ReadAsync(connection, foundry, clock), clock));
    }

    private static async Task<Ok<BreakingB.Ai.MeaningState>> MeaningAsync(NpgsqlDataSource database, BreakingB.Ai.Foundry foundry, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(await BreakingB.Ai.MeaningState.ReadAsync(connection, foundry, clock));
    }

    private static async Task<Ok<DocumentsResponse>> DocumentsAsync(BreakingB.Ai.PolicyAnalyses analyses, NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        var settings = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        return TypedResults.Ok(new DocumentsResponse(await analyses.DocumentsAsync(), settings.AutoDownload));
    }

    private static async Task<Ok<SettingsResponse>> SettingsAsync(NpgsqlDataSource database, IConfiguration configuration)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(new SettingsResponse(
            SettingsSections.Names, await SettingsSections.ReadAllAsync(connection), WebLookupTermsBody.Current, FoundryConnected(configuration)));
    }

    private static async Task<Results<Ok<SettingsResponse>, ProblemHttpResult>> SaveSettingsAsync(
        string section, JsonElement body, NpgsqlDataSource database, IConfiguration configuration, HttpContext context)
    {
        if (section == CptSettings.Key)
        {
            return Refused("Change CPT content on its own page: it needs the license.");
        }

        var (value, problem) = SettingsSections.Parse(section, body);
        if (value is null)
        {
            return Refused(problem!);
        }

        if (value is AiSettings ai && AiProblem(ai, configuration) is { } aiProblem)
        {
            return Refused(aiProblem);
        }

        await using var connection = await database.OpenConnectionAsync();
        if (value is IngestionSettings ingestion && await UnknownDatasetsAsync(connection, ingestion) is { } unknown)
        {
            return Refused(unknown);
        }

        await Settings.SaveAsync(connection, section, value, Caller.From(context.User).Id);
        await Refresh(context);
        return await SettingsAsync(database, configuration);
    }

    private static async Task<FileContentHttpResult> ExportAsync(NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync();
        var file = new SettingsFile(SettingsFile.Kind, SettingsFile.CurrentVersion, clock.GetUtcNow(), await SettingsSections.ReadAllAsync(connection));
        return TypedResults.File(
            JsonSerializer.SerializeToUtf8Bytes(file, SettingsSections.Strict), "application/json", $"breaking-b-settings-{Today(clock):yyyy-MM-dd}.json");
    }

    private static async Task<Results<Ok<ImportResponse>, ProblemHttpResult>> ImportAsync(
        JsonElement body, NpgsqlDataSource database, IConfiguration configuration, TimeProvider clock, HttpContext context)
    {
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("format", out var format) || format.GetString() != SettingsFile.Kind
            || !body.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != SettingsFile.CurrentVersion
            || !body.TryGetProperty("sections", out var sections) || sections.ValueKind != JsonValueKind.Object)
        {
            return Refused("This is not a Breaking B settings file of a version this release reads.");
        }

        // Every section is checked before any is saved.
        var parsed = new List<(string Name, object Value)>();
        foreach (var section in sections.EnumerateObject())
        {
            var (value, problem) = SettingsSections.Parse(section.Name, section.Value);
            if (value is null)
            {
                return Refused(problem!);
            }

            if (value is AiSettings ai && AiProblem(ai, configuration) is { } aiProblem)
            {
                return Refused(aiProblem);
            }

            parsed.Add((section.Name, value));
        }

        var actor = Caller.From(context.User).Id;
        var notes = new List<string>();
        var applied = new List<string>();
        await using var connection = await database.OpenConnectionAsync();
        foreach (var ingestion in parsed.Select(p => p.Value).OfType<IngestionSettings>())
        {
            if (await UnknownDatasetsAsync(connection, ingestion) is { } unknown)
            {
                return Refused(unknown);
            }
        }

        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var (name, value) in parsed)
        {
            if (value is CptSettings cpt)
            {
                // A license is accepted by a person, never imported (CPT-04).
                var state = await CptState.ReadAsync(connection, Today(clock));
                if (cpt.Mode != state.Settings.Mode)
                {
                    notes.Add("The CPT content mode was not imported: choose it and accept the license on the CPT content page.");
                }

                if (state.Licensed)
                {
                    await CptActions.SetChannelsAsync(connection, actor, cpt.Channels, Today(clock), transaction);
                    applied.Add(name);
                }
                else if (cpt.Channels != new CptChannels())
                {
                    notes.Add("The CPT channels were not imported: they serve CPT content only under an accepted license.");
                }

                continue;
            }

            await Settings.SaveAsync(connection, name, value, actor, transaction);
            applied.Add(name);
        }

        await Audit.AddAsync(connection, actor, "import settings", string.Join(", ", applied), transaction: transaction);
        await transaction.CommitAsync();
        await Refresh(context);
        return TypedResults.Ok(new ImportResponse(applied, notes));
    }

    private static async Task<Ok<AuditResponse>> AuditAsync(
        NpgsqlDataSource database, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? actor, [FromQuery] string? action, [FromQuery] long? before)
    {
        await using var connection = await database.OpenConnectionAsync();
        var (entries, more) = JobEndpoints.Page(await Audit.ReadAsync(connection, from, to, actor, action, before), Audit.PageSize);
        return TypedResults.Ok(new AuditResponse(entries, await Audit.ActionsAsync(connection), more ? entries[^1].Id : null));
    }

    private static async Task<Ok<ReleasesResponse>> ReleasesAsync(
        NpgsqlDataSource database,
        [FromQuery] string? dataset,
        [FromQuery] string? status,
        [FromQuery, Description("Only releases whose last checks found something critical or worth a warning (ADR 0060).")] bool? findings)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(new ReleasesResponse(await Releases.ListAsync(connection, dataset, status, findings ?? false)));
    }

    private static async Task<Accepted<CommandResponse>> CommandAsync(Guid id, CommandBody body, NpgsqlDataSource database, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        var command = await Releases.CommandAsync(connection, Caller.From(context.User).Id, id, body.Action, body.Sha256, body.ReviewedEvent);
        return TypedResults.Accepted((string?)null, new CommandResponse(command, body.Action == "keep" ? "Dismissed. The release stays in use, and you can still roll it back." : "This takes effect at the next data check."));
    }

    private static async Task<Results<Ok<ReleaseChangesResponse>, NotFound>> ChangesAsync(Guid id, NpgsqlDataSource database, InstanceGates gates, HttpContext context)
    {
        var levelOne = await gates.ServesLevelOneAsync(Caller.From(context.User), context.RequestAborted);
        await using var connection = await database.OpenConnectionAsync();
        if (await ReleaseChanges.ReadAsync(connection, id, levelOne) is not { } changes)
        {
            return TypedResults.NotFound();
        }

        var day = changes.From ?? DateOnly.MinValue;
        var described = await SearchService.PrimaryAsync(connection, [.. changes.Largest.Select(c => c.Code).OfType<string>().Distinct().Select(c => (c, day))], levelOne);
        return TypedResults.Ok(new ReleaseChangesResponse(
            changes.ComparedWith,
            changes.ComparedWithLater,
            changes.WithOwnEarlierCopy,
            changes.AsPart,
            [.. changes.Largest.Select(c => new AmountChangeBody(
                c.Item, c.Title ?? (c.Code is { } code ? described.GetValueOrDefault((code, day))?.Text : null), c.Amount, Dollars(c.Before), Dollars(c.Now)))],
            changes.Removed is { } removed ? new RemovedBody(removed.Count, removed.Of, removed.Items, removed.Pairs, removed.Altered, removed.FromNoPart, removed.WithoutLevelOne) : null,
            changes.WithoutLevelOne,
            Uri.TryCreate(changes.Page, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps ? page : null));

        static string Dollars(decimal amount) => amount.ToString("0.00##", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Whether the request supplies a release's file, which has its own body limit.</summary>
    public static bool IsImport(PathString path) =>
        path.StartsWithSegments(Path + "/releases") && path.Value!.EndsWith("/import", StringComparison.Ordinal);

    private static async Task<Results<Accepted<CommandResponse>, ProblemHttpResult>> ImportFileAsync(
        Guid id, IFormFile file, NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        if (file.Length == 0 || file.Length > ImportMostBytes)
        {
            return Refused($"Supply a file of at most {ImportMostBytes / 1_000_000} MB.");
        }

        // The checks a download gets first (ING-21); ingestion repeats them with the dataset's own limits.
        await using var content = file.OpenReadStream();
        var head = new byte[FileFormats.HeadLength];
        var read = await content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, context.RequestAborted);
        if (FileFormats.Mismatch(FileFormat.Zip, null, head.AsSpan(0, read)) is { } problem)
        {
            return Refused($"This is not a CMS file: {problem}.");
        }

        content.Position = 0;
        var sha256 = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(content, context.RequestAborted));
        content.Position = 0;
        var name = System.IO.Path.GetFileName(file.FileName) is { Length: > 0 and <= 255 } n ? n : "file.zip";
        await using var connection = await database.OpenConnectionAsync();
        var free = (await DefinitionStore.ActiveAsync(connection))
            .Where(a => a.Definition.Terms.LevelOne == LevelOneContent.Absent).Select(a => a.Definition.Dataset).ToHashSet(StringComparer.Ordinal);
        var command = await Releases.ImportAsync(
            connection, Caller.From(context.User).Id, id, name, sha256, content, free, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        return TypedResults.Accepted((string?)null, new CommandResponse(command, "The file is checked and loaded at the next data check."));
    }

    private static async Task<Ok<SourcesResponse>> SourcesAsync(NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        var problems = await DefinitionStore.PageProblemsAsync(connection);
        return TypedResults.Ok(new SourcesResponse([.. (await DefinitionStore.ActiveAsync(connection))
            .OrderBy(a => a.Definition.Dataset, StringComparer.Ordinal)
            .Select(a => new SourceItem(a.Definition.Dataset, a.Definition.Title, a.Definition.Version, a.Origin ?? "built_in", a.ApprovedBy, a.Definition.LandingPages,
                a.Definition.Terms.Source, problems.GetValueOrDefault(a.Definition.Dataset), problems.TryGetValue(a.Definition.Dataset, out var problem) && DefinitionStore.MayHaveMoved(problem)))]));
    }

    private static async Task<Ok<SourcesResponse>> MoveAsync(string dataset, LandingPagesBody body, NpgsqlDataSource database, HttpContext context)
    {
        await using (var connection = await database.OpenConnectionAsync())
        {
            await DefinitionStore.MoveLandingPagesAsync(connection, dataset, [.. body.LandingPages.Select(p => p.Trim())], Caller.From(context.User).Id);
        }

        return await SourcesAsync(database);
    }

    /// <summary>
    /// Source location search (AI-15): one web search from the dataset's name and release period; each candidate on the
    /// official-host allowlist is fetched and checked by ingestion's own reading of the dataset's pages, until one is
    /// proposed. Candidates off the allowlist are never fetched, and their addresses are not shown (AI-07).
    /// </summary>
    private static async Task<Results<Ok<LocateSourceResponse>, ProblemHttpResult>> LocateAsync(
        string dataset, LocateSourceBody body, BreakingB.Ai.SourceLocator locator, NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        SourceDefinition definition;
        await using (var connection = await database.OpenConnectionAsync())
        {
            definition = (await DefinitionStore.ActiveAsync(connection)).SingleOrDefault(a => a.Definition.Dataset == dataset)?.Definition
                ?? throw new AdminException($"There is no dataset {dataset}.");
            if (await DefinitionStore.PageProblemAsync(connection, dataset) is not { } wrong || !DefinitionStore.MayHaveMoved(wrong))
            {
                throw new AdminException("This dataset's landing pages can be read, so there is nothing to search for.");
            }
        }

        if (await locator.AvailableAsync(context.RequestAborted) is { } off)
        {
            return (ProblemHttpResult)Problems.AiUnavailable(context, off.Reason, off.Message, false);
        }

        var sent = BreakingB.Ai.SourceLocator.Sent(definition.Title, clock.GetUtcNow().Year);
        if (!body.Approved)
        {
            return TypedResults.Ok(new LocateSourceResponse(false, sent, [], BreakingB.Ai.WebLookup.Backend));
        }

        var (candidates, problem) = await locator.SearchAsync(definition.Title, clock.GetUtcNow().Year, context.RequestAborted);
        if (problem is not null)
        {
            return (ProblemHttpResult)Problems.AiUnavailable(context, problem.Reason, problem.Message, problem == BreakingB.Ai.Unavailable.Busy || problem == BreakingB.Ai.Unavailable.Failed);
        }

        var results = new List<LocateCandidate>();
        foreach (var candidate in candidates)
        {
            if (!SourceLocations.OwnSite(definition, candidate))
            {
                results.Add(new LocateCandidate(null, "rejected", "Not an official page over HTTPS on the site the dataset is published on; it was not fetched.", null));
                continue;
            }

            var (page, failure) = await locator.FetchAsync(candidate, context.RequestAborted);
            if (page is null)
            {
                results.Add(new LocateCandidate(null, "rejected", $"It could not be read: {failure}", null));
                continue;
            }

            var verdict = SourceLocations.Check(definition, page.Address, page.Markup);
            if (!verdict.Proposed)
            {
                results.Add(new LocateCandidate(page.Address, verdict.Status, verdict.Reason, null));
                continue;
            }

            await using var connection = await database.OpenConnectionAsync();
            var proposal = await DefinitionStore.ProposeLandingPagesAsync(connection, dataset, [page.Address.AbsoluteUri], Caller.From(context.User).Id);
            results.Add(new LocateCandidate(page.Address, verdict.Status, verdict.Reason, proposal));
            break;
        }

        return TypedResults.Ok(new LocateSourceResponse(true, sent, results, BreakingB.Ai.WebLookup.Backend));
    }

    private static async Task<Results<ContentHttpResult, NotFound>> DefinitionAsync(string dataset, NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        return (await DefinitionStore.ActiveAsync(connection)).SingleOrDefault(a => a.Definition.Dataset == dataset) is { } active
            ? TypedResults.Text(active.Definition.Yaml, "application/yaml; charset=utf-8")
            : TypedResults.NotFound();
    }

    private static async Task<Ok<MappingsResponse>> MappingsAsync(NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(new MappingsResponse(await DefinitionStore.WaitingAsync(connection)));
    }

    private static async Task<Results<Ok<MappingProposalResponse>, ProblemHttpResult>> ProposeMappingAsync(
        Guid id, BreakingB.Ai.MappingProposals proposals, NpgsqlDataSource database, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        var held = await Releases.HeldLayoutAsync(connection, id) ?? throw new AdminException("Propose a mapping for a held release.");
        if (held.Diff is null)
        {
            throw new AdminException("No layout change was recorded for this release, so there is nothing to map.");
        }

        var active = (await DefinitionStore.ActiveAsync(connection)).Single(a => a.Definition.Dataset == held.Dataset).Definition;
        var (proposal, problem) = await proposals.ProposeAsync(held.Title, active.Yaml, held.Diff, !held.NeedsLicense, context.RequestAborted);
        if (problem is not null)
        {
            return (ProblemHttpResult)Problems.AiUnavailable(context, problem.Reason, problem.Message,
                problem == BreakingB.Ai.Unavailable.Busy || problem == BreakingB.Ai.Unavailable.Failed);
        }

        string yaml;
        try
        {
            yaml = active.WithFiles(proposal!.FilesYaml);
            SourceDefinition.Read(yaml);
        }
        catch (InvalidDataException e)
        {
            throw new AdminException($"Foundry's proposal is not a valid mapping, so it was not saved: {e.Message}");
        }

        // What the model was unsure of travels with the proposal, as comments the Admin reads before deciding.
        var header = string.Concat(
            [$"# Proposed by Foundry ({proposal.Model ?? "unknown model"}, {BreakingB.Ai.MappingProposals.PromptVersion}) for release {id}.\n",
             .. proposal.Notes.Select(n => $"# Unsure: {n}\n")]);
        var actor = Caller.From(context.User).Id;
        var saved = await DefinitionStore.SaveEditAsync(connection, header + yaml, actor, source: "foundry", detail: BreakingB.Ai.MappingProposals.PromptVersion);
        var trial = await DefinitionStore.TrialAsync(connection, saved, id, actor);
        return TypedResults.Ok(new MappingProposalResponse(
            saved, trial, proposal.Notes, proposal.Model, BreakingB.Ai.MappingProposals.PromptVersion, await DefinitionStore.WaitingAsync(connection)));
    }

    private static async Task<Results<Ok<BreakingB.Ai.PolicyAnalysisBody>, ProblemHttpResult>> AnalyzeAsync(
        string id, BreakingB.Ai.PolicyAnalyses analyses, HttpContext context)
    {
        var (analysis, problem) = await analyses.AnalyzeAsync(id, Caller.From(context.User).Id, context.RequestAborted);
        return problem is null
            ? TypedResults.Ok(analysis!)
            : (ProblemHttpResult)Problems.AiUnavailable(context, problem.Reason, problem.Message,
                problem == BreakingB.Ai.Unavailable.Busy || problem == BreakingB.Ai.Unavailable.Failed);
    }

    private static async Task<Ok<PolicyAnalysesResponse>> DismissAnalysisAsync(Guid id, BreakingB.Ai.PolicyAnalyses analyses, HttpContext context)
    {
        await analyses.DismissAsync(id, Caller.From(context.User).Id);
        return TypedResults.Ok(new PolicyAnalysesResponse(await analyses.ListAsync()));
    }

    private static async Task<Ok<MappingsResponse>> EditMappingAsync(MappingEditBody body, NpgsqlDataSource database, HttpContext context)
    {
        await using (var connection = await database.OpenConnectionAsync())
        {
            await DefinitionStore.SaveEditAsync(connection, body.Yaml, Caller.From(context.User).Id);
        }

        return await MappingsAsync(database);
    }

    private static async Task<Ok<MappingsResponse>> TryMappingAsync(Guid id, MappingTrialBody body, NpgsqlDataSource database, HttpContext context)
    {
        await using (var connection = await database.OpenConnectionAsync())
        {
            await DefinitionStore.TrialAsync(connection, id, body.ReleaseId, Caller.From(context.User).Id);
        }

        return await MappingsAsync(database);
    }

    private static async Task<Ok<MappingsResponse>> DecideMappingAsync(Guid id, MappingDecisionBody body, NpgsqlDataSource database, HttpContext context)
    {
        await using (var connection = await database.OpenConnectionAsync())
        {
            var actor = Caller.From(context.User).Id;
            switch (body.Action)
            {
                case "approve":
                    await DefinitionStore.ApproveAsync(connection, id, actor);
                    break;
                case "reject":
                    await DefinitionStore.RejectAsync(connection, id, actor);
                    break;
                default:
                    throw new AdminException("Approve or reject.");
            }

            // A decision on a proposal from Foundry counts toward the AI dashboard's acceptance (OBS-03).
            var detail = await DefinitionStore.ProposalAsync(connection, id);
            if (detail is not null)
            {
                BreakingB.Ai.AiTelemetry.Decided(detail == "source location" ? "source_location" : "mapping", body.Action == "approve" ? "accepted" : "rejected");
            }
        }

        return await MappingsAsync(database);
    }

    private static async Task<Ok<WebhooksResponse>> WebhooksAsync(NpgsqlDataSource database)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(new WebhooksResponse(await Webhooks.ListAsync(connection)));
    }

    // Ingestion carries it out, as every request about data; the Status page follows it.
    private static async Task<Accepted<FileCheck>> CheckFilesAsync(NpgsqlDataSource database, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        await FileChecks.RequestAsync(connection, Caller.From(context.User).Id);
        return TypedResults.Accepted((string?)null, (await FileChecks.ReadAsync(connection))!);
    }

    private static async Task<Ok<WebhooksResponse>> AddWebhookAsync(WebhookBody body, NpgsqlDataSource database, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        await Webhooks.AddAsync(connection, Caller.From(context.User).Id, body.Address.Trim());
        return TypedResults.Ok(new WebhooksResponse(await Webhooks.ListAsync(connection)));
    }

    private static async Task<Ok<WebhooksResponse>> RemoveWebhookAsync(Guid id, NpgsqlDataSource database, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        await Webhooks.RemoveAsync(connection, Caller.From(context.User).Id, id);
        return TypedResults.Ok(new WebhooksResponse(await Webhooks.ListAsync(connection)));
    }

    private static async Task<Results<Ok<WebhookTestResponse>, NotFound>> TestWebhookAsync(
        Guid id, NpgsqlDataSource database, WebhookSender sender, IConfiguration configuration, TimeProvider clock, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        if (await Webhooks.AddressAsync(connection, id) is not { } address)
        {
            return TypedResults.NotFound();
        }

        var link = new Uri(Addresses.Of(context, configuration).App, "admin/status");
        var (delivered, outcome) = await sender.SendAsync(
            address, new WebhookEvent("test", "test", null, "A test from Breaking B.", clock.GetUtcNow(), link), context.RequestAborted);
        return TypedResults.Ok(new WebhookTestResponse(delivered, outcome));
    }

    private static async Task<Ok<RoleList>> RolesAsync(RoleDirectory roles, HttpContext context) =>
        TypedResults.Ok(await roles.ListAsync(context.RequestAborted));

    private static async Task<Ok<LicensesBody>> LicensesAsync(NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(await LicensesBody.ReadAsync(connection, Today(clock)));
    }

    private static async Task<Ok<LicensesBody>> AcceptLicensesAsync(LicenseChoicesBody body, NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        var contractors = await LicensesBody.ContractorsAsync(connection);
        await Licenses.AcceptAsync(
            connection, Caller.From(context.User).Id, [.. (body.Choices ?? []).Select(c => new LicenseChoice(c?.License ?? "", c?.TextSha256 ?? "", c?.Confirmed ?? []))], contractors, Today(clock),
            body.Channels, [.. (body.AiUse ?? []).Select(u => new AiUse(u?.Destination ?? "", u?.Confirmed ?? ""))]);
        await Refresh(context);
        return TypedResults.Ok(await LicensesBody.ReadAsync(connection, Today(clock)));
    }

    private static async Task<Ok<LicensesBody>> WithdrawLicenseAsync(string license, NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        await Licenses.WithdrawAsync(connection, Caller.From(context.User).Id, license, Today(clock));
        await Refresh(context);
        return TypedResults.Ok(await LicensesBody.ReadAsync(connection, Today(clock)));
    }

    private static async Task<Ok<CptBody>> CptAsync(NpgsqlDataSource database, TimeProvider clock, IConfiguration configuration)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(await CptBodyAsync(connection, Today(clock), configuration));
    }

    private static Task<Ok<CptBody>> AcceptAsync(AcceptanceBody body, NpgsqlDataSource database, TimeProvider clock, HttpContext context) =>
        CptChangeAsync(database, clock, context, (connection, today) =>
            CptActions.AcceptAsync(connection, Caller.From(context.User).Id, body.Mode, body.TextSha256, body.Confirmed, body.EndsOn, today));

    private static Task<Ok<CptBody>> WithdrawAsync(NpgsqlDataSource database, TimeProvider clock, HttpContext context) =>
        CptChangeAsync(database, clock, context, (connection, today) => CptActions.WithdrawAsync(connection, Caller.From(context.User).Id, today));

    private static Task<Ok<CptBody>> ChannelsAsync(CptChannels body, NpgsqlDataSource database, TimeProvider clock, HttpContext context) =>
        CptChangeAsync(database, clock, context, (connection, today) => CptActions.SetChannelsAsync(connection, Caller.From(context.User).Id, body, today));

    private static Task<Ok<CptBody>> AttestAiAsync(AiUseBody body, NpgsqlDataSource database, TimeProvider clock, HttpContext context) =>
        CptChangeAsync(database, clock, context, (connection, today) => CptActions.AttestAiAsync(connection, Caller.From(context.User).Id, body.Destination, body.Confirmed, today));

    private static Task<Ok<CptBody>> WithdrawAiAsync(string destination, NpgsqlDataSource database, TimeProvider clock, HttpContext context) =>
        CptChangeAsync(database, clock, context, (connection, _) => CptActions.WithdrawAiAsync(connection, Caller.From(context.User).Id, destination));

    private static async Task<Results<Ok<CptBody>, ProblemHttpResult>> UploadAsync(
        IFormFile file, [FromForm] int editionYear, NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        if (file.Length is 0 or > UploadFormat.MostBytes)
        {
            return Refused($"Upload a file of at most {UploadFormat.MostBytes / 1_000_000} MB.");
        }

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, context.RequestAborted);
        await using var connection = await database.OpenConnectionAsync();
        await CptActions.UploadAsync(connection, Caller.From(context.User).Id, System.IO.Path.GetFileName(file.FileName), buffer.ToArray(), editionYear, Today(clock));
        await Refresh(context);
        return TypedResults.Ok(await CptBodyAsync(connection, Today(clock), context.RequestServices.GetRequiredService<IConfiguration>()));
    }

    private static async Task<Results<Ok<CptBody>, ProblemHttpResult>> RemoveAsync(RemovalBody body, NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        if (body.Confirmation != RemovalConfirmation)
        {
            return Refused($"Type \"{RemovalConfirmation}\" to confirm. This cannot be undone.");
        }

        await using var connection = await database.OpenConnectionAsync();

        // Bulk jobs with a Level I line go first, inputs and results together, so a failed removal is simply asked again.
        await BreakingB.Bulk.Data.JobStore.DeleteLevelOneAsync(connection, clock.GetUtcNow());
        context.RequestServices.GetRequiredService<JobCleanup>().Wake();
        await CptActions.RemoveAllAsync(connection, Caller.From(context.User).Id, Today(clock));
        await Refresh(context);
        return TypedResults.Ok(await CptBodyAsync(connection, Today(clock), context.RequestServices.GetRequiredService<IConfiguration>()));
    }

    private static async Task<Ok<PaymentModifiersBody>> PaymentModifiersAsync(NpgsqlDataSource database, TimeProvider clock)
    {
        await using var connection = await database.OpenConnectionAsync();
        return TypedResults.Ok(await PaymentModifiersBody.ReadAsync(connection, Today(clock)));
    }

    private static async Task<Ok<PaymentModifiersBody>> ConfirmModifiersAsync(PaymentModifierConfirmation body, NpgsqlDataSource database, TimeProvider clock, HttpContext context)
    {
        await using var connection = await database.OpenConnectionAsync();
        await PaymentModifiers.ConfirmAsync(connection, Caller.From(context.User).Id, body.Modifiers, body.Seen, Today(clock), body.Version);
        await context.RequestServices.GetRequiredService<Snapshots>().RefreshListsAsync(connection);
        await Refresh(context);
        return TypedResults.Ok(await PaymentModifiersBody.ReadAsync(connection, Today(clock)));
    }

    private static async Task<Ok<CptBody>> CptChangeAsync(NpgsqlDataSource database, TimeProvider clock, HttpContext context, Func<NpgsqlConnection, DateOnly, Task> change)
    {
        await using var connection = await database.OpenConnectionAsync();
        await change(connection, Today(clock));
        await Refresh(context);
        return TypedResults.Ok(await CptBodyAsync(connection, Today(clock), context.RequestServices.GetRequiredService<IConfiguration>()));
    }

    private static async Task<CptBody> CptBodyAsync(NpgsqlConnection connection, DateOnly today, IConfiguration configuration)
    {
        var state = await CptState.ReadAsync(connection, today);
        var ai = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
        return CptBody.Of(state, await CptActions.PendingRemovalAsync(connection), FoundryConnected(configuration), ai.LookupOn);
    }

    /// <summary>Applies a change on this replica at once; others see it within <see cref="InstanceGates.Fresh"/> or their next refresh.</summary>
    private static async Task Refresh(HttpContext context)
    {
        await context.RequestServices.GetRequiredService<LoadPermissions>().RefreshAsync(context.RequestAborted);
        await context.RequestServices.GetRequiredService<InstanceGates>().RefreshAsync(context.RequestAborted);
    }

    /// <summary>An Admin action refused for a reason the Admin can act on: 400 with the reason.</summary>
    private static async ValueTask<object?> Refusals(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (AdminException e)
        {
            return Refused(e.Message);
        }
        catch (InvalidDataException e)
        {
            return Refused(e.Message);
        }
        catch (NpgsqlException e) when (ApiEndpoints.Passing(e))
        {
            return Problems.Unavailable(context.HttpContext, ApiEndpoints.WhyUnavailable(e));
        }
    }

    private static ProblemHttpResult Refused(string detail) => TypedResults.Problem(
        title: "The change was not made", detail: detail, statusCode: StatusCodes.Status400BadRequest, type: "/problems/admin-refused");

    /// <summary>Settings of single datasets name only datasets this instance has a definition of, or say which do not.</summary>
    private static async Task<string?> UnknownDatasetsAsync(NpgsqlConnection connection, IngestionSettings settings)
    {
        if (settings.Datasets.Count == 0)
        {
            return null;
        }

        var known = (await DefinitionStore.ActiveAsync(connection)).Select(a => a.Definition.Dataset).ToHashSet(StringComparer.Ordinal);
        var unknown = settings.Datasets.Keys.Where(d => !known.Contains(d)).Order(StringComparer.Ordinal).ToList();
        return unknown.Count == 0 ? null : $"No dataset has the ID {string.Join(", ", unknown)}. Use the IDs the Sources screen lists.";
    }

    private static string? AiProblem(AiSettings ai, IConfiguration configuration) =>
        ai.Enabled && !FoundryConnected(configuration) ? "AI features need a Foundry resource, and none is connected to this instance." : null;

    private static bool FoundryConnected(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration["Foundry:Endpoint"]);

    private static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
}

/// <summary>The settings file's frame, so an import knows what it reads.</summary>
public sealed record SettingsFile(string Format, int Version, DateTimeOffset ExportedAt, IReadOnlyDictionary<string, object> Sections)
{
    public const string Kind = "breaking-b-settings";
    public const int CurrentVersion = 1;
}

public sealed record SettingsResponse(
    IReadOnlyList<string> Order,
    IReadOnlyDictionary<string, object> Sections,
    WebLookupTermsBody WebLookupTerms,
    [property: Description("Whether a Foundry resource is connected, which AI features need.")] bool FoundryConnected);

/// <summary>The terms shown before web lookup is turned on (AI-04): confirm them by saving their id as ai.webLookupTerms.</summary>
public sealed record WebLookupTermsBody(string Id, string Backend, string Text, IReadOnlyList<Uri> Links)
{
    public static readonly WebLookupTermsBody Current = new(LookupTerms.Id, LookupTerms.Backend, LookupTerms.Text, LookupTerms.Links);
}

public sealed record ImportResponse(
    [property: Description("The sections saved.")] IReadOnlyList<string> Applied,
    [property: Description("What was not imported, and why.")] IReadOnlyList<string> Notes);

public sealed record AuditResponse(IReadOnlyList<AuditEntry> Entries, IReadOnlyList<string> Actions, [property: Description("Pass as before for the next page.")] long? Next);

public sealed record ReleasesResponse(IReadOnlyList<AdminRelease> Releases);

public sealed record CommandBody(
    [property: Description("approve, keep, reject, retry or roll_back. keep answers the critical findings of a published release.")] string Action,
    [property: Description("For an approval: the file reviewed.")] string? Sha256,
    [property: Description("For an approval: the release's last step when reviewed.")] long? ReviewedEvent);

public sealed record CommandResponse(Guid Id, string Detail);

public sealed record AcceptanceBody(
    [property: Description("download or upload.")] string Mode,
    [property: Description("The license text's SHA-256, as shown.")] string TextSha256,
    [property: Description("Each statement confirmed, exactly as shown, in order.")] IReadOnlyList<string> Confirmed,
    [property: Description("Only when the license states an end date.")] DateOnly? EndsOn);

/// <summary>The licenses an Admin accepts at once on the checklist (ADR 0047), with where CPT content shows and the AI use confirmed with them.</summary>
public sealed record LicenseChoicesBody(
    [property: Description("The licenses to accept; empty to save only the rest, under the CPT license in force.")] IReadOnlyList<LicenseChoiceBody> Choices,
    [property: Description("Where CPT content is served from now on; without it, nothing changes.")] CptChannels? Channels = null,
    [property: Description("Each AI use of CPT content confirmed. All is saved, or nothing is.")] IReadOnlyList<AiUseBody>? AiUse = null);

public sealed record LicenseChoiceBody(
    [property: Description("The license's id, as listed: ama, ada or a contractor dataset.")] string License,
    [property: Description("The text's SHA-256, as shown.")] string TextSha256,
    [property: Description("Each statement confirmed, exactly as shown, in order.")] IReadOnlyList<string> Confirmed);

public sealed record AiUseBody([property: Description("foundry, mcp or web_search.")] string Destination, string Confirmed);

public sealed record SourcesResponse(IReadOnlyList<SourceItem> Sources);

public sealed record LocateSourceBody
{
    [Description("Send true only after reviewing what would be sent and its cost; without it, nothing is sent.")]
    public bool Approved { get; init; }
}

/// <summary>What source location search sends, and what each candidate page turned out to be (AI-15).</summary>
public sealed record LocateSourceResponse(
    [property: Description("Whether the search ran; false for a preview.")] bool Approved,
    [property: Description("Exactly what is or was sent to Foundry: the dataset's name and the release period.")] IReadOnlyDictionary<string, string> Sent,
    [property: Description("The candidates in the order checked, up to the first one proposed.")] IReadOnlyList<LocateCandidate> Candidates,
    BreakingB.Ai.LookupBackendBody Backend);

public sealed record LocateCandidate(
    [property: Description("The page Breaking B fetched; null for a candidate it did not fetch.")] Uri? Url,
    [property: Description("proposed, held or rejected.")] string Status,
    string Reason,
    [property: Description("The waiting source definition to approve or reject under mappings (ADM-05).")] Guid? Proposal);

public sealed record SourceItem(
    string Dataset,
    string Title,
    int Version,
    [property: Description("built_in, manual, mapping_pack or foundry.")] string Origin,
    string? ApprovedBy,
    IReadOnlyList<string> LandingPages,
    [property: Description("The page whose terms are checked before each download (ING-20).")] string TermsSource,
    [property: Description("What was wrong at the last check for new releases or corrections (ING-14); null when nothing was.")] string? PageProblem = null,
    [property: Description("Whether the landing pages may have moved, so that a web search for the new page can be offered (AI-15).")] bool MayHaveMoved = false);

public sealed record LandingPagesBody([property: Description("The new landing pages, each an https:// address on the official site the dataset is published on.")] IReadOnlyList<string> LandingPages);

public sealed record MappingsResponse(IReadOnlyList<WaitingDefinition> Waiting);

public sealed record DocumentsResponse(
    IReadOnlyList<BreakingB.Ai.DocumentBody> Documents,
    [property: System.ComponentModel.Description("Whether Breaking B downloads documents: each check does so last, after the price files, unless an Admin turned automatic downloads off.")] bool AutoDownload);

public sealed record PolicyAnalysesResponse(IReadOnlyList<BreakingB.Ai.PolicyAnalysisBody> Analyses);

/// <summary>A Foundry mapping proposal, saved to wait for an Admin, with the trial queued on its release (AI-05).</summary>
public sealed record MappingProposalResponse(
    [property: Description("The waiting source definition.")] Guid Id,
    [property: Description("The trial queued on the held release; ingestion runs every check and changes nothing.")] Guid Trial,
    [property: Description("What the model was unsure of; also comments at the top of the definition.")] IReadOnlyList<string> Notes,
    string? Model,
    string PromptVersion,
    IReadOnlyList<WaitingDefinition> Waiting);

public sealed record MappingEditBody(
    [property: Description("The whole source definition in YAML, as GET sources/{dataset}/definition gives it, with a higher version.")] string Yaml);

public sealed record MappingTrialBody([property: Description("A held release of the definition's dataset that has its file.")] Guid ReleaseId);

public sealed record MappingDecisionBody([property: Description("approve or reject. Ingestion's next check reads a held release with an approved definition.")] string Action);

public sealed record WebhooksResponse(IReadOnlyList<Webhook> Webhooks);

public sealed record WebhookBody([property: Description("A public https:// address on port 443. It is shown masked from now on.")] string Address);

public sealed record WebhookTestResponse(bool Delivered, [property: Description("How the address answered, such as Answered 204.")] string Outcome);

public sealed record RemovalBody([property: Description($"The words \"{AdminEndpoints.RemovalConfirmation}\".")] string Confirmation);

public sealed record SetupBody(
    [property: Description("none, download or upload.")] string CptMode,
    AcceptanceBody? Acceptance,
    CptChannels? Channels,
    IReadOnlyList<AiUseBody>? AiUse,
    IngestionSettings? Ingestion,
    AiSettings? Ai,
    [property: Description("An optional webhook for notices (ADR 0017): a public https:// address.")] string? Webhook = null,
    [property: Description("Use the payment modifiers and code lists CMS's documents name as soon as each is first read (ADR 0021), confirmed in the caller's name. One CMS changes later still waits for an Admin.")] bool UseMedicareLists = false);

public sealed record SetupResponse(
    bool Complete,
    DateTimeOffset? CompletedAt,
    string? CompletedBy,
    CptBody Cpt,
    IngestionSettings Ingestion,
    AiSettings Ai,
    [property: Description("Whether a Foundry resource is connected, which AI features need.")] bool FoundryConnected,
    WebLookupTermsBody WebLookupTerms);
