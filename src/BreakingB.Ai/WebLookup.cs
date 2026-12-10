using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Catalog;
using BreakingB.Engine;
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

    [Description("code, description or rate.")]
    public IReadOnlyList<string> Fields { get; init; } = [];

    [Description("For a code: the service in words, at most 200 characters.")]
    public string? Phrase { get; init; }

    [Description("For a code: the date of service; today when omitted.")]
    public DateOnly? DateOfService { get; init; }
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
    [property: Description("Whether the findings came from the lookup cache, at no cost.")] bool Cached);

public sealed record LookupLimitsBody(
    [property: Description("Requests the batch may send.")] int BatchRequests,
    [property: Description("Billable searches after which the batch starts no more requests.")] int BatchSearches,
    [property: Description("Thresholds are soft: requests already sent can pass them.")] bool Soft,
    [property: Description("reported when the backend reports billable searches; unknown otherwise.")] string Usage);

public sealed record LookupBackendBody(string Name, Uri Terms, string Note);

/// <summary>A web lookup finding, with its source and verification status (AI-04, EXP-09).</summary>
public sealed record FindingBody(
    Guid Id,
    [property: Description("code, description or rate.")] string Kind,
    [property: Description("The line it was looked up for.")] string? Line,
    [property: Description("verified or unverified.")] string Status,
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
    [property: Description("The words on the page that state it, at most 200 characters.")] string Quote,
    [property: Description("Which checks failed, when unverified.")] IReadOnlyList<string> UnverifiedBecause,
    FindingSourceBody Source,
    [property: Description("Whether Use this rate is offered: send it as suppliedRate with source web_lookup and this ID (ENG-13).")] bool MayUse,
    [property: Description("Whether it is shared with other users of this instance (AI-16).")] bool Shared,
    DateTimeOffset ExpiresAt);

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
public sealed class WebLookup(
    NpgsqlDataSource database, Gate gate, PageFetcher fetcher, PricingService pricing, LocationService locations, TimeProvider clock)
{
    public const string Feature = "web_lookup";
    public const string PromptVersion = "web-lookup-1";
    public const int MostItems = 50;
    public const int MostPhrase = 200;
    public const int MostFetched = 3;
    public const int MostTried = 5;

    /// <summary>How long findings are kept, by kind (AI-16 defaults, non-functional requirements).</summary>
    public static readonly IReadOnlyDictionary<string, TimeSpan> Kept = new Dictionary<string, TimeSpan>
    {
        [LookupFields.Code] = TimeSpan.FromDays(90),
        [LookupFields.Description] = TimeSpan.FromDays(90),
        [LookupFields.Rate] = TimeSpan.FromDays(30),
    };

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

    private const string ExtractInstructions =
        """
        The passages are from web pages. Report what they state about the lookup in the first part, one finding per
        statement, and nothing else. Copy the quote exactly from one passage, at most 200 characters, including the code
        and, for an amount, the amount. Give dates as YYYY-MM-DD, a state as its postal abbreviation, and null for anything
        the passage does not state. Never calculate, convert or guess an amount or a date. Return no findings when the
        passages do not state what is asked.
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
        for (var i = 0; i < body.Items.Count; i++)
        {
            var item = body.Items[i];
            if (item.Fields.Count == 0 || item.Fields.Any(f => !LookupFields.All.Contains(f)) || item.Fields.Distinct().Count() != item.Fields.Count)
            {
                errors.Add(new FieldError($"items[{i}].fields", "Name each of code, description and rate at most once."));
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
            var outcome = await pricing.PriceAsync(request, rights, today);
            if (outcome.Errors.Count > 0)
            {
                return new LookupPlan([], [.. outcome.Errors.Select(e => e with { Field = "request." + e.Field })], false);
            }

            facts = Facts(outcome);
        }

        var planned = new List<PlannedField>();
        var levelOne = false;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        foreach (var item in body.Items)
        {
            if (item.Fields.Contains(LookupFields.Code))
            {
                var phrase = WebFindings.Clean(item.Phrase!);
                levelOne |= WebFindings.MayHoldLevelOne(phrase);
                planned.Add(new PlannedField(item.Line, LookupFields.Code, new Wanted(LookupFields.Code, null, phrase, item.DateOfService ?? today), null));
                continue;
            }

            var line = lines.First(l => l.Id == item.Line);
            var code = line.Code.Trim().ToUpperInvariant();
            var date = line.DateOfService ?? today;
            levelOne |= CodeShape.IsLevelOne(code);
            var fact = facts.GetValueOrDefault(line.Id) ?? LineFacts.None;
            foreach (var field in item.Fields)
            {
                planned.Add(field == LookupFields.Description
                    ? Description(line.Id, code, date, fact)
                    : Rate(line, code, date, fact, today));
            }

            // Only where loaded data answers the line: not for a line still waiting on a load.
            if (facts.ContainsKey(line.Id) && !fact.CodeUnknown && fact.Load is null)
            {
                await RetireAsync(connection, code, date, fact.Priced, cancellationToken);
            }
        }

        return new LookupPlan(planned, [], levelOne);
    }

    /// <summary>Renders a plan as the preview: every field with what would be sent.</summary>
    public async Task<LookupResponse> PreviewAsync(LookupPlan plan, CancellationToken cancellationToken) =>
        new(false, Group(plan.Fields.Select(p => (p, p.Wanted is null ? new LookupFieldBody(p.Field, "notEligible", p.Reason, Empty, [], false)
            : new LookupFieldBody(p.Field, "eligible", null, p.Wanted.Sent(), [], false)))), await LimitsAsync(cancellationToken), Backend, []);

    /// <summary>
    /// Runs an approved plan as one batch: cached findings first at no cost, identical lookups merged, and the batch
    /// stopping at its limits with the rest skipped. One field's failure never blocks the others.
    /// </summary>
    public async Task<LookupResponse> RunAsync(LookupPlan plan, string owner, CancellationToken cancellationToken)
    {
        var settings = await ReadSettingsAsync(cancellationToken);
        var batch = Guid.CreateVersion7();
        var done = new Dictionary<string, LookupFieldBody>();
        var results = new List<(PlannedField Planned, LookupFieldBody Body)>();
        var findings = new Dictionary<Guid, string?>();
        foreach (var planned in plan.Fields)
        {
            if (planned.Wanted is not { } wanted)
            {
                results.Add((planned, new LookupFieldBody(planned.Field, "notEligible", planned.Reason, Empty, [], false)));
                continue;
            }

            if (!done.TryGetValue(wanted.Key, out var body))
            {
                body = await LookUpAsync(wanted, owner, batch, settings, cancellationToken);
                done[wanted.Key] = body;
            }

            foreach (var id in body.Findings)
            {
                findings.TryAdd(id, planned.Line);
            }

            results.Add((planned, body));
        }

        var bodies = await FindingsAsync([.. findings.Keys], owner, cancellationToken);
        var shown = bodies.Select(f => f with { Line = findings[f.Id], MayUse = f.MayUse && Usable(plan, findings[f.Id], f) }).ToList();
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
            """,
            new { ids = ids.ToArray(), owner, now = clock.GetUtcNow() },
            cancellationToken: cancellationToken));
        var byId = rows.ToDictionary(r => r.Id);
        return [.. ids.Where(byId.ContainsKey).Select(id => byId[id].Body())];
    }

    /// <summary>
    /// Fills in the rates of the request's <c>web_lookup</c> supplied rates from their finding records (ENG-13): only
    /// the caller's own findings and shared verified ones, while they last. A finding that is not found is left out, so
    /// the request reader refuses it with its reason.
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
              AND f.payment_system IS NOT NULL
            """,
            new { wanted, owner, now = clock.GetUtcNow() },
            cancellationToken: cancellationToken));

        // A finding stands only when its quote, with the amount, is on the page Breaking B fetched, so it is traceable.
        var byId = rows.ToDictionary(r => r.Id);
        var findings = new Dictionary<string, WebFindingRate>();
        foreach (var text in body.Lines.Select(l => l.SuppliedRate?.FindingId).OfType<string>().Distinct())
        {
            if (Guid.TryParse(text, out var id) && byId.TryGetValue(id, out var r))
            {
                findings[text] = new WebFindingRate(r.Amount!.Value, r.PaymentSystem!, r.Setting is Wanted.Settings.NotApplicable ? null : r.Setting, r.State, true, r.Status == "verified");
            }
        }

        return body with { Findings = findings };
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
        var outcome = row.Outcome is { } text ? JsonSerializer.Deserialize<LookupResponse>(text, Json) : null;
        return new LookupApprovalBody(id, status, expires, await PreviewAsync(plan, cancellationToken), outcome);
    }

    /// <summary>
    /// Runs a lookup an agent asked for, once, when its person confirms it before it expires. Null with the reason
    /// when it is not theirs, already confirmed or expired.
    /// </summary>
    public async Task<(LookupResponse? Outcome, string? Problem)> ConfirmAsync(Guid id, string owner, CancellationToken cancellationToken)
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
        var outcome = await RunAsync(plan, owner, cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(CancellationToken.None))
        {
            await connection.ExecuteAsync(
                "UPDATE ops.lookup_approval SET outcome = @outcome::jsonb WHERE id = @id",
                new { id, outcome = JsonSerializer.Serialize(outcome, Json) });
        }

        return (outcome, null);
    }

    private sealed record ApprovalRow(string Items, DateTime ExpiresAt, DateTime? ConfirmedAt, string? Outcome);

    /// <summary>Whether web lookup can run now: AI on, connected, and web lookup enabled.</summary>
    public Task<Unavailable?> AvailableAsync(CancellationToken cancellationToken) => gate.LookupAvailableAsync(cancellationToken);

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    private const string FindingColumns =
        """
        f.id AS Id, f.kind AS Kind, f.status AS Status, f.shared AS Shared, f.code AS Code, f.description AS Description,
        f.amount AS Amount, f.amount_type AS AmountType, f.unit AS Unit, f.effective_from AS EffectiveFrom, f.effective_to AS EffectiveTo,
        f.payment_system AS PaymentSystem, f.state AS State, f.locality AS Locality, f.setting AS Setting, f.modifiers AS Modifiers,
        f.quote AS Quote, f.unverified_because AS UnverifiedBecause, f.expires_at AS ExpiresAt,
        p.url AS Url, p.publisher AS Publisher, p.retrieved_at AS RetrievedAt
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

        public string? Setting { get; init; }

        public string[] Modifiers { get; init; } = [];

        public string Quote { get; init; } = "";

        public string[] UnverifiedBecause { get; init; } = [];

        public DateTime ExpiresAt { get; init; }

        public string Url { get; init; } = "";

        public string Publisher { get; init; } = "";

        public DateTime RetrievedAt { get; init; }

        public FindingBody Body()
        {
            var verified = Status == "verified";
            var label = (Kind, verified) switch
            {
                ("rate", true) => "Published rate from web lookup",
                ("rate", false) => "Unverified web rate. Check the source before using it in this estimate.",
                (_, true) => "Verified lead from web lookup",
                _ => "Unverified lead from web lookup. Check the source.",
            };
            return new FindingBody(
                Id, Kind, null, Status, label, Code, Description, Amount?.ToString("0.00", CultureInfo.InvariantCulture), AmountType, Unit,
                EffectiveFrom is { } from ? DateOnly.FromDateTime(from) : null, EffectiveTo is { } to ? DateOnly.FromDateTime(to) : null,
                State, Locality, Setting, Modifiers, Quote, UnverifiedBecause,
                new FindingSourceBody(new Uri(Url), Publisher, new DateTimeOffset(DateTime.SpecifyKind(RetrievedAt, DateTimeKind.Utc))),
                Kind == "rate" && PaymentSystem is not null, Shared, new DateTimeOffset(DateTime.SpecifyKind(ExpiresAt, DateTimeKind.Utc)));
        }
    }

    /// <summary>What pricing says a line lacks.</summary>
    private sealed record LineFacts(bool CodeUnknown, bool Priced, string? RateSystem, bool RateOffered, string? Load, string? Other)
    {
        public static readonly LineFacts None = new(false, false, null, false, null, null);
    }

    private static Dictionary<string, LineFacts> Facts(PricingOutcome outcome)
    {
        var facts = new Dictionary<string, LineFacts>();
        if (outcome.Unpriced is { } unpriced)
        {
            facts[unpriced.Line ?? ""] = Fact([new AttentionBody(unpriced.Reason, unpriced.Detail, [], unpriced.NextSteps)], false);
            return facts;
        }

        foreach (var line in outcome.Result?.Lines ?? [])
        {
            var attention = line.Attention.Concat(line.Estimates.SelectMany(e => e.Attention)).ToList();
            var priced = line.Estimates.Any(e => e.Amounts.TryGetValue("feeSchedule", out var fee) && fee.Status == "available");
            facts[line.Id] = Fact(attention, priced);
        }

        return facts;
    }

    private static LineFacts Fact(List<AttentionBody> attention, bool priced)
    {
        var steps = attention.SelectMany(a => a.NextSteps.Select(s => (a, s))).ToList();
        var supplied = steps.FirstOrDefault(x => x.s.Action == "suppliedRate");
        var load = steps.FirstOrDefault(x => x.s.Action == "load").a;
        var unknown = attention.Any(a => a.Reason == ReasonCodes.CodeUnknown);
        var other = attention.FirstOrDefault(a => a.Reason is ReasonCodes.MedicareDoesNotPay or ReasonCodes.NoSeparatePayment) ?? (attention.Count > 0 ? attention[0] : null);
        return new LineFacts(unknown, priced, supplied.s?.Value, supplied.s is not null, load?.Text, other?.Text);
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

        var modifiers = line.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).ToList();
        return new PlannedField(line.Id, LookupFields.Rate, new Wanted(LookupFields.Rate, code, null, date)
        {
            State = state,
            Contractor = contractor,
            Locality = locality,
            Setting = line.Setting is { Length: > 0 } setting ? setting : Wanted.Settings.NotApplicable,
            Modifiers = modifiers,
            PaymentSystem = fact.RateSystem,
            RateUsable = fact.RateOffered,
        }, null);
    }

    // Use this rate is offered only where the engine offered a supplied rate for the line (ENG-13).
    private static bool Usable(LookupPlan plan, string? line, FindingBody finding) =>
        plan.Fields.Any(p => p.Line == line && p.Field == LookupFields.Rate && p.Wanted is { RateUsable: true } w && w.Code == finding.Code);

    private static IReadOnlyList<LookupLineBody> Group(IEnumerable<(PlannedField Planned, LookupFieldBody Body)> fields) =>
        [.. fields.GroupBy(f => f.Planned.Line).Select(g => new LookupLineBody(g.Key, [.. g.Select(f => f.Body)]))];

    private async Task<LookupFieldBody> LookUpAsync(Wanted wanted, string owner, Guid batch, AiSettings settings, CancellationToken cancellationToken)
    {
        var sent = wanted.Sent();
        if (wanted.Field != LookupFields.Code && await CachedAsync(wanted, owner, cancellationToken) is { Count: > 0 } cached)
        {
            return new LookupFieldBody(wanted.Field, "found", null, Empty, cached, true);
        }

        var data = new[] { new AiPart("lookup", JsonSerializer.Serialize(new { field = wanted.Field, sent }, Json)) };
        var levelOne = (wanted.Code is { } c && CodeShape.IsLevelOne(c)) || (wanted.Phrase is { } p && WebFindings.MayHoldLevelOne(p));
        var search = await gate.SearchAsync(
            new WebSearchRequest(Feature, PromptVersion, SearchInstructions, data, batch)
            {
                LevelOne = levelOne,
                BatchRequests = settings.BatchRequests,
                BatchSearches = settings.BatchSearches,
            },
            cancellationToken);
        if (search.Problem is { } problem)
        {
            var skipped = problem == Unavailable.BatchLimit || problem == Unavailable.DailyLimit || problem == Unavailable.DailySearches;
            return new LookupFieldBody(wanted.Field, skipped ? "skipped" : "failed", problem.Message, sent, [], false);
        }

        var pages = await FetchAsync(search.Reply!.Pages, cancellationToken);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var allowed = (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).MaySend(Destinations.Foundry);
        var passages = new List<(string Label, Fetched Page, string Text)>();
        foreach (var page in pages)
        {
            foreach (var text in WebFindings.Passages(page.Page.Text, wanted, allowed).Take(WebFindings.MostPassages - passages.Count))
            {
                passages.Add(($"P{passages.Count + 1}", page, text));
            }
        }

        if (passages.Count == 0)
        {
            return new LookupFieldBody(wanted.Field, "noMatch", null, sent, [], false);
        }

        var ask = await gate.AskAsync(
            new AiRequest(Feature, ModelRoles.Explanations, PromptVersion, ExtractInstructions,
                [data[0], new AiPart("passages", JsonSerializer.Serialize(passages.Select(x => new { id = x.Label, text = x.Text }), Json))])
            {
                LevelOne = levelOne || passages.Any(x => WebFindings.MayHoldLevelOne(x.Text)),
                Schema = new AiSchema("web_lookup_findings", WebFindings.Schema),
            },
            cancellationToken);
        if (ask.Problem is { } failed)
        {
            return new LookupFieldBody(wanted.Field, "failed", failed.Message, sent, [], false);
        }

        ExtractionReply? reply;
        try
        {
            reply = JsonSerializer.Deserialize<ExtractionReply>(ask.Reply!.Text, Json);
        }
        catch (JsonException)
        {
            return new LookupFieldBody(wanted.Field, "failed", Unavailable.Failed.Message, sent, [], false);
        }

        var checkedFindings = (reply?.Findings ?? [])
            .Select(f => (Found: f, Page: passages.FirstOrDefault(x => x.Label == f.Passage).Page))
            .Where(x => x.Page is not null)
            .Select(x => (x.Page, Checked: WebFindings.Check(x.Found, wanted, x.Page.Page.Text, x.Page.Publisher)))
            .Where(x => x.Checked is not null)
            .OrderByDescending(x => x.Checked!.Verified && x.Page.Publisher.MayVerify)
            .DistinctBy(x => (x.Checked!.Found.Code, x.Checked.Amount))
            .Take(WebFindings.MostCandidates)
            .ToList();
        if (checkedFindings.Count == 0)
        {
            return new LookupFieldBody(wanted.Field, "noMatch", null, sent, [], false);
        }

        var ids = new List<Guid>();
        foreach (var (page, found) in checkedFindings)
        {
            ids.Add(await SaveAsync(connection, wanted, owner, page, found!, ask.Reply.Model, cancellationToken));
        }

        return new LookupFieldBody(wanted.Field, "found", null, sent, ids, false);
    }

    private sealed record Fetched(FetchedPage Page, Publisher Publisher, Guid Id);

    /// <summary>
    /// Fetches the candidate pages, CMS and contractor pages first, and records each fetch; a page whose words changed
    /// since an earlier fetch retires the findings read from that one (AI-16).
    /// </summary>
    private async Task<List<Fetched>> FetchAsync(IReadOnlyList<Uri> candidates, CancellationToken cancellationToken)
    {
        var fetched = new List<Fetched>();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        foreach (var address in candidates.OrderByDescending(a => Publishers.Of(a).MayVerify).Take(MostTried))
        {
            if (fetched.Count == MostFetched)
            {
                break;
            }

            if (PageFetcher.Problem(address) is not null)
            {
                continue;
            }

            FetchedPage page;
            try
            {
                page = await fetcher.FetchAsync(address, cancellationToken);
            }
            catch (FetchException)
            {
                continue;
            }

            var publisher = Publishers.Of(page.Address);
            var id = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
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
            fetched.Add(new Fetched(page, publisher, id));
        }

        return fetched;
    }

    private async Task<Guid> SaveAsync(NpgsqlConnection connection, Wanted wanted, string owner, Fetched page, Checked found, string? model, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var verified = found.Verified && page.Publisher.MayVerify;

        // Shared only when verified on a CMS page: works of the United States government, which any user may reuse.
        // Contractors' terms are not recorded, so their findings stay with the user who ran the lookup (AI-16, ING-20).
        var shared = verified && page.Publisher.Kind == Publisher.Cms;
        var kind = wanted.Field;
        return await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
            """
            INSERT INTO search.lookup_finding (kind, owner, status, shared, code, date_of_service, description, amount, amount_type, unit,
              effective_from, effective_to, payment_system, state, contractor, locality, setting, modifiers, quote, unverified_because,
              page_id, model_version, prompt_version, created_at, expires_at)
            VALUES (@kind, @owner, @status, @shared, @Code, @DateOfService, @description, @Amount, @AmountType, @Unit,
              @From, @To, @PaymentSystem, @State, @Contractor, @Locality, @Setting, @Modifiers, @Quote, @Failed,
              @Page, @model, @PromptVersion, @now, @expires)
            RETURNING id
            """,
            new
            {
                kind,
                owner,
                status = verified ? "verified" : "unverified",
                shared,
                found.Found.Code,
                wanted.DateOfService,
                description = kind == LookupFields.Rate ? null : found.Found.Description,
                found.Amount,
                AmountType = kind == LookupFields.Rate ? found.Found.AmountType ?? "feeSchedule" : null,
                Unit = kind == LookupFields.Rate ? found.Found.Unit : null,
                found.From,
                found.To,
                PaymentSystem = kind == LookupFields.Rate ? wanted.PaymentSystem : null,
                State = kind == LookupFields.Rate ? wanted.State : null,
                Contractor = kind == LookupFields.Rate ? wanted.Contractor : null,
                Locality = kind == LookupFields.Rate ? wanted.Locality : null,
                Setting = kind == LookupFields.Rate ? wanted.Setting : null,
                Modifiers = kind == LookupFields.Rate ? wanted.Modifiers.ToArray() : [],
                found.Quote,
                Failed = found.Failed.ToArray(),
                Page = page.Id,
                model,
                PromptVersion,
                now,
                expires = now + Kept[kind],
            },
            cancellationToken: cancellationToken));
    }

    /// <summary>
    /// Findings already kept for the same key (AI-16): a code and a date its effective dates cover, and for a rate the
    /// same state, contractor, locality, setting and modifiers. The caller's own, or shared ones.
    /// </summary>
    private async Task<List<Guid>> CachedAsync(Wanted wanted, string owner, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var ids = await connection.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT id FROM search.lookup_finding
            WHERE retired_at IS NULL AND expires_at > @now AND kind = @Field AND code = @Code AND (owner = @owner OR shared)
              AND CASE WHEN effective_from IS NULL AND effective_to IS NULL THEN date_of_service = @DateOfService
                       ELSE coalesce(effective_from, '-infinity'::date) <= @DateOfService AND coalesce(effective_to, 'infinity'::date) >= @DateOfService END
              AND (kind <> 'rate' OR (state IS NOT DISTINCT FROM @State AND contractor IS NOT DISTINCT FROM @Contractor
                AND locality IS NOT DISTINCT FROM @Locality AND setting = @Setting AND modifiers = @Modifiers))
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
            },
            cancellationToken: cancellationToken));
        return [.. ids];
    }

    /// <summary>
    /// Retires findings that loaded CMS data now covers (AI-16): a code or description once the code set has the code,
    /// and a rate once the engine prices the line.
    /// </summary>
    private async Task RetireAsync(NpgsqlConnection connection, string code, DateOnly date, bool priced, CancellationToken cancellationToken) =>
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE search.lookup_finding SET retired_at = @now, retired_reason = 'release_loaded'
            WHERE retired_at IS NULL AND code = @code AND (kind <> 'rate' OR @priced)
              AND coalesce(effective_from, date_of_service) <= @date AND coalesce(effective_to, date_of_service) >= @date
            """,
            new { now = clock.GetUtcNow(), code, date, priced },
            cancellationToken: cancellationToken));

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
