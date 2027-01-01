using System.Globalization;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Bulk.Results;
using BreakingB.Catalog;
using BreakingB.Engine;
using BreakingB.Pricing;
using BreakingB.Pricing.Contract;
using Npgsql;

namespace BreakingB.Bulk.Jobs;

/// <summary>Lease timing (BULK-10), from the design values: 60 seconds, renewed every 20, 3 attempts.</summary>
public sealed record LeaseOptions
{
    public TimeSpan Length { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan Renew { get; init; } = TimeSpan.FromSeconds(20);

    public int Attempts { get; init; } = 3;

    /// <summary>Claims priced and published together.</summary>
    public int ClaimsPerBatch { get; init; } = 100;
}

/// <summary>One line's result as stored and downloaded: what was priced, from which inputs, with what outcome.</summary>
public sealed record JobLineResult
{
    public required int Claim { get; init; }

    public required int Line { get; init; }

    /// <summary>Matches the result to the claim; treated as PHI (BULK-05).</summary>
    public string? ControlNumber { get; init; }

    public required LineFields Input { get; init; }

    /// <summary>
    /// The code's primary description on the line's date (DESC-05), added when the line is served and never stored, so
    /// licensed text leaves with its license (CPT-06, CPT-10).
    /// </summary>
    public string? Description { get; init; }

    /// <summary>Who published the description: CMS, AMA or ADA (EXP-09).</summary>
    public string? DescriptionSource { get; init; }

    /// <summary>The values first read, where the user edited them in review (EXP-09).</summary>
    public LineFields? Original { get; init; }

    public bool EditedBeforePricing => Original is not null;

    public LineFlag? Flag { get; init; }

    /// <summary>priced, provisional or unavailable.</summary>
    public required string Status { get; init; }

    public ReasonBody? Reason { get; init; }

    /// <summary>The line priced on its requested date, as the REST API returns it.</summary>
    public LineBodyResult? Requested { get; init; }

    /// <summary>The line priced as of a reference date, when the job allows it (ENG-12): to be repriced later.</summary>
    public LineBodyResult? Provisional { get; init; }

    public string? BundleId { get; init; }
}

/// <summary>
/// Prices queued jobs (BULK-10): takes one under a lease, prices it claim by claim with the same encounter rules as the
/// worksheet (EDI-01, ENG-09) and the data pinned when it was queued, and publishes results only while the lease holds.
/// A job priced twice keeps one set of results; a retry resumes after the last claim published.
/// </summary>
public sealed class JobRunner(NpgsqlDataSource database, PricingService pricing, TimeProvider clock, LeaseOptions options)
{
    private static readonly LoadRights NoLoads = new(false, false, null);

    /// <summary>Prices one waiting job, if any; false when none waits.</summary>
    public async Task<bool> RunOneAsync(CancellationToken cancellationToken)
    {
        Lease? lease;
        bool levelOneServed;
        int after;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            lease = await JobStore.TakeAsync(connection, clock.GetUtcNow(), options.Length, options.Attempts);
            if (lease is null)
            {
                return false;
            }

            // CPT content may be withdrawn at any time; a job uses it only while bulk results may show it (CPT-10).
            levelOneServed = (await CptState.ReadAsync(connection, Today)).Serving.Exports;
            after = await JobStore.LastPricedClaimAsync(connection, lease.Job);
        }

        var renewed = clock.GetUtcNow();
        while (true)
        {
            IReadOnlyList<InputRow> page;
            await using (var connection = await database.OpenConnectionAsync(cancellationToken))
            {
                page = await JobStore.InputsAsync(connection, lease.Job, after, options.ClaimsPerBatch);
            }

            // Each claim with the lines of the earlier claims linked to it (EDI-14).
            IReadOnlyDictionary<int, ClaimLinks> links;
            await using (var connection = await database.OpenConnectionAsync(cancellationToken))
            {
                links = page.Count == 0 ? new Dictionary<int, ClaimLinks>() : await JobStore.LinksAsync(connection, lease.Job, after, page[^1].Claim);
            }

            var results = new List<ResultRow>();
            foreach (var claim in page.GroupBy(r => r.Claim))
            {
                results.AddRange((await PriceLinesAsync(lease, [.. claim], levelOneServed, links.GetValueOrDefault(claim.Key))).Select(Row));
            }

            var last = page.Select(r => r.Claim).Distinct().Count() < options.ClaimsPerBatch;
            await using (var connection = await database.OpenConnectionAsync(cancellationToken))
            {
                if (!await JobStore.PublishAsync(connection, lease, results, clock.GetUtcNow(), complete: last))
                {
                    // The lease was lost, expired or the job deleted: nothing more is written.
                    return true;
                }

                BulkMetrics.Published(results.Select(r => r.Status));
                if (last)
                {
                    // Counted now, so that nobody waits for it when the job is opened; if this fails, opening it counts.
                    try
                    {
                        await JobStore.TallyAsync(connection, lease.Job, levelOne: false);
                        await JobStore.TallyAsync(connection, lease.Job, levelOne: true);
                    }
                    catch (NpgsqlException)
                    {
                        return true;
                    }

                    return true;
                }

                if (clock.GetUtcNow() - renewed >= options.Renew)
                {
                    if (!await JobStore.RenewAsync(connection, lease, clock.GetUtcNow(), options.Length))
                    {
                        return true;
                    }

                    renewed = clock.GetUtcNow();
                }
            }

            after = page[^1].Claim;
        }
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>
    /// By line, the hospital estimates a claim's job withholds, with the reason the engine records and the one the
    /// results show; the practitioner's estimates and the rest of the claim are priced.
    /// </summary>
    private async Task<Dictionary<string, (Reason Engine, ReasonBody Shown)>> WithheldAsync(Lease lease, IReadOnlyDictionary<int, InputRow> held, IReadOnlyList<InputRow> priced, DateOnly? publishedAsOf)
    {
        var withheld = new Dictionary<string, (Reason Engine, ReasonBody Shown)>(StringComparer.Ordinal);

        // A hospital line flagged for its CCN is priced by the CCN the user confirms (EDI-02), never by its ZIP code's
        // area (ADR 0041).
        foreach (var line in priced.Where(l => l.Fields.Setting == OppsSystem.Setting && l.Flag is { Input: "ccn" }))
        {
            withheld[line.Line.ToString(CultureInfo.InvariantCulture)] = (new Reason(ReasonCodes.MissingInput, ("input", "the hospital's CMS Certification Number (CCN)")), new ReasonBody(line.Flag!.Reason, line.Flag.Text));
        }

        // The OPPS packages and ranks across the hospital's claim (ENG-09), which the engine sees only in part when a
        // line is held out of pricing: so the hospital's estimates of the lines the claim decides are withheld, as the
        // engine withholds those that depend on a line it cannot price (EDI-07).
        if (held.Count == 0 || !priced.Any(l => l.Fields.Setting == OppsSystem.Setting))
        {
            return withheld;
        }

        var linked = Reason.LinkedUnavailable(held.Keys.Select(k => k.ToString(CultureInfo.InvariantCulture)));
        var data = await pricing.DataAsync(publishedAsOf is null ? lease.BundleId : null, publishedAsOf);
        var heldDays = held.Values.Select(l => l.Fields.DateOfService).ToHashSet();
        var everyDate = heldDays.Contains(null) || held.Values.Any(l => OppsSystem.ChangesEveryDate(l.Fields.Modifiers));

        // A held line could be what lets the services on an inpatient-only procedure's date be paid (chapter 4, 180.7).
        var procedures = data is null ? [] : priced
            .Where(l => l.Fields.Setting == OppsSystem.Setting && l.Fields.DateOfService is { } day && OppsSystem.IsInpatientOnly(data, l.Fields.Code, day))
            .Select(l => l.Fields.DateOfService).ToHashSet();
        foreach (var line in priced.Where(l => l.Fields.Setting == OppsSystem.Setting
                     && (data is null || l.Fields.DateOfService is not { } day
                         || OppsSystem.ClaimDecides(data, l.Fields.Code, day, everyDate || heldDays.Contains(day) || procedures.Contains(day)))))
        {
            withheld.TryAdd(line.Line.ToString(CultureInfo.InvariantCulture), (linked, ResultWriter.Reason(linked)));
        }

        return withheld;
    }

    /// <summary>
    /// Prices a claim's lines together. A line whose inputs cannot be priced here (CPT content not enabled, no date, a count
    /// its code is not paid by) is left out and reported with its flag; every other line is priced, so the engine withholds what
    /// depends on a flagged line and prices the rest (EDI-07). Payment reconciliation prices the same way, with the
    /// releases published by a cutoff in place of the job's bundle (ING-19) and the deductible and coinsurance a
    /// remittance reports (RCN-02).
    /// </summary>
    internal async Task<IReadOnlyList<JobLineResult>> PriceLinesAsync(
        Lease lease, IReadOnlyList<InputRow> lines, bool levelOneServed, ClaimLinks? links, DateOnly? publishedAsOf = null, IReadOnlyDictionary<string, ReportedShare>? reported = null)
    {
        var bundle = publishedAsOf is null ? lease.BundleId?.ToString(CultureInfo.InvariantCulture) : null;
        // No line depends on a service the hospital is paid its cost for, so it is left out without withholding any.
        var atCost = lines.Where(l => l.Fields.PaidAtCost == true && (levelOneServed || !JobLines.IsLevelOne(l.Fields))).Select(l => l.Line).ToHashSet();
        var held = lines.Where(l => !atCost.Contains(l.Line)).Where(l => l.Fields.DateOfService is null || JobLines.KeepsOut(l.Flag) || (!levelOneServed && JobLines.IsLevelOne(l.Fields)))
            .ToDictionary(l => l.Line);
        var priced = lines.Where(l => !held.ContainsKey(l.Line) && !atCost.Contains(l.Line)).ToList();
        var withheld = await WithheldAsync(lease, held, priced, publishedAsOf);
        if (withheld.Count > 0 || reported is { Count: > 0 } || held.Count > 0)
        {
            links = (links ?? new ClaimLinks([], false)) with
            {
                Withheld = withheld.ToDictionary(w => w.Key, w => w.Value.Engine),
                Reported = reported ?? new Dictionary<string, ReportedShare>(),
                HeldOut = [.. held.Values.Where(l => l.Fields.PaidAtCost != true).Select(l => new HeldLine(l.Line.ToString(CultureInfo.InvariantCulture), l.Fields.Code, l.Fields.Modifiers, l.Fields.DateOfService))],
            };
        }

        if (lines.Any(l => l.Fields.MedicareSecondary == true))
        {
            links = (links ?? new ClaimLinks([], false)) with { MedicareSecondary = true };
        }

        var requested = new Dictionary<string, LineBodyResult>(StringComparer.Ordinal);
        var provisional = new Dictionary<string, LineBodyResult>(StringComparer.Ordinal);
        var unpriced = new Dictionary<string, ReasonBody>(StringComparer.Ordinal);
        var refused = new Dictionary<string, ReasonBody>(StringComparer.Ordinal);
        if (priced.Count > 0)
        {
            var body = new PriceRequestBody
            {
                Settings = lease.QpStatus is { } status ? new SettingsBody { QpStatus = status } : null,
                Lines = [.. priced.Select(l => JobLines.Body(l.Line, l.Fields))],
                BundleId = bundle,
                PublishedAsOf = publishedAsOf,
                Include = [RequestReader.Trace],
            };
            var outcome = await pricing.PriceAsync(body, NoLoads, Today, Channels.Bulk, links);
            Collect(outcome, requested, provisional: null, unpriced);
            for (var i = 0; i < priced.Count && outcome.Errors.Count > 0; i++)
            {
                // A field error names the line by its place in the request; the other lines could not be priced either.
                var own = outcome.Errors.FirstOrDefault(e => e.Field.StartsWith($"lines[{i}]", StringComparison.Ordinal));
                unpriced[priced[i].Line.ToString(CultureInfo.InvariantCulture)] = new ReasonBody(
                    ReasonCodes.InputInvalid, own?.Message ?? "Another line of the claim has inputs that cannot be priced.");
            }

            // Provisional estimates only when the owner asked for them (ENG-12), from the dates pricing offers.
            var offer = outcome.Result?.Offer ?? outcome.Unpriced?.Offer;
            if (lease.SaysWhyLeftOut && offer is not null)
            {
                // Why a line gets none, unless it is only that no earlier day has rates.
                foreach (var line in offer.Refused.Where(r => r.Reason != ReasonCodes.NoReferenceDate))
                {
                    refused[line.Line] = new ReasonBody(line.Reason, line.Text);
                }
            }

            if (lease.Provisional && offer is { Sets.Count: > 0 })
            {
                var accepted = body with { ReferenceDates = [.. offer.Sets.Select(s => new AcceptedDateBody { Lines = s.Lines, Date = s.Date })] };
                Collect(await pricing.PriceAsync(accepted, NoLoads, Today, Channels.Bulk, links), requested: null, provisional, unpriced: null);
            }
        }

        // The engine has withheld these estimates before cost sharing; what is left of them, their labels and math, goes too.
        bool Withheld(KeyValuePair<string, LineBodyResult> entry) => withheld.ContainsKey(entry.Key) && entry.Value.Estimates.Any(e => e.Payee != ResultWriter.Clinician);
        foreach (var (id, result) in requested.Where(Withheld).ToList())
        {
            requested[id] = JobLines.WithholdHospital(result, withheld[id].Shown);
        }

        foreach (var (id, result) in provisional.Where(Withheld).ToList())
        {
            if (JobLines.WithholdHospital(result, withheld[id].Shown) is { Unavailable: null } kept)
            {
                provisional[id] = kept;
            }
            else
            {
                provisional.Remove(id);
            }
        }

        return [.. lines.Select(line =>
        {
            var id = line.Line.ToString(CultureInfo.InvariantCulture);
            var flag = held.TryGetValue(line.Line, out var h) ? h.Flag ?? (JobLines.IsLevelOne(h.Fields) ? JobLines.LevelOneOff : null) : line.Flag;
            requested.TryGetValue(id, out var asked);
            provisional.TryGetValue(id, out var asOf);
            var status = JobLines.HasAmount(asked) ? "priced" : JobLines.HasAmount(asOf) ? "provisional" : "unavailable";

            // A row whose estimate has no allowed amount, such as a withheld hospital estimate beside the practitioner's,
            // gives that amount's reason, so the reason counts find the lines a total leaves out.
            var missing = JobLines.Shown(asked?.Estimates)?.Amounts.GetValueOrDefault("allowed") is { Status: "unavailable", Reason: { } unshown } ? unshown : null;
            var reason = atCost.Contains(line.Line) ? new ReasonBody(JobLines.HospitalsOwn.Reason, JobLines.HospitalsOwn.Text)
                : held.ContainsKey(line.Line) ? (flag is null ? new ReasonBody(ReasonCodes.MissingInput, "The line has no date of service.") : new ReasonBody(flag.Reason, flag.Text))
                : status == "unavailable" && refused.TryGetValue(id, out var none) ? none
                : unpriced.TryGetValue(id, out var why) ? why
                : asked?.Unavailable ?? missing;
            var denied = Denials.Of(JobLines.Shown((status == "provisional" ? asOf : asked)?.Estimates));
            return new JobLineResult
            {
                Claim = line.Claim,
                Line = line.Line,
                ControlNumber = line.ControlNumber,
                Input = line.Fields,
                Original = line.Original,
                Flag = flag,
                Status = status,
                Reason = denied ?? (status == "priced" ? missing : reason),
                Requested = asked,
                Provisional = asOf,
                BundleId = bundle,
            };
        })];
    }

    /// <summary>A line's result as the job stores it, with the columns its summary and filters read.</summary>
    private static ResultRow Row(JobLineResult stored)
    {
        var estimate = JobLines.Shown(stored);
        return new ResultRow(
            stored.Claim,
            stored.Line,
            stored.Status,
            stored.Flag is not null,
            stored.Reason?.Reason,
            estimate?.PaymentSystem,
            estimate?.Facts.ChargeReview.Status,
            (stored.Status == "provisional" ? stored.Provisional : stored.Requested)?.DateBasis.Kind ?? "requestedDate",
            stored.Status == "provisional" ? stored.Provisional?.DateBasis.Date : null,
            estimate?.Amounts.TryGetValue("allowed", out var allowed) == true && decimal.TryParse(allowed.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ? amount : null,
            JsonSerializer.Serialize(ResultFiles.WithoutTraces(stored), JobStore.Json),
            estimate?.Facts.GeographicBasis,
            // Only an estimate that the status changes says which one it is for, and one denied is $0.00 either way.
            new[] { stored.Requested, stored.Provisional }.Any(r => r?.Estimates.Any(e => e.QpStatus is not null && e.Amounts.GetValueOrDefault("allowed")?.Value != "0.00") == true),
            ResultFiles.Traces(stored));
    }

    private static void Collect(PricingOutcome outcome, Dictionary<string, LineBodyResult>? requested, Dictionary<string, LineBodyResult>? provisional, Dictionary<string, ReasonBody>? unpriced)
    {
        if (outcome.Result is { } result)
        {
            foreach (var line in result.Lines)
            {
                requested?.TryAdd(line.Id, line);
            }

            foreach (var line in result.Provisional?.Lines ?? [])
            {
                provisional?.TryAdd(line.Id, line);
            }
        }
        else if (outcome.Unpriced is { } none)
        {
            unpriced?.TryAdd(none.Line ?? string.Empty, new ReasonBody(none.Reason, none.Detail));
        }
    }
}
