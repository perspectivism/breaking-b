using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>A web lookup: lines and the fields to look up for each, previewed until approved (AI-04).</summary>
public sealed record LookupBody
{
    [Description("Send true only after showing the preview to the user and getting their approval for exactly these lines and fields. Without it, the response is the preview and nothing is sent.")]
    public bool Approved { get; init; }

    [Description("The lines, as sent to /price. Needed for description and rate lookups.")]
    public PriceRequestBody? Request { get; init; }

    [Description("The lines and fields to look up, at most 50.")]
    public IReadOnlyList<LookupItemBody> Items { get; init; } = [];
}

public sealed record LookupItemBody
{
    [Description("The line's ID in the request, or a new label for a phrase.")]
    public string Line { get; init; } = "";

    [Description("code, description, rate or priceReference.")]
    public IReadOnlyList<string> Fields { get; init; } = [];

    [Description("For a code: the service in words, at most 200 characters.")]
    public string? Phrase { get; init; }

    [Description("For a code: the date of service; today when omitted.")]
    public DateOnly? DateOfService { get; init; }

    [Description("For a price reference: the provider's name, at most 200 characters; any provider when omitted.")]
    public string? Provider { get; init; }
}

/// <summary>The preview, or what each field ended as, and the findings (AI-04, AI-16).</summary>
public sealed record LookupResponse(
    [property: Description("Whether the lookup ran; false for a preview.")] bool Approved,
    [property: Description("Each line's fields: what would be sent, or how each ended.")] IReadOnlyList<LookupLineBody> Lines,
    LookupLimitsBody Limits,
    [property: Description("The search backend and its terms, shown under the preview.")] LookupBackendBody Backend,
    [property: Description("Findings, apart from any amount fields of a result (AI-04).")] IReadOnlyList<FindingBody> ExternalFindings);

public sealed record LookupLineBody(string Line, IReadOnlyList<LookupFieldBody> Fields);

public sealed record LookupFieldBody(
    string Field,
    [property: Description("Preview: eligible or notEligible. After: found, noMatch, failed, skipped or notEligible.")] string Status,
    [property: Description("Why it is not eligible, failed or skipped.")] string? Reason,
    [property: Description("Exactly what is or was sent to Foundry; empty when nothing is.")] IReadOnlyDictionary<string, string> Sent,
    [property: Description("The findings for this field.")] IReadOnlyList<Guid> Findings,
    [property: Description("Whether the findings came from the lookup cache, at no cost.")] bool Cached,
    [property: Description("For a code: the codes loaded for the date that are for the phrase, best first. Breaking B's own code search found them, so the web was not searched. Their descriptions: POST /api/v1/codes/search.")] IReadOnlyList<string>? Codes = null);

public sealed record LookupLimitsBody(
    [property: Description("Requests the batch may send.")] int BatchRequests,
    [property: Description("Billable searches after which the batch starts no more requests.")] int BatchSearches,
    [property: Description("Thresholds are soft: requests already sent can pass them.")] bool Soft,
    [property: Description("reported when the backend reports billable searches; unknown otherwise.")] string Usage);

public sealed record LookupBackendBody(string Name, Uri Terms, string Note);

/// <summary>A web lookup finding, with its source and verification status (AI-04, EXP-09).</summary>
public sealed record FindingBody(
    Guid Id,
    [property: Description("code, description, rate or priceReference.")] string Kind,
    [property: Description("The line it was looked up for.")] string? Line,
    [property: Description("verified or unverified; for a price reference also linkOnly: a page to check, with no amount.")] string Status,
    string Label,
    string Code,
    string? Description,
    [property: Description("A decimal string, for a rate. A reference: never in totals.")] string? Amount,
    string? AmountType,
    string? Unit,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    string? State,
    string? Locality,
    string? Setting,
    IReadOnlyList<string> Modifiers,
    [property: Description("For a price reference: the provider that publishes it.")] string? Provider,
    [property: Description("The words on the page that state it, at most 200 characters; null for a link only.")] string? Quote,
    [property: Description("Which checks failed, when unverified.")] IReadOnlyList<string> UnverifiedBecause,
    FindingSourceBody Source,
    [property: Description("Whether Use this rate is offered: send it as suppliedRate with source web_lookup and this ID (ENG-13).")] bool MayUse,
    [property: Description("Whether it is shared with other users of this instance (AI-16).")] bool Shared,
    DateTimeOffset ExpiresAt,
    [property: Description("How it is shown for its line, when not as a finding to use: a dated reference, or the link alone (AI-04).")] string? Note = null)
{
    /// <summary>Whether its record is marked as possibly holding Level I content (CPT-10); never sent to callers.</summary>
    [JsonIgnore]
    public bool HoldsLevelOne { get; init; }
}

/// <summary>The page Breaking B fetched itself, from its provenance records (AI-07).</summary>
public sealed record FindingSourceBody(Uri Url, string Publisher, DateTimeOffset RetrievedAt);

/// <summary>A lookup an agent asked for (MCP-01): what would be sent, and once its person confirms it, how it ended.</summary>
public sealed record LookupApprovalBody(
    Guid Id,
    [property: Description("pending, confirmed or expired.")] string Status,
    DateTimeOffset ExpiresAt,
    [property: Description("What would be sent, as the person sees it before confirming.")] LookupResponse Preview,
    [property: Description("The outcomes, once confirmed and run.")] LookupResponse? Outcome);

/// <summary>A planned field: eligible with what to look up, or not with why.</summary>
public sealed record PlannedField(string Line, string Field, Wanted? Wanted, string? Reason);

/// <summary>A lookup plan, or the request errors that prevent one.</summary>
public sealed record LookupPlan(IReadOnlyList<PlannedField> Fields, IReadOnlyList<FieldError> Errors, bool LevelOne);

/// <summary>
/// Web lookup (AI-04): fills a missing code, description or rate with findings Breaking B reads from pages it fetches
/// itself, after the user approves exactly what is sent. Findings are references, never amounts in a result; a rate
/// enters an estimate only through Use this rate (ENG-13). Cached findings are reused at no cost (AI-16).
/// </summary>
public sealed partial class WebLookup(
    NpgsqlDataSource database, Gate gate, PageFetcher fetcher, PricingService pricing, LocationService locations, CodeFinder finder, TimeProvider clock)
{
    public const string Feature = "web_lookup";
    public const string PromptVersion = "web-lookup-1";

    public const string DentalNotEnabled = "Dental codes are not looked up here. An Admin can accept the ADA license on the Licenses page (CPT-11).";
    public const int MostItems = 50;
    public const int MostPhrase = 200;
    public const int MostFetched = 3;
    public const int MostTried = 5;

    /// <summary>
    /// How long a finding lasts when its source's recorded terms do not permit storing it: long enough for the person who
    /// ran the lookup to use it, never reused by another lookup, and then deleted (AI-16, ADR 0051).
    /// </summary>
    public static readonly TimeSpan LookupOnlyKept = TimeSpan.FromHours(24);

    /// <summary>How long a finding of a kind is kept when its source's terms permit storing it: the Admin's setting (AI-16).</summary>
    public static TimeSpan Kept(string kind, AiSettings settings) => TimeSpan.FromDays(kind switch
    {
        LookupFields.Code => settings.CodeFindingDays,
        LookupFields.Description => settings.DescriptionFindingDays,
        LookupFields.PriceReference => settings.PriceFindingDays,
        _ => settings.RateFindingDays,
    });

    public static readonly LookupBackendBody Backend = new(
        "Web IQ, through Foundry's web search tool",
        new Uri("https://www.microsoft.com/en-us/webiq/webiq-legal"),
        "Foundry may search the web using these details.");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string SearchInstructions =
        """
        Search the web for pages where the Centers for Medicare & Medicaid Services (CMS) or a Medicare Administrative
        Contractor publishes what the user message asks for: the HCPCS code for a service described in words, a code's
        descriptor, or a Medicare fee schedule amount for a code, place, year, setting and modifiers. Prefer the publisher's
        own pages and files. Answer in one short sentence; the answer itself is not used.
        """;

    private const string PriceSearchInstructions =
        """
        Search the web for a provider's own published self-pay or discounted cash price for the HCPCS code in the user
        message, in the state and setting given and from the provider named, if one is: for example a hospital's price
        transparency page or machine-readable file. Prefer the provider's own pages and files. Answer in one short sentence;
        the answer itself is not used.
        """;

    private const string ExtractInstructions =
        """
        The passages are from web pages. Report what they state about the lookup in the first part, one finding per
        statement, and nothing else. Copy the quote exactly from one passage, at most 200 characters, including the code
        and, for an amount, the amount. Give dates as YYYY-MM-DD, a state as its postal abbreviation, and null for anything
        the passage does not state. Never calculate, convert or guess an amount or a date. Return no findings when the
        passages do not state what is asked.
        """;

    private const string PriceExtractInstructions =
        """
        The passages are from web pages. Report each self-pay or discounted cash price they state for the code in the first
        part, one finding per price, and nothing else. Copy the quote exactly from one passage, at most 200 characters,
        including the code and the amount. Give amountType selfPayPrice only when the passage says the price is for
        self-pay or cash; the provider as the page names it; the state as its postal abbreviation; the setting as facility
        for a hospital or other facility and nonFacility for an office; dates as YYYY-MM-DD, using the date the page says
        the price applies from or was updated; and null for anything the passage does not state. Never calculate,
        convert or guess an amount or a date. Return no findings when the passages state no price for the code.
        """;

    /// <summary>
    /// Decides, per line and field, what may be looked up (AI-04 eligibility): a code for a phrase; a description for a
    /// code the loaded code set lacks; a rate only where the engine offers a supplied rate and no load is offered, or
    /// the code is not loaded. Upload-marked lines are refused outright (BULK-08).
    /// </summary>
    public async Task<LookupPlan> PlanAsync(LookupBody body, LoadRights rights, CancellationToken cancellationToken)
    {
        var errors = new List<FieldError>();
        if (body.Items.Count is 0 or > MostItems)
        {
            return new LookupPlan([], [new FieldError("items", $"Send 1 to {MostItems} items.")], false);
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var lines = body.Request?.Lines ?? [];
        var dental = await DentalKeptAsync(cancellationToken);
        for (var i = 0; i < body.Items.Count; i++)
        {
            var item = body.Items[i];
            if (item.Fields.Count == 0 || item.Fields.Any(f => !LookupFields.All.Contains(f)) || item.Fields.Distinct().Count() != item.Fields.Count)
            {
                errors.Add(new FieldError($"items[{i}].fields", "Name each of code, description, rate and priceReference at most once."));
            }

            if (item.Provider is { } provider && (!item.Fields.Contains(LookupFields.PriceReference) || WebFindings.Clean(provider).Length is 0 or > MostPhrase))
            {
                errors.Add(new FieldError($"items[{i}].provider", $"Name a provider, in 1 to {MostPhrase} characters, only for a price reference."));
            }

            // Words the caller wrote are sent as written, so a dental code in them needs the ADA license too (CPT-11).
            if (!dental && (CodeShape.MayQuoteDental(item.Provider ?? "") || CodeShape.MayQuoteDental(item.Phrase ?? "")))
            {
                errors.Add(new FieldError($"items[{i}].{(CodeShape.MayQuoteDental(item.Provider ?? "") ? "provider" : "phrase")}", DentalNotEnabled));
            }

            if (item.Fields.Contains(LookupFields.Code))
            {
                if (item.Fields.Count > 1 || string.IsNullOrWhiteSpace(item.Phrase) || item.Phrase.Length > MostPhrase)
                {
                    errors.Add(new FieldError($"items[{i}].phrase", $"A code is looked up alone, from a phrase of 1 to {MostPhrase} characters."));
                }
            }
            else if (lines.FirstOrDefault(l => l.Id == item.Line) is not { } line)
            {
                errors.Add(new FieldError($"items[{i}].line", "No line in the request has this ID."));
            }
            else if (line.UploadMarked.Count > 0)
            {
                errors.Add(new FieldError($"items[{i}].line", "Web lookup is never used with uploaded data (BULK-08)."));
            }
            else if (!dental && CodeShape.IsDental(line.Code.Trim().ToUpperInvariant()))
            {
                errors.Add(new FieldError($"items[{i}].line", DentalNotEnabled));
            }
        }

        if (body.Request?.Settings?.UploadMarked.Count > 0)
        {
            errors.Add(new FieldError("request.settings", "Web lookup is never used with uploaded data (BULK-08)."));
        }

        if (errors.Count > 0)
        {
            return new LookupPlan([], errors, false);
        }

        var facts = new Dictionary<string, LineFacts>();
        if (body.Items.Any(i => !i.Fields.Contains(LookupFields.Code)))
        {
            var request = body.Request! with { Include = [], CompareDates = [], DateRange = null };
            var outcome = await pricing.PriceAsync(request, rights, today, Channels.Ai);
            if (outcome.Errors.Count > 0)
            {
                return new LookupPlan([], [.. outcome.Errors.Select(e => e with { Field = "request." + e.Field })], false);
            }

            facts = Facts(outcome);
        }

        var planned = new List<PlannedField>();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        foreach (var item in body.Items)
        {
            if (item.Fields.Contains(LookupFields.Code))
            {
                var phrase = WebFindings.Clean(item.Phrase!);
                planned.Add(new PlannedField(item.Line, LookupFields.Code, new Wanted(LookupFields.Code, null, phrase, item.DateOfService ?? today), null));
                continue;
            }

            var line = lines.First(l => l.Id == item.Line);
            var code = line.Code.Trim().ToUpperInvariant();
            var date = line.DateOfService ?? today;
            var fact = facts.GetValueOrDefault(line.Id) ?? LineFacts.None;
            foreach (var field in item.Fields)
            {
                planned.Add(field switch
                {
                    LookupFields.Description => Description(line.Id, code, date, fact),
                    LookupFields.PriceReference => Price(line, code, date, fact, item.Provider is { } named ? WebFindings.Clean(named) : null, today),
                    _ => Rate(line, code, date, fact, today),
                });
            }

            // Only where loaded data answers the line: not for a line still waiting on a load.
            if (facts.ContainsKey(line.Id) && !fact.CodeUnknown && fact.Load is null)
            {
                await RetireAsync(connection, line, date, fact, rights, today, cancellationToken);
            }
        }

        return new LookupPlan(planned, [], planned.Any(p => p.Wanted?.MaySendLevelOne() == true));
    }

    /// <summary>Renders a plan as the preview: every field with what would be sent.</summary>
    public async Task<LookupResponse> PreviewAsync(LookupPlan plan, CancellationToken cancellationToken) =>
        new(false, Group(plan.Fields.Select(p => (p, p.Wanted is null ? new LookupFieldBody(p.Field, "notEligible", p.Reason, Empty, [], false)
            : new LookupFieldBody(p.Field, "eligible", null, p.Wanted.Sent(), [], false)))), await LimitsAsync(cancellationToken), Backend, []);

    /// <summary>
    /// Runs an approved plan as one batch: cached findings first at no cost, identical lookups merged, and the batch
    /// stopping at its limits with the rest skipped. One field's failure never blocks the others.
    /// </summary>
    /// <param name="servesLevelOne">Whether the caller's channel serves Level I content, for the loaded codes of a phrase (CPT-10).</param>
    public async Task<LookupResponse> RunAsync(LookupPlan plan, string owner, bool servesLevelOne, CancellationToken cancellationToken)
    {
        var settings = await ReadSettingsAsync(cancellationToken);
        var batch = Guid.CreateVersion7();
        var done = new Dictionary<string, LookupFieldBody>();
        var results = new List<(PlannedField Planned, LookupFieldBody Body)>();
        // A merged lookup's finding serves each line it was looked up for, so each gets its own entry (ENG-13).
        var findings = new List<(Guid Id, string? Line)>();
        foreach (var planned in plan.Fields)
        {
            if (planned.Wanted is not { } wanted)
            {
                results.Add((planned, new LookupFieldBody(planned.Field, "notEligible", planned.Reason, Empty, [], false)));
                continue;
            }

            if (!done.TryGetValue(wanted.Key, out var body))
            {
                body = await FindCodeAsync(wanted, owner, servesLevelOne, batch, settings, cancellationToken);
                done[wanted.Key] = body;
            }

            foreach (var id in body.Findings)
            {
                if (!findings.Contains((id, planned.Line)))
                {
                    findings.Add((id, planned.Line));
                }
            }

            results.Add((planned, body));
        }

        var bodies = (await FindingsAsync([.. findings.Select(f => f.Id).Distinct()], owner, cancellationToken)).ToDictionary(f => f.Id);
        var shown = findings.Where(f => bodies.ContainsKey(f.Id))
            .Select(f => Shown(bodies[f.Id] with { Line = f.Line, MayUse = bodies[f.Id].MayUse && Usable(plan, f.Line, bodies[f.Id]) }, CodeUnknown(plan, f.Line)))
            .ToList();
        return new LookupResponse(true, Group(results), await LimitsAsync(cancellationToken), Backend, shown);
    }

    /// <summary>Findings the caller may see: their own, and shared ones, while they last.</summary>
    public async Task<IReadOnlyList<FindingBody>> FindingsAsync(IReadOnlyList<Guid> ids, string owner, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<FindingRow>(new CommandDefinition(
            $"""
            SELECT {FindingColumns}
            FROM search.lookup_finding f JOIN search.fetched_page p ON p.id = f.page_id
            WHERE f.id = ANY(@ids) AND (f.owner = @owner OR f.shared) AND f.retired_at IS NULL AND f.expires_at > @now
              AND (NOT f.level_one OR @levelOne)
              AND (f.code !~ '^D[0-9]{4}$' OR (SELECT enabled FROM release.dental_content))
            """,
            new { ids = ids.ToArray(), owner, now = clock.GetUtcNow(), levelOne = await LevelOneKeptAsync(connection) },
            cancellationToken: cancellationToken));
        var byId = rows.ToDictionary(r => r.Id);
        return [.. ids.Where(byId.ContainsKey).Select(id => byId[id].Body())];
    }

    /// <summary>
    /// Fills in the rates of the request's <c>web_lookup</c> supplied rates from their finding records (ENG-13): only
    /// the caller's own findings and shared verified ones, while they last. A finding that is not found is left out, so
    /// the request reader refuses it with its reason. Each line's code, modifiers, date of service and place are checked
    /// against what the finding was looked up for, so a rate for one line is refused on another.
    /// </summary>
    public async Task<PriceRequestBody> ResolveAsync(PriceRequestBody body, string owner, CancellationToken cancellationToken)
    {
        var wanted = body.Lines.Select(l => l.SuppliedRate).Where(r => r is { Source: "web_lookup", FindingId: not null })
            .Select(r => Guid.TryParse(r!.FindingId, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToArray();
        if (wanted.Length == 0)
        {
            return body;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<FindingRow>(new CommandDefinition(
            $"""
            SELECT {FindingColumns}
            FROM search.lookup_finding f JOIN search.fetched_page p ON p.id = f.page_id
            WHERE f.id = ANY(@wanted) AND f.kind = 'rate' AND (f.owner = @owner OR f.shared) AND f.retired_at IS NULL AND f.expires_at > @now
              AND f.payment_system IS NOT NULL AND (NOT f.level_one OR @levelOne)
              AND (f.code !~ '^D[0-9]{4}$' OR (SELECT enabled FROM release.dental_content))
            """,
            new { wanted, owner, now = clock.GetUtcNow(), levelOne = await LevelOneKeptAsync(connection) },
            cancellationToken: cancellationToken));

        // A finding stands only when its quote, with the amount, is on the page Breaking B fetched, so it is traceable.
        var byId = rows.ToDictionary(r => r.Id);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var findings = new Dictionary<string, WebFindingRate>();
        foreach (var line in body.Lines)
        {
            if (line.SuppliedRate is { Source: "web_lookup", FindingId: { } text } && Guid.TryParse(text, out var id) && byId.TryGetValue(id, out var r))
            {
                findings[line.Id] = new WebFindingRate(text, r.Amount!.Value, r.PaymentSystem!, r.Setting is Wanted.Settings.NotApplicable ? null : r.Setting, r.State,
                    true, r.Status == "verified", Mismatch(line, r, today))
                {
                    PerUnit = r.AmountType is { } type && WebFindings.RateKinds.Contains(type),
                };
            }
        }

        return body with { Findings = findings };
    }

    /// <summary>
    /// Which qualifier of a rate finding does not match the line it is used on (ENG-13 condition 3), or null: the code,
    /// the modifiers, the date of service (inside the effective dates the page states, or the date it was looked up for
    /// when it states none), and the contractor and locality the line's ZIP code resolves to. The engine checks the
    /// setting, state and payment system.
    /// </summary>
    private string? Mismatch(LineBody line, FindingRow finding, DateOnly today)
    {
        if (!string.Equals(line.Code.Trim(), finding.Code, StringComparison.OrdinalIgnoreCase))
        {
            return "code";
        }

        var modifiers = line.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).Order(StringComparer.Ordinal);
        if (!modifiers.SequenceEqual(finding.Modifiers.Order(StringComparer.Ordinal)))
        {
            return "modifiers";
        }

        if (line.DateOfService is not { } date)
        {
            return null;
        }

        var from = finding.EffectiveFrom is { } f ? DateOnly.FromDateTime(f) : (DateOnly?)null;
        var to = finding.EffectiveTo is { } e ? DateOnly.FromDateTime(e) : (DateOnly?)null;
        if (from is null && to is null ? date != DateOnly.FromDateTime(finding.DateOfService) : date < (from ?? DateOnly.MinValue) || date > (to ?? DateOnly.MaxValue))
        {
            return "date";
        }

        var (_, contractor, locality) = Place(line, date, today);
        return finding.Contractor is not null && finding.Contractor != contractor ? "contractor"
            : finding.Locality is not null && finding.Locality != locality ? "locality"
            : null;
    }

    /// <summary>
    /// A finding as the context of a question about it (AI-01): its record, and the passages about its code on its page,
    /// which Breaking B fetches again with the same protections; the page's words are never kept. No passages when the
    /// page cannot be fetched or no longer shows the quote. Null when the caller may not see the finding.
    /// </summary>
    public async Task<(FindingBody Finding, IReadOnlyList<string> Passages)?> ContextAsync(
        Guid id, string owner, bool servesLevelOne, CancellationToken cancellationToken)
    {
        // A Level I finding is context only where the caller's channel serves Level I content (CPT-10).
        if (await FindingsAsync([id], owner, cancellationToken) is not [var finding] || (!servesLevelOne && LevelOne(finding)))
        {
            return null;
        }

        bool allowed;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            // Level I passages need both: the Foundry attestation to send them, and a channel that serves the answer (CPT-10).
            allowed = servesLevelOne && (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).MaySend(Destinations.Foundry);
        }

        var page = await TryFetchAsync(finding.Source.Url, cancellationToken);
        if (page is null || (finding.Quote is { } quote && !WebFindings.Clean(page.Page.Text).Contains(WebFindings.Clean(quote), StringComparison.OrdinalIgnoreCase)))
        {
            return (finding, []);
        }

        var date = finding.EffectiveFrom ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return (finding, WebFindings.Passages(page.Page.Text, new Wanted(finding.Kind, finding.Code, null, date), allowed, await DentalKeptAsync(cancellationToken)));
    }

    /// <summary>How long a lookup an agent asked for waits for its person (MCP-01).</summary>
    public static readonly TimeSpan ApprovalKept = TimeSpan.FromMinutes(10);

    /// <summary>Keeps a lookup an agent asked for until its person confirms it in the web app (MCP-01).</summary>
    public async Task<LookupApprovalBody> RequestApprovalAsync(LookupPlan plan, string owner, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var id = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
            """
            INSERT INTO ops.lookup_approval (owner, items, created_at, expires_at)
            VALUES (@owner, @items::jsonb, @now, @expires) RETURNING id
            """,
            new { owner, items = JsonSerializer.Serialize(plan.Fields, Json), now, expires = now + ApprovalKept },
            cancellationToken: cancellationToken));
        return new LookupApprovalBody(id, "pending", now + ApprovalKept, await PreviewAsync(plan, cancellationToken), null);
    }

    /// <summary>A lookup an agent asked for, as its person sees it; null when it is not theirs.</summary>
    public async Task<LookupApprovalBody?> ApprovalAsync(Guid id, string owner, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<ApprovalRow>(new CommandDefinition(
            "SELECT items AS Items, expires_at AS ExpiresAt, confirmed_at AS ConfirmedAt, outcome AS Outcome FROM ops.lookup_approval WHERE id = @id AND owner = @owner",
            new { id, owner },
            cancellationToken: cancellationToken));
        if (row is null)
        {
            return null;
        }

        var expires = new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc));
        var plan = new LookupPlan(JsonSerializer.Deserialize<List<PlannedField>>(row.Items, Json) ?? [], [], false);
        var status = row.ConfirmedAt is not null ? "confirmed" : expires <= clock.GetUtcNow() ? "expired" : "pending";
        LookupResponse? outcome = null;
        if (row.Outcome is { } text && JsonSerializer.Deserialize<StoredOutcome>(text, Json) is { } stored)
        {
            var found = (await FindingsAsync([.. stored.Findings.Select(f => f.Id).Distinct()], owner, cancellationToken)).ToDictionary(f => f.Id);
            outcome = stored.Outcome with
            {
                ExternalFindings = [.. stored.Findings.Where(f => found.ContainsKey(f.Id))
                    .Select(f => Shown(found[f.Id] with { Line = f.Line, MayUse = f.MayUse && found[f.Id].MayUse }, f.CodeUnknown))],
            };
        }

        return new LookupApprovalBody(id, status, expires, await PreviewAsync(plan, cancellationToken), outcome);
    }

    /// <summary>
    /// Runs a lookup an agent asked for, once, when its person confirms it before it expires. Null with the reason
    /// when it is not theirs, already confirmed or expired.
    /// </summary>
    public async Task<(LookupResponse? Outcome, string? Problem)> ConfirmAsync(Guid id, string owner, bool servesLevelOne, CancellationToken cancellationToken)
    {
        string? items;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            items = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
                """
                UPDATE ops.lookup_approval SET confirmed_at = @now
                WHERE id = @id AND owner = @owner AND confirmed_at IS NULL AND expires_at > @now
                RETURNING items::text
                """,
                new { id, owner, now = clock.GetUtcNow() },
                cancellationToken: cancellationToken));
        }

        if (items is null)
        {
            return (null, "This lookup is not waiting for you: it was confirmed already, or it expired. Ask again.");
        }

        var plan = new LookupPlan(JsonSerializer.Deserialize<List<PlannedField>>(items, Json) ?? [], [], false);

        // Asked for while the ADA license held, and confirmed after it was withdrawn (CPT-11).
        if (plan.Fields.Any(f => f.Wanted?.Code is { } code && CodeShape.IsDental(code)) && !await DentalKeptAsync(cancellationToken))
        {
            return (null, DentalNotEnabled);
        }

        var outcome = await RunAsync(plan, owner, servesLevelOne, cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(CancellationToken.None))
        {
            await connection.ExecuteAsync(
                "UPDATE ops.lookup_approval SET outcome = @outcome::jsonb WHERE id = @id",
                new { id, outcome = JsonSerializer.Serialize(new StoredOutcome(outcome with { ExternalFindings = [] }, [.. outcome.ExternalFindings.Select(f => new StoredFinding(f.Id, f.Line, f.MayUse, CodeUnknown(plan, f.Line)))]), Json) });
        }

        return (outcome, null);
    }

    private sealed record ApprovalRow(string Items, DateTime ExpiresAt, DateTime? ConfirmedAt, string? Outcome);

    // A confirmed outcome keeps its findings' IDs, never their words: they are read again when shown, so expiry,
    // retirement, a withdrawn attestation and CPT removal apply to it as to any finding (CPT-06, CPT-10).
    private sealed record StoredOutcome(LookupResponse Outcome, IReadOnlyList<StoredFinding> Findings);

    private sealed record StoredFinding(Guid Id, string? Line, bool MayUse, bool CodeUnknown);

    /// <summary>Whether web lookup can run now: AI on, connected, and web lookup enabled.</summary>
    public Task<Unavailable?> AvailableAsync(CancellationToken cancellationToken) => gate.LookupAvailableAsync(cancellationToken);

    /// <summary>
    /// Adds the web lookup next step (AI-04, RES-04) where a line lacks a code's description, a rate the rate rule lets
    /// web lookup fill, or, for a service Medicare does not pay, a price reference (PS-11). It comes after every other
    /// step, since loaded CMS data is confirmed, and names only the fields it fills. Lines with upload-marked inputs get
    /// none (BULK-08). Whether lookup is on for the caller is the caller's to check.
    /// </summary>
    public static PricingOutcome Offer(PricingOutcome outcome, PriceRequestBody request)
    {
        if (request.Settings?.UploadMarked.Count > 0)
        {
            return outcome;
        }

        var marked = request.Lines.Where(l => l.UploadMarked.Count > 0).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        if (outcome.Unpriced is { } unpriced)
        {
            if (unpriced.Line is { } id && marked.Contains(id))
            {
                return outcome;
            }

            var attention = new AttentionBody(unpriced.Reason, unpriced.Detail, [], unpriced.NextSteps);
            return Step(Fact([attention], false, unpriced.Coverage?.NotCovered == true)) is { } step
                ? outcome with { Unpriced = unpriced with { NextSteps = [.. unpriced.NextSteps, step] } }
                : outcome;
        }

        if (outcome.Result is not { } result)
        {
            return outcome;
        }

        var lines = result.Lines.Select(line =>
        {
            var attention = line.Attention.Concat(line.Estimates.SelectMany(e => e.Attention)).ToList();
            var priced = line.Estimates.Any(e => e.Amounts.TryGetValue("feeSchedule", out var fee) && fee.Status == "available");
            if (marked.Contains(line.Id) || Step(Fact(attention, priced, line.Coverage?.NotCovered == true)) is not { } step)
            {
                return line;
            }

            // On the item the step answers: the unknown code, the missing rate or the service Medicare does not pay.
            var target = attention.FirstOrDefault(a => a.Reason == ReasonCodes.CodeUnknown)
                ?? attention.FirstOrDefault(a => a.NextSteps.Any(s => s.Action == "suppliedRate"))
                ?? attention.FirstOrDefault(a => NotPaidReasons.Contains(a.Reason));
            if (target is null)
            {
                return line;
            }

            AttentionBody With(AttentionBody a) => ReferenceEquals(a, target) ? a with { NextSteps = [.. a.NextSteps, step] } : a;
            return line with
            {
                Attention = [.. line.Attention.Select(With)],
                Estimates = [.. line.Estimates.Select(e => e with { Attention = [.. e.Attention.Select(With)] })],
            };
        }).ToList();
        return outcome with { Result = result with { Lines = lines } };
    }

    private static NextStepBody? Step(LineFacts fact)
    {
        var fills = new List<string>();
        if (fact.CodeUnknown)
        {
            fills.Add(LookupFields.Description);
        }

        if (fact.Load is null && (fact.CodeUnknown || fact.RateOffered))
        {
            fills.Add(LookupFields.Rate);
        }

        if (fact.Load is null && fact.NotPaid)
        {
            fills.Add(LookupFields.PriceReference);
        }

        return fills.Count == 0 ? null : new NextStepBody { Action = "webLookup", Fills = fills };
    }

    /// <summary>
    /// Whether results for this caller offer web lookup: it is on, and the caller is a person or an API client an Admin
    /// enabled for paid lookups (IAM-02).
    /// </summary>
    public async Task<bool> OffersAsync(bool application, string callerId, CancellationToken cancellationToken)
    {
        if (await AvailableAsync(cancellationToken) is not null)
        {
            return false;
        }

        if (!application)
        {
            return true;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return (await BreakingB.Admin.Settings.ReadAsync<BreakingB.Admin.AiSettings>(connection, BreakingB.Admin.AiSettings.Key)).LookupApplications.Contains(callerId, StringComparer.OrdinalIgnoreCase);
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    private const string FindingColumns =
        """
        f.id AS Id, f.kind AS Kind, f.status AS Status, f.shared AS Shared, f.code AS Code, f.description AS Description,
        f.amount AS Amount, f.amount_type AS AmountType, f.unit AS Unit, f.effective_from AS EffectiveFrom, f.effective_to AS EffectiveTo,
        f.payment_system AS PaymentSystem, f.state AS State, f.locality AS Locality, f.setting AS Setting, f.modifiers AS Modifiers,
        f.provider AS Provider, f.quote AS Quote, f.unverified_because AS UnverifiedBecause, f.expires_at AS ExpiresAt,
        f.contractor AS Contractor, f.date_of_service AS DateOfService, f.level_one AS LevelOne, p.url AS Url, p.publisher AS Publisher, p.retrieved_at AS RetrievedAt
        """;

    private sealed record FindingRow
    {
        public Guid Id { get; init; }

        public string Kind { get; init; } = "";

        public string Status { get; init; } = "";

        public bool Shared { get; init; }

        public string Code { get; init; } = "";

        public string? Description { get; init; }

        public decimal? Amount { get; init; }

        public string? AmountType { get; init; }

        public string? Unit { get; init; }

        public DateTime? EffectiveFrom { get; init; }

        public DateTime? EffectiveTo { get; init; }

        public string? PaymentSystem { get; init; }

        public string? State { get; init; }

        public string? Locality { get; init; }

        public string? Contractor { get; init; }

        public DateTime DateOfService { get; init; }

        public bool LevelOne { get; init; }

        public string? Setting { get; init; }

        public string[] Modifiers { get; init; } = [];

        public string? Provider { get; init; }

        public string? Quote { get; init; }

        public string[] UnverifiedBecause { get; init; } = [];

        public DateTime ExpiresAt { get; init; }

        public string Url { get; init; } = "";

        public string Publisher { get; init; } = "";

        public DateTime RetrievedAt { get; init; }

        public FindingBody Body()
        {
            var label = (Kind, Status) switch
            {
                // PS-11: a price is never part of an estimate, so each label says so.
                (LookupFields.PriceReference, "verified") => $"{Provider}'s published price · Reference only, excluded from Medicare totals",
                (LookupFields.PriceReference, "unverified") => "Unverified price lead. Check the source. · Reference only, excluded from Medicare totals",
                (LookupFields.PriceReference, _) => "No price confirmed. Check the source. · Reference only, excluded from Medicare totals",
                (LookupFields.Rate, "verified") => "Published rate from web lookup",
                (LookupFields.Rate, _) => "Unverified web rate. Check the source before using it in this estimate.",
                (_, "verified") => "Verified lead from web lookup",
                _ => "Unverified lead from web lookup. Check the source.",
            };
            return new FindingBody(
                Id, Kind, null, Status, label, Code, Description, Amount?.ToString("0.00", CultureInfo.InvariantCulture), AmountType, Unit,
                EffectiveFrom is { } from ? DateOnly.FromDateTime(from) : null, EffectiveTo is { } to ? DateOnly.FromDateTime(to) : null,
                State, Locality, Setting, Modifiers, Provider, Quote, UnverifiedBecause,
                new FindingSourceBody(new Uri(Url), Publisher, new DateTimeOffset(DateTime.SpecifyKind(RetrievedAt, DateTimeKind.Utc))),
                Kind == LookupFields.Rate && PaymentSystem is not null && AmountType is { } type && WebFindings.RateKinds.Contains(type), Shared, new DateTimeOffset(DateTime.SpecifyKind(ExpiresAt, DateTimeKind.Utc)))
            {
                HoldsLevelOne = LevelOne,
            };
        }
    }

    /// <summary>What pricing says a line lacks.</summary>
    private sealed record LineFacts(bool CodeUnknown, bool Priced, string? RateSystem, bool RateOffered, string? Load, string? Other, bool NotPaid)
    {
        /// <summary>The payment systems whose rate loaded data gives.</summary>
        public IReadOnlyList<string> PricedSystems { get; init; } = [];

        public static readonly LineFacts None = new(false, false, null, false, null, null, false);
    }

    /// <summary>Reasons that say Medicare pays nothing for the service (PS-08), which a price reference may follow (PS-11).</summary>
    private static readonly HashSet<string> NotPaidReasons = [ReasonCodes.DrugNotPayable, ReasonCodes.MedicareDoesNotPay];

    private static Dictionary<string, LineFacts> Facts(PricingOutcome outcome)
    {
        var facts = new Dictionary<string, LineFacts>();
        if (outcome.Unpriced is { } unpriced)
        {
            facts[unpriced.Line ?? ""] = Fact([new AttentionBody(unpriced.Reason, unpriced.Detail, [], unpriced.NextSteps)], false, unpriced.Coverage?.NotCovered == true);
            return facts;
        }

        foreach (var line in outcome.Result?.Lines ?? [])
        {
            var attention = line.Attention.Concat(line.Estimates.SelectMany(e => e.Attention)).ToList();
            var priced = line.Estimates.Any(e => e.Amounts.TryGetValue("feeSchedule", out var fee) && fee.Status == "available");
            facts[line.Id] = Fact(attention, priced, line.Coverage?.NotCovered == true) with
            {
                PricedSystems = [.. line.Estimates.Where(e => e.Amounts.TryGetValue("feeSchedule", out var fee) && fee.Status == "available").Select(e => e.PaymentSystem).Distinct()],
            };
        }

        return facts;
    }

    private static LineFacts Fact(List<AttentionBody> attention, bool priced, bool notCovered)
    {
        var steps = attention.SelectMany(a => a.NextSteps.Select(s => (a, s))).ToList();
        var supplied = steps.FirstOrDefault(x => x.s.Action == "suppliedRate");
        var load = steps.FirstOrDefault(x => x.s.Action == "load").a;
        var unknown = attention.Any(a => a.Reason == ReasonCodes.CodeUnknown);
        var other = attention.FirstOrDefault(a => a.Reason is ReasonCodes.MedicareDoesNotPay or ReasonCodes.NoSeparatePayment) ?? (attention.Count > 0 ? attention[0] : null);
        var notPaid = notCovered || attention.Any(a => NotPaidReasons.Contains(a.Reason));
        return new LineFacts(unknown, priced, supplied.s?.Value, supplied.s is not null, load?.Text, other?.Text, notPaid);
    }

    private static PlannedField Description(string line, string code, DateOnly date, LineFacts fact) =>
        fact.CodeUnknown
            ? new PlannedField(line, LookupFields.Description, new Wanted(LookupFields.Description, code, null, date), null)
            : new PlannedField(line, LookupFields.Description, null, "Breaking B has this code's description for the date.");

    private PlannedField Rate(LineBody line, string code, DateOnly date, LineFacts fact, DateOnly today)
    {
        if (fact.Load is { } load)
        {
            return new PlannedField(line.Id, LookupFields.Rate, null, load);
        }

        if (!fact.CodeUnknown && !fact.RateOffered)
        {
            return new PlannedField(line.Id, LookupFields.Rate, null,
                fact.Priced ? "Breaking B prices this line from CMS data." : fact.Other ?? "Nothing about the rate is missing.");
        }

        var (state, contractor, locality) = Place(line, date, today);
        var modifiers = line.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).ToList();
        return new PlannedField(line.Id, LookupFields.Rate, new Wanted(LookupFields.Rate, code, null, date)
        {
            State = state,
            Contractor = contractor,
            Locality = locality,
            Setting = LookupSetting(line.Setting, fact.RateSystem),
            Modifiers = modifiers,
            PaymentSystem = fact.RateSystem,
            RateUsable = fact.RateOffered,
        }, null);
    }

    /// <summary>
    /// The setting a finding must be for. Only the physician fee schedule's rates and a provider's prices, asked for with
    /// no payment system, have one; there an ambulatory surgical center (ADR 0038) and a hospital outpatient department
    /// (ADR 0039) are facilities. Every other payment system's rates, the ASC's and the OPPS's included, have none,
    /// whatever the setting entered.
    /// </summary>
    internal static string LookupSetting(string? setting, string? paymentSystem) =>
        string.IsNullOrEmpty(setting) || paymentSystem is not (null or PhysicianSystemId) ? Wanted.Settings.NotApplicable
        : setting is AscSystem.Setting or CriticalAccess.Setting or OppsSystem.Setting ? Wanted.Settings.Facility
        : setting;

    private const string PhysicianSystemId = "physician-fee-schedule";

    private (string? State, string? Contractor, string? Locality) Place(LineBody line, DateOnly date, DateOnly today)
    {
        string? state = line.Location?.State?.Trim().ToUpperInvariant(), contractor = null, locality = null;
        if (line.Location?.Zip is { } zip)
        {
            // The ZIP code stays here: only what it resolves to is sent (AI-04).
            var (place, _) = locations.Resolve(new ResolveLocationBody { Zip = zip, Date = date }, today);
            if (place is { Status: "found" })
            {
                (state, contractor, locality) = (place.State, place.Contractor, place.Locality);
            }
        }

        return (state, contractor, locality);
    }

    /// <summary>A price reference only for a service Medicare does not pay (PS-11), at a known state.</summary>
    private PlannedField Price(LineBody line, string code, DateOnly date, LineFacts fact, string? provider, DateOnly today)
    {
        if (fact.Load is { } load)
        {
            return new PlannedField(line.Id, LookupFields.PriceReference, null, load);
        }

        if (!fact.NotPaid)
        {
            return new PlannedField(line.Id, LookupFields.PriceReference, null, "Price references are only for services Medicare does not pay.");
        }

        if (Place(line, date, today).State is not { } state)
        {
            return new PlannedField(line.Id, LookupFields.PriceReference, null, "Enter a ZIP code or state to look for a provider's price.");
        }

        return new PlannedField(line.Id, LookupFields.PriceReference, new Wanted(LookupFields.PriceReference, code, null, date)
        {
            State = state,
            Setting = LookupSetting(line.Setting, null),
            Provider = provider,
        }, null);
    }

    // A rate is looked up without the engine offering a supplied rate only for a code the code set lacks (see Rate).
    private static bool CodeUnknown(LookupPlan plan, string? line) =>
        plan.Fields.Any(p => p.Line == line && p.Field == LookupFields.Rate && p.Wanted is { RateUsable: false });

    /// <summary>
    /// The display rule for a rate found for a code Breaking B does not have for the date (AI-04): a verified rate is a
    /// dated reference that says what the code set lacks; an unverified one is the link alone, without its amount.
    /// </summary>
    public static FindingBody Shown(FindingBody finding, bool codeUnknown)
    {
        if (!codeUnknown || finding.Kind != LookupFields.Rate)
        {
            return finding;
        }

        var asOf = (finding.EffectiveFrom ?? DateOnly.FromDateTime(finding.Source.RetrievedAt.UtcDateTime)).ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        return finding.Status == "verified"
            ? finding with { MayUse = false, Note = $"Reference as of {asOf}: Breaking B's code set has no {finding.Code} for this date, so this rate cannot price the line." }
            : finding with
            {
                MayUse = false,
                Amount = null,
                Unit = null,
                Quote = null,
                Note = "Link only: a rate for a code Breaking B does not have is shown only when Breaking B verified it.",
            };
    }

    // Use this rate is offered only where the engine offered a supplied rate for the line (ENG-13).
    private static bool Usable(LookupPlan plan, string? line, FindingBody finding) =>
        plan.Fields.Any(p => p.Line == line && p.Field == LookupFields.Rate && p.Wanted is { RateUsable: true } w && w.Code == finding.Code);

    private static IReadOnlyList<LookupLineBody> Group(IEnumerable<(PlannedField Planned, LookupFieldBody Body)> fields) =>
        [.. fields.GroupBy(f => f.Planned.Line).Select(g => new LookupLineBody(g.Key, [.. g.Select(f => f.Body)]))];

    /// <summary>
    /// For the evaluation (AI-08): looks up, without the cache, a rate Breaking B prices from CMS data, and says whether a
    /// verified finding states the engine's fee schedule amount. Skipped when the engine has no amount or lookup is off.
    /// </summary>
    internal async Task<(string Outcome, string? Reason)> AgreesAsync(LineBody line, string owner, CancellationToken cancellationToken)
    {
        if (await AvailableAsync(cancellationToken) is { } off)
        {
            return ("skipped", off.Reason);
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var priced = await pricing.PriceAsync(new PriceRequestBody { Lines = [line] }, new LoadRights(false, false, null), today, Channels.Ai);
        var engine = (priced.Result?.Lines ?? []).SelectMany(l => l.Estimates)
            .Where(e => e.Amounts.TryGetValue("feeSchedule", out var fee) && fee is { Status: "available", Value: not null })
            .Select(e => (e.PaymentSystem, Amount: decimal.Parse(e.Amounts["feeSchedule"].Value!, CultureInfo.InvariantCulture)))
            .ToList();
        if (engine.Count == 0)
        {
            return ("skipped", "Breaking B does not price this line from CMS data.");
        }

        var date = line.DateOfService ?? today;
        var (state, contractor, locality) = Place(line, date, today);
        var wanted = new Wanted(LookupFields.Rate, line.Code.Trim().ToUpperInvariant(), null, date)
        {
            State = state,
            Contractor = contractor,
            Locality = locality,
            Setting = LookupSetting(line.Setting, engine[0].PaymentSystem),
            Modifiers = [.. line.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0)],
            PaymentSystem = engine[0].PaymentSystem,
        };
        var body = await LookUpAsync(wanted, owner, Guid.CreateVersion7(), await ReadSettingsAsync(cancellationToken), fresh: true, cancellationToken);
        if (body.Status != "found")
        {
            return (body.Status == "skipped" ? "skipped" : "failed", body.Reason ?? "No finding.");
        }

        var verified = (await FindingsAsync(body.Findings, owner, cancellationToken))
            .Where(f => f is { Status: "verified", Amount: not null })
            .Select(f => decimal.Parse(f.Amount!, CultureInfo.InvariantCulture))
            .ToList();
        if (verified.Count == 0)
        {
            return ("failed", "No finding was verified.");
        }

        return verified.Any(a => engine.Any(e => e.Amount == a))
            ? ("passed", null)
            : ("failed", string.Create(CultureInfo.InvariantCulture, $"Verified {string.Join(", ", verified)}; Breaking B {string.Join(", ", engine.Select(e => e.Amount))}."));
    }

    /// <summary>
    /// A phrase is first worded as code descriptions word it, for Breaking B's own search: the web, which costs money and
    /// whose pages rarely say it in the person's words, is searched only when no loaded code is for it.
    /// </summary>
    private async Task<LookupFieldBody> FindCodeAsync(Wanted wanted, string owner, bool servesLevelOne, Guid batch, AiSettings settings, CancellationToken cancellationToken)
    {
        if (wanted is not { Field: LookupFields.Code, Phrase: { } phrase })
        {
            return await LookUpAsync(wanted, owner, batch, settings, fresh: false, cancellationToken);
        }

        var found = await finder.ForWordsAsync(phrase, wanted.DateOfService, servesLevelOne, cancellationToken);
        return found.Problem is { } problem ? NotRun(wanted, problem)
            : found.Codes.Count > 0 ? new LookupFieldBody(wanted.Field, "found", null, wanted.Sent(), [], false, [.. found.Codes.Select(i => i.Code)])
            : await LookUpAsync(wanted with { Names = found.Names }, owner, batch, settings, fresh: false, cancellationToken);
    }

    private static LookupFieldBody NotRun(Wanted wanted, Unavailable problem)
    {
        var skipped = problem == Unavailable.BatchLimit || problem == Unavailable.DailyLimit || problem == Unavailable.DailySearches;
        return new LookupFieldBody(wanted.Field, skipped ? "skipped" : "failed", problem.Message, wanted.Sent(), [], false);
    }

    private async Task<LookupFieldBody> LookUpAsync(Wanted wanted, string owner, Guid batch, AiSettings settings, bool fresh, CancellationToken cancellationToken)
    {
        var sent = wanted.Sent();
        if (!fresh && wanted.Field != LookupFields.Code && await CachedAsync(wanted, owner, cancellationToken) is { Count: > 0 } cached)
        {
            return new LookupFieldBody(wanted.Field, "found", null, Empty, cached, true);
        }

        var data = new AiPart("lookup", JsonSerializer.Serialize(new { field = wanted.Field, sent }, Json));
        var price = wanted.Field == LookupFields.PriceReference;
        var levelOne = wanted.MaySendLevelOne();
        var search = await gate.SearchAsync(
            new WebSearchRequest(Feature, PromptVersion, price ? PriceSearchInstructions : SearchInstructions, [data], batch)
            {
                ReadByModel = true,
                LevelOne = levelOne,
                BatchRequests = settings.BatchRequests,
                BatchSearches = settings.BatchSearches,
            },
            cancellationToken);
        if (search.Problem is { } problem)
        {
            return NotRun(wanted, problem);
        }

        var pages = await FetchAsync(search.Reply!.Pages, cancellationToken);
        if (price)
        {
            return await PriceReferenceAsync(wanted, owner, data, levelOne, pages, cancellationToken);
        }

        var extracted = await ExtractAsync(wanted, data, levelOne, pages, ExtractInstructions, cancellationToken);
        if (extracted.Problem is { } failed)
        {
            return new LookupFieldBody(wanted.Field, "failed", failed.Message, sent, [], false);
        }

        // A Level I finding, such as a code a model wrote for a phrase, stands only under the web search attestation (CPT-10),
        // and a dental one only under the ADA license (CPT-11).
        var keepLevelOne = await LevelOneKeptAsync(cancellationToken);
        var keepDental = await DentalKeptAsync(cancellationToken);
        var checkedFindings = extracted.Findings
            .Select(x => (x.Page, Checked: WebFindings.Check(x.Found, wanted, x.Page.Evidence, x.Page.Publisher)))
            .Where(x => x.Checked is not null && (keepLevelOne || !LevelOne(x.Checked)) && (keepDental || !CodeShape.IsDental(x.Checked.Found.Code)))
            .OrderByDescending(x => x.Checked!.Verified && x.Page.Publisher.MayVerify)
            .DistinctBy(x => (x.Checked!.Found.Code, x.Checked.Amount))
            .Take(WebFindings.MostCandidates)
            .ToList();
        if (checkedFindings.Count == 0)
        {
            return new LookupFieldBody(wanted.Field, "noMatch", null, sent, [], false);
        }

        var ids = new List<Guid>();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        foreach (var (page, found) in checkedFindings)
        {
            var verified = found!.Verified && page.Publisher.MayVerify;

            // Stored past the lookup, and shared when verified, only where the publisher's recorded terms permit each (AI-16,
            // ING-20): CMS's do; contractors' are not recorded.
            var terms = Publishers.TermsOf(page.Publisher.Kind);
            ids.Add(await SaveAsync(connection, wanted, owner, page, new Saving(verified ? "verified" : "unverified", verified && terms.MayShare, terms.MayStore, found), extracted.Model, cancellationToken));
        }

        return new LookupFieldBody(wanted.Field, "found", null, sent, ids, false);
    }

    /// <summary>
    /// A provider's published price (PS-11). Verified when every qualifier checks out on a page the provider's price file
    /// index lists for that provider: its own publication. An unverified lead when every qualifier checks out on another
    /// fetched page. Otherwise link only, with no amount, to a fetched page about the code or listed in an index, such
    /// as the page linking a price file too large to read; with no such page, "Price reference unavailable". A search
    /// result Breaking B did not fetch is never a link.
    /// </summary>
    private async Task<LookupFieldBody> PriceReferenceAsync(Wanted wanted, string owner, AiPart data, bool levelOne, List<Fetched> pages, CancellationToken cancellationToken)
    {
        var sent = wanted.Sent();
        var indexes = new Dictionary<string, IReadOnlyList<PriceIndexEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var host in pages.Select(p => p.Page.Address.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            indexes[host] = await IndexAsync(host, cancellationToken);
        }

        // The price file an index lists for a fetched page is read too, once a lookup: links Breaking B found itself (AI-07).
        if (pages.Select(p => PriceIndex.Listing(indexes[p.Page.Address.Host], p.Page.Address, wanted.Provider)?.File).FirstOrDefault(f => f is not null) is { } file
            && pages.All(p => p.Page.Address.AbsoluteUri != file.AbsoluteUri) && await TryFetchAsync(file, cancellationToken) is { } fetchedFile)
        {
            pages.Add(fetchedFile);
            if (!indexes.ContainsKey(file.Host))
            {
                indexes[file.Host] = await IndexAsync(file.Host, cancellationToken);
            }
        }

        var extracted = await ExtractAsync(wanted, data, levelOne, pages, PriceExtractInstructions, cancellationToken);
        if (extracted.Problem is { } failed)
        {
            return new LookupFieldBody(wanted.Field, "failed", failed.Message, sent, [], false);
        }

        var keepLevelOne = await LevelOneKeptAsync(cancellationToken);
        var prices = extracted.Findings
            .Select(x => (x.Page, Checked: WebFindings.CheckPrice(x.Found, wanted, x.Page.Evidence)))
            .Where(x => x.Checked is not null && (keepLevelOne || !LevelOne(x.Checked)))
            .Select(x => (x.Page, Checked: x.Checked!, Own: x.Checked!.Found.Provider is { } provider
                && PriceIndex.Listing(indexes.GetValueOrDefault(x.Page.Page.Address.Host) ?? [], x.Page.Page.Address, provider) is not null))
            .ToList();
        var standing = prices.Where(x => x.Checked.Verified).OrderByDescending(x => x.Own)
            .DistinctBy(x => (x.Checked.Found.Provider, x.Checked.Amount)).Take(WebFindings.MostCandidates).ToList();
        var ids = new List<Guid>();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        foreach (var (page, found, own) in standing)
        {
            // Only verified prices, from the publication the hospital must make public, are stored and shared (PS-11, AI-16).
            var terms = Publishers.TermsOf(own ? Publisher.PriceFile : page.Publisher.Kind);
            ids.Add(await SaveAsync(connection, wanted, owner, page, new Saving(own ? "verified" : "unverified", own && terms.MayShare, terms.MayStore, found), extracted.Model, cancellationToken));
        }

        if (ids.Count > 0)
        {
            return new LookupFieldBody(wanted.Field, "found", null, sent, ids, false);
        }

        bool Eligible(Fetched page) =>
            (WebFindings.HasCode(page.Page.Text, wanted.Code!) || PriceIndex.Listing(indexes.GetValueOrDefault(page.Page.Address.Host) ?? [], page.Page.Address, wanted.Provider) is not null)
            && (wanted.Provider is not { } named || WebFindings.Clean(page.Page.Text).Contains(named, StringComparison.OrdinalIgnoreCase));
        var conflicting = prices.FirstOrDefault(x => Eligible(x.Page));
        var link = conflicting.Page ?? pages.FirstOrDefault(Eligible);
        if (link is null)
        {
            return new LookupFieldBody(wanted.Field, "noMatch", "Price reference unavailable", sent, [], false);
        }

        IReadOnlyList<string> because = conflicting.Page is null ? ["No page Breaking B fetched shows the amount."] : conflicting.Checked.Failed;
        var linkOnly = new Checked(new Extracted { Code = wanted.Code! }, null, null, null, "", because);
        ids.Add(await SaveAsync(connection, wanted, owner, link, new Saving("linkOnly", false, Publishers.TermsOf(link.Publisher.Kind).MayStore, linkOnly), extracted.Model, cancellationToken));
        return new LookupFieldBody(wanted.Field, "found", null, sent, ids, false);
    }

    /// <summary>A host's price file index (PS-11), fetched with the same protections as any page; empty when there is none.</summary>
    private async Task<IReadOnlyList<PriceIndexEntry>> IndexAsync(string host, CancellationToken cancellationToken)
    {
        var address = PriceIndex.Of(new UriBuilder(Uri.UriSchemeHttps, host).Uri);
        return await TryFetchAsync(address, cancellationToken) is { } index && index.Page.ContentType == "text/plain"
            ? PriceIndex.Parse(index.Page.Text)
            : [];
    }

    /// <summary>
    /// Sends the passages of the fetched pages that concern the lookup, and reads back the findings the model states for
    /// each, still unchecked. Nothing is sent when no page concerns it.
    /// </summary>
    private async Task<(List<(Fetched Page, Extracted Found)> Findings, string? Model, Unavailable? Problem)> ExtractAsync(
        Wanted wanted, AiPart data, bool levelOne, List<Fetched> pages, string instructions, CancellationToken cancellationToken)
    {
        bool allowed;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            allowed = (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).MaySend(Destinations.Foundry);
        }

        var dental = await DentalKeptAsync(cancellationToken);
        var passages = new List<(string Label, Fetched Page, string Text)>();
        foreach (var page in pages)
        {
            foreach (var text in WebFindings.Passages(page.Page.Text, wanted, allowed, dental).Take(WebFindings.MostPassages - passages.Count))
            {
                passages.Add(($"P{passages.Count + 1}", page, text));
            }
        }

        if (passages.Count == 0)
        {
            return ([], null, null);
        }

        var ask = await gate.AskAsync(
            new AiRequest(Feature, ModelRoles.Explanations, PromptVersion, instructions,
                [data, new AiPart("passages", JsonSerializer.Serialize(passages.Select(x => new { id = x.Label, text = x.Text }), Json)) { Document = true }])
            {
                LevelOne = levelOne || passages.Any(x => WebFindings.MayHoldLevelOne(x.Text)),
                Schema = new AiSchema("web_lookup_findings", WebFindings.Schema),
            },
            cancellationToken);
        if (ask.Problem is { } problem)
        {
            return ([], null, problem);
        }

        try
        {
            var reply = JsonSerializer.Deserialize<ExtractionReply>(ask.Reply!.Text, Json);
            var found = (reply?.Findings ?? [])
                .Select(f => (Page: passages.FirstOrDefault(x => x.Label == f.Passage).Page, Found: f))
                .Where(x => x.Page is not null)
                .ToList();
            return (found, ask.Reply.Model, null);
        }
        catch (JsonException)
        {
            return ([], null, Unavailable.Failed);
        }
    }

    private sealed record Fetched(FetchedPage Page, Publisher Publisher, Guid Id)
    {
        private readonly Lazy<PageEvidence> _evidence = new(() => PageEvidence.Read(Page.Text));

        /// <summary>The page as rows, read once for every finding on it.</summary>
        public PageEvidence Evidence => _evidence.Value;
    }

    /// <summary>
    /// Fetches the candidate pages, CMS and contractor pages first, and records each fetch; a page whose words changed
    /// since an earlier fetch retires the findings read from that one (AI-16).
    /// </summary>
    private async Task<List<Fetched>> FetchAsync(IReadOnlyList<Uri> candidates, CancellationToken cancellationToken)
    {
        bool coverage;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            coverage = await CoverageDatabase.MayReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        }

        var fetched = new List<Fetched>();
        foreach (var address in candidates.Where(a => !CoverageDatabase.Attachment(a) && (coverage || !CoverageDatabase.Holds(a))).OrderByDescending(a => Publishers.Of(a).MayVerify).Take(MostTried))
        {
            if (fetched.Count == MostFetched)
            {
                break;
            }

            if (await TryFetchAsync(address, cancellationToken) is { } page && !CoverageDatabase.Attachment(page.Page.Address) && (coverage || !CoverageDatabase.Holds(page.Page.Address)))
            {
                fetched.Add(page);
            }
        }

        return fetched;
    }

    /// <summary>Fetches one page with the SEC-06 protections and records the fetch; null when it cannot be read.</summary>
    private async Task<Fetched?> TryFetchAsync(Uri address, CancellationToken cancellationToken)
    {
        if (PageFetcher.Problem(address) is not null)
        {
            return null;
        }

        FetchedPage page;
        try
        {
            page = await fetcher.FetchAsync(address, cancellationToken);
        }
        catch (FetchException)
        {
            return null;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return new Fetched(page, Publishers.Of(page.Address), await RecordAsync(connection, page, cancellationToken));
    }

    /// <summary>
    /// Records a fetch in the provenance index (AI-07): the address, publisher, checksum and size, never the words. A page
    /// whose words changed since an earlier fetch retires the findings read from that one (AI-16).
    /// </summary>
    internal static async Task<Guid> RecordAsync(NpgsqlConnection connection, FetchedPage page, CancellationToken cancellationToken)
    {
        var publisher = Publishers.Of(page.Address);
        return await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
            """
            WITH changed AS (
              UPDATE search.lookup_finding SET retired_at = @RetrievedAt, retired_reason = 'page_changed'
              WHERE retired_at IS NULL AND page_id IN (SELECT id FROM search.fetched_page WHERE url = @url AND sha256 <> @Sha256))
            INSERT INTO search.fetched_page (url, publisher_kind, publisher, content_type, sha256, byte_length, level_one, retrieved_at)
            VALUES (@url, @Kind, @Name, @ContentType, @Sha256, @Length, @levelOne, @RetrievedAt) RETURNING id
            """,
            new
            {
                url = page.Address.AbsoluteUri,
                publisher.Kind,
                publisher.Name,
                page.ContentType,
                page.Sha256,
                Length = (int)page.Length,
                levelOne = WebFindings.MayHoldLevelOne(page.Text) ? "unknown" : "absent",
                page.RetrievedAt,
            },
            cancellationToken: cancellationToken));
    }

    /// <summary>A checked finding to keep, with its status, whether every user may see it, and whether it outlasts its lookup.</summary>
    private sealed record Saving(string Status, bool Shared, bool Stored, Checked Found);

    // The locality the page gives, written as the request writes it when they are the same locality; null for a name or
    // anything else a locality number is not, which a finding never stores (migration 0017).
    private static string? SameLocality(string? found, string? wanted) =>
        found?.Trim().ToUpperInvariant() is not { Length: > 0 } given || !LocalityShape().IsMatch(given) ? null
        : wanted is not null && given.TrimStart('0') == wanted.TrimStart('0') ? wanted : given;

    [GeneratedRegex("^[0-9A-Z]{1,10}$")]
    private static partial Regex LocalityShape();

    private async Task<Guid> SaveAsync(NpgsqlConnection connection, Wanted wanted, string owner, Fetched page, Saving saving, string? model, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var kind = wanted.Field;
        var found = saving.Found;
        var priced = kind is LookupFields.Rate or LookupFields.PriceReference;
        var linkOnly = saving.Status == "linkOnly";
        var kept = saving.Stored ? Kept(kind, await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key)) : LookupOnlyKept;
        return await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
            """
            INSERT INTO search.lookup_finding (kind, owner, status, shared, code, date_of_service, description, amount, amount_type, unit,
              effective_from, effective_to, payment_system, state, contractor, locality, setting, modifiers, provider, quote, unverified_because,
              page_id, model_version, prompt_version, created_at, expires_at, lookup_only, level_one)
            VALUES (@kind, @owner, @Status, @Shared, @Code, @DateOfService, @description, @Amount, @AmountType, @Unit,
              @From, @To, @PaymentSystem, @State, @Contractor, @Locality, @Setting, @Modifiers, @Provider, @Quote, @Failed,
              @Page, @model, @PromptVersion, @now, @expires, @lookupOnly, @levelOne)
            RETURNING id
            """,
            new
            {
                kind,
                owner,
                saving.Status,
                saving.Shared,
                found.Found.Code,
                wanted.DateOfService,
                description = priced ? null : found.Found.Description,
                found.Amount,
                AmountType = linkOnly || !priced ? null : found.Found.AmountType,
                Unit = priced ? found.Found.Unit : null,
                found.From,
                found.To,
                PaymentSystem = kind == LookupFields.Rate ? wanted.PaymentSystem : null,
                // A rate keeps the qualifiers the page was read to give, never the request's, so a supplied rate is checked
                // against what the source says (ENG-13 condition 3); the contractor is the one the lookup was for.
                State = kind == LookupFields.Rate ? WebFindings.StateCode(found.Found.State) : priced ? wanted.State : null,
                Contractor = kind == LookupFields.Rate ? wanted.Contractor : null,
                Locality = kind == LookupFields.Rate ? SameLocality(found.Found.Locality, wanted.Locality) : null,
                Setting = kind == LookupFields.Rate ? found.Found.Setting ?? Wanted.Settings.NotApplicable : priced ? wanted.Setting : null,
                Modifiers = kind == LookupFields.Rate ? found.Found.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).Order(StringComparer.Ordinal).ToArray() : [],
                Provider = kind == LookupFields.PriceReference && !linkOnly ? found.Found.Provider : null,
                Quote = linkOnly ? null : found.Quote,
                Failed = found.Failed.ToArray(),
                Page = page.Id,
                model,
                PromptVersion,
                now,
                expires = now + kept,
                lookupOnly = !saving.Stored,
                levelOne = LevelOne(found),
            },
            cancellationToken: cancellationToken));
    }

    /// <summary>
    /// Findings already kept for the same key (AI-16): a code and a date its effective dates cover, and for a rate the
    /// same state, contractor, locality, setting and modifiers; for a price reference the same state and setting, and the
    /// provider named, if any. The caller's own, or shared ones; and never one whose source's terms do not permit storing
    /// it, which serves the lookup that found it, and Use this rate on its line (ING-20).
    /// </summary>
    private async Task<List<Guid>> CachedAsync(Wanted wanted, string owner, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var ids = await connection.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT id FROM search.lookup_finding
            WHERE retired_at IS NULL AND expires_at > @now AND kind = @Field AND code = @Code AND (owner = @owner OR shared)
              AND NOT lookup_only
              AND (NOT level_one OR @levelOne) AND (code !~ '^D[0-9]{4}$' OR (SELECT enabled FROM release.dental_content))
              AND CASE WHEN effective_from IS NULL AND effective_to IS NULL THEN date_of_service = @DateOfService
                       ELSE coalesce(effective_from, '-infinity'::date) <= @DateOfService AND coalesce(effective_to, 'infinity'::date) >= @DateOfService END
              AND (kind <> 'rate' OR (state IS NOT DISTINCT FROM @State AND contractor IS NOT DISTINCT FROM @Contractor
                AND locality IS NOT DISTINCT FROM @Locality AND setting = @Setting AND modifiers = @Modifiers))
              AND (kind <> 'priceReference' OR (state = @State AND setting = @Setting
                AND (@Provider::text IS NULL OR position(lower(@Provider::text) IN lower(coalesce(provider, ''))) > 0)))
            ORDER BY status = 'verified' DESC, created_at DESC
            LIMIT 5
            """,
            new
            {
                now = clock.GetUtcNow(),
                wanted.Field,
                wanted.Code,
                owner,
                wanted.DateOfService,
                wanted.State,
                wanted.Contractor,
                wanted.Locality,
                wanted.Setting,
                Modifiers = wanted.Modifiers.Order(StringComparer.Ordinal).ToArray(),
                wanted.Provider,
                levelOne = await LevelOneKeptAsync(connection),
            },
            cancellationToken: cancellationToken));
        return [.. ids];
    }

    // Loaded data answers a rate finding only if it prices every quarter the finding covers; one covering more is kept.
    private const int MostRetireDates = 12;

    /// <summary>
    /// Retires findings that loaded CMS data now covers (AI-16): a code or description once the code set has the code,
    /// and a rate once the engine prices the same state, contractor, locality, setting and modifiers for the whole time
    /// the finding is for. Whose finding it is does not matter: loaded data answers everyone alike. A rate for anywhere
    /// or anything else stays. Price references stay: CMS data never holds a provider's price.
    /// </summary>
    private async Task RetireAsync(NpgsqlConnection connection, LineBody line, DateOnly date, LineFacts fact, LoadRights rights, DateOnly today, CancellationToken cancellationToken)
    {
        var code = line.Code.Trim().ToUpperInvariant();
        var now = clock.GetUtcNow();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE search.lookup_finding SET retired_at = @now, retired_reason = 'release_loaded'
            WHERE retired_at IS NULL AND code = @code AND kind IN ('code', 'description')
              AND coalesce(effective_from, date_of_service) <= @date AND coalesce(effective_to, date_of_service) >= @date
            """,
            new { now, code, date },
            cancellationToken: cancellationToken));
        if (!fact.Priced)
        {
            return;
        }

        var (state, contractor, locality) = Place(line, date, today);
        var modifiers = line.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).Order(StringComparer.Ordinal).ToArray();
        var systems = fact.PricedSystems.ToArray();
        var candidates = (await connection.QueryAsync<(Guid Id, string? System, string Setting, DateTime From, DateTime To)>(new CommandDefinition(
            """
            SELECT id, payment_system, setting, coalesce(effective_from, date_of_service), coalesce(effective_to, greatest(date_of_service, @date))
            FROM search.lookup_finding
            WHERE retired_at IS NULL AND expires_at > @now AND kind = 'rate' AND code = @code AND modifiers = @modifiers
              AND state IS NOT DISTINCT FROM @state AND contractor IS NOT DISTINCT FROM @contractor
              AND (payment_system IS NULL OR payment_system = ANY(@systems))
              AND (locality IS NOT DISTINCT FROM @locality OR (locality IS NULL AND NOT coalesce(payment_system, @systems[1]) = ANY(@byLocality)))
              AND coalesce(effective_from, date_of_service) <= @date AND coalesce(effective_to, greatest(date_of_service, @date)) >= @date
            """,
            new { now, code, date, state, contractor, locality, modifiers, systems, byLocality = WebFindings.ByLocality },
            cancellationToken: cancellationToken)))
            .Where(c => c.Setting == LookupSetting(line.Setting, c.System)).ToList();
        var priced = new Dictionary<DateOnly, bool> { [date] = true };
        foreach (var (id, _, _, starts, ends) in candidates)
        {
            var (from, to) = (DateOnly.FromDateTime(starts), DateOnly.FromDateTime(ends));
            var dates = new List<DateOnly> { from, to };
            for (var day = new DateOnly(from.Year, (((from.Month - 1) / 3) * 3) + 1, 1).AddMonths(3); day < to && dates.Count <= MostRetireDates; day = day.AddMonths(3))
            {
                dates.Add(day);
            }

            var covered = dates.Count <= MostRetireDates;
            foreach (var day in dates.Distinct())
            {
                if (covered && !priced.TryGetValue(day, out covered))
                {
                    var outcome = await pricing.PriceAsync(new PriceRequestBody { Lines = [line with { DateOfService = day, SuppliedRate = null }] }, rights, today, Channels.Ai);
                    priced[day] = covered = Facts(outcome).GetValueOrDefault(line.Id) is { Priced: true };
                }
            }

            if (covered)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "UPDATE search.lookup_finding SET retired_at = @now, retired_reason = 'release_loaded' WHERE id = @id AND retired_at IS NULL",
                    new { now, id },
                    cancellationToken: cancellationToken));
            }
        }
    }

    /// <summary>Deletes findings whose source's terms do not permit storing them once their lookup is over (AI-16, ING-20).</summary>
    public static Task<int> DeleteLookupOnlyAsync(NpgsqlConnection connection, DateTimeOffset now) =>
        connection.ExecuteAsync("DELETE FROM search.lookup_finding WHERE lookup_only AND (expires_at <= @now OR retired_at IS NOT NULL)", new { now });

    /// <summary>Whether a finding is Level I content or its words may hold some: its code, quote or description (CPT-07).</summary>
    public static bool LevelOne(Checked found) =>
        CodeShape.IsLevelOne(found.Found.Code) || found.Found.Modifiers.Any(m => CodeShape.IsLevelOneModifier(m.Trim()))
        || WebFindings.MayHoldLevelOne(found.Quote) || WebFindings.MayHoldLevelOne(found.Found.Description ?? "");

    /// <summary>
    /// Whether a finding is Level I content or its words may hold some: its record's mark, which still counts after
    /// <see cref="Shown"/> drops a quote, or what it shows.
    /// </summary>
    public static bool LevelOne(FindingBody finding) =>
        finding.HoldsLevelOne || CodeShape.IsLevelOne(finding.Code) || finding.Modifiers.Any(CodeShape.IsLevelOneModifier)
        || WebFindings.MayHoldLevelOne(finding.Quote ?? "")
        || WebFindings.MayHoldLevelOne(finding.Description ?? "");

    /// <summary>The outcome without Level I findings or their IDs, for a caller whose channel does not serve them (CPT-10).</summary>
    public static LookupResponse WithoutLevelOne(LookupResponse outcome)
    {
        var withheld = outcome.ExternalFindings.Where(LevelOne).Select(f => f.Id).ToHashSet();
        return outcome with
        {
            ExternalFindings = [.. outcome.ExternalFindings.Where(f => !withheld.Contains(f.Id))],
            Lines = [.. outcome.Lines.Select(l => l with { Fields = [.. l.Fields.Select(f => f with { Findings = [.. f.Findings.Where(id => !withheld.Contains(id))], Codes = f.Codes?.Where(c => !CodeShape.IsLevelOne(c)).ToList() })] })],
        };
    }

    /// <summary>
    /// Whether Level I findings are kept and used: only while the web search line of the AI use of CPT attestation
    /// stands (CPT-05, CPT-10). Withdrawing it hides them at once; removing CPT content deletes them (CPT-06).
    /// </summary>
    private async Task<bool> LevelOneKeptAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await LevelOneKeptAsync(connection);
    }

    /// <summary>Whether dental codes may be looked up and their findings kept: the ADA license is confirmed (CPT-11).</summary>
    private async Task<bool> DentalKeptAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content");
    }

    private async Task<bool> LevelOneKeptAsync(NpgsqlConnection connection) =>
        (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).MaySend(Destinations.WebSearch);

    private async Task<AiSettings> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
    }

    private async Task<LookupLimitsBody> LimitsAsync(CancellationToken cancellationToken)
    {
        var settings = await ReadSettingsAsync(cancellationToken);

        // Web IQ reports tool_usage.web_search.num_requests on each reply (Microsoft Learn, Web search usage and billing).
        return new LookupLimitsBody(settings.BatchRequests, settings.BatchSearches, true, "reported");
    }
}
