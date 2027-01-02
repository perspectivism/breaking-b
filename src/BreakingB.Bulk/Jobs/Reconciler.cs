using System.Globalization;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Pricing;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;
using Npgsql;

namespace BreakingB.Bulk.Jobs;

/// <summary>
/// An adjustment as reported, with what it means only where a CMS source documents the code (RCN-03). Amounts are
/// strings, as every amount in the API is.
/// </summary>
/// <param name="Meaning">Deductible, Coinsurance, Sequestration or Less because another insurer paid first; null for any other code, which is shown without a description.</param>
public sealed record ReportedAdjustment(string Group, string Reason, string Amount, string? Quantity, string? Meaning);

/// <summary>The priced line a report row names: its place in the job and the inputs it was priced from.</summary>
public sealed record PricedSide(int Claim, int Line, string Code, IReadOnlyList<string> Modifiers, DateOnly? DateOfService, string? Charge, string? Units)
{
    [System.ComponentModel.Description("The claim file the claim is in, in the order they were added; null when the job has one.")]
    public int? File { get; init; }

    [System.ComponentModel.Description("The claim's number in that file; null when the job has one.")]
    public int? FileClaim { get; init; }
}

/// <summary>The remittance line a report row names, with its claim's status, adjustments and remarks, all as reported.</summary>
public sealed record RemittanceSide
{
    public required int File { get; init; }

    public required int Claim { get; init; }

    /// <summary>The line in the claim; null for a claim denied as a whole, which has none.</summary>
    public int? Line { get; init; }

    [System.ComponentModel.Description("The day of the check or transfer the claim is in; null when the file gives none.")]
    public DateOnly? Paid { get; init; }

    public required string ClaimStatus { get; init; }

    /// <summary>The claim's charge, payment and patient responsibility, as reported (CLP03 to CLP05); claims are not compared.</summary>
    public string? ClaimCharge { get; init; }

    public string? ClaimPayment { get; init; }

    public string? ClaimPatientResponsibility { get; init; }

    public IReadOnlyList<ReportedAdjustment> ClaimAdjustments { get; init; } = [];

    public IReadOnlyList<string> ClaimRemarks { get; init; } = [];

    public string? Qualifier { get; init; }

    public string? Code { get; init; }

    public IReadOnlyList<string> Modifiers { get; init; } = [];

    public string? OriginalCode { get; init; }

    public IReadOnlyList<string>? OriginalModifiers { get; init; }

    public DateOnly? From { get; init; }

    public DateOnly? Through { get; init; }

    public string? UnitsPaid { get; init; }

    public string? OriginalUnits { get; init; }

    public string? Charge { get; init; }

    public string? Payment { get; init; }

    public string? Allowed { get; init; }

    public IReadOnlyList<ReportedAdjustment> Adjustments { get; init; } = [];

    public IReadOnlyList<string> Remarks { get; init; } = [];
}

/// <summary>
/// Like with like (RCN-02): the reported allowed amount with the estimated one, and the reported payment with the
/// estimated Medicare payment recalculated with the deductible and coinsurance the remittance reports.
/// </summary>
public sealed record Comparison
{
    public required string PaymentSystem { get; init; }

    public string? Setting { get; init; }

    public string? QpStatus { get; init; }

    public string? EstimatedAllowed { get; init; }

    public string? ReportedAllowed { get; init; }

    /// <summary>Reported less estimated.</summary>
    public string? AllowedDifference { get; init; }

    public string? EstimatedPayment { get; init; }

    public string? ReportedPayment { get; init; }

    /// <summary>Reported less estimated.</summary>
    public string? PaymentDifference { get; init; }

    /// <summary>Why the payment is not compared, when it is not.</summary>
    public ReasonBody? PaymentNotCompared { get; init; }

    /// <summary>The estimate compared, as recalculated, with its steps.</summary>
    public EstimateBody? Estimate { get; init; }
}

/// <summary>One row of a payment reconciliation report.</summary>
public sealed record ReconciliationResult
{
    /// <summary>matched, priced (a priced line alone), remittance (a remittance line alone) or skipped (a remittance claim not read).</summary>
    public required string Kind { get; init; }

    /// <summary>The status, with its text from the reason-code catalog (RES-04).</summary>
    public required ReasonBody Status { get; init; }

    /// <summary>Why, when the status needs one.</summary>
    public IReadOnlyList<ReasonBody> Reasons { get; init; } = [];

    /// <summary>The claim control number, treated as PHI (BULK-05).</summary>
    public string? ControlNumber { get; init; }

    public PricedSide? Priced { get; init; }

    public RemittanceSide? Remittance { get; init; }

    /// <summary>
    /// One comparison for each estimate the line has: more than one when the setting or qualifying APM participant
    /// status is not known (ADJ-10, PS-04).
    /// </summary>
    public IReadOnlyList<Comparison> Comparisons { get; init; } = [];

    /// <summary>
    /// The code's primary description on the line's date (DESC-05), added when the row is served and never stored, so it
    /// follows the CPT license.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>Who published the description: CMS, AMA or ADA (EXP-09).</summary>
    public string? DescriptionSource { get; init; }

    /// <summary>The publication cutoff compared with (ING-19), or null for the job's own bundle.</summary>
    public DateOnly? PublishedAsOf { get; init; }

    public string? BundleId { get; init; }
}

/// <summary>
/// The claim control numbers of a job and of its remittances. A remittance repeats the claim's number (RCN-02), but Medicare
/// keeps and returns only its first 20 characters (docs/bulk-and-edi.md, Matching), so a longer one is also answered by
/// those 20. A skipped 837 claim counts as one of the job's claims, so a number it shares is never matched as certain;
/// it is never compared, so a remittance claim that answers it alone says so instead. A payment Medicare took back, and
/// the one it took back, are settled first, so what replaced them can still be the one answer.
/// </summary>
internal sealed class ClaimNumbers
{
    private const int Kept = 20;

    private readonly IReadOnlyDictionary<string, int> _claims;
    private readonly IReadOnlyDictionary<string, SkippedNumber> _skipped;
    private readonly IReadOnlyDictionary<string, int> _remittances;
    private readonly IReadOnlyDictionary<string, SkippedNumber> _unread;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<PaidClaim>> _takenBack;
    private readonly Dictionary<string, (int Count, int Numbers, string Claim)> _shortened;
    private readonly Dictionary<string, (PaidClaim Claim, bool Corrected)> _settled = new(StringComparer.Ordinal);

    /// <param name="counts">How many claims have each number: priced and skipped in the job, and in the remittances.</param>
    public ClaimNumbers(ControlNumberCounts counts)
    {
        var claims = new Dictionary<string, int>(counts.Job, StringComparer.Ordinal);
        foreach (var (number, skipped) in counts.Skipped)
        {
            claims[number] = claims.GetValueOrDefault(number) + skipped.Count;
        }

        var remittances = new Dictionary<string, int>(counts.Remittance, StringComparer.Ordinal);
        foreach (var (number, paid) in counts.TakenBack)
        {
            if (Settle(paid) is { } settled)
            {
                _settled[number] = settled;
                remittances[number] = 1;
            }
        }

        (_claims, _skipped, _remittances, _unread, _takenBack) = (claims, counts.Skipped, remittances, counts.Unread, counts.TakenBack);
        _shortened = _claims.Where(c => c.Key.Length > Kept).GroupBy(c => Shorten(c.Key), StringComparer.Ordinal).ToDictionary(g => g.Key, g => (g.Sum(c => c.Value), g.Count(), g.First().Key), StringComparer.Ordinal);
    }

    /// <summary>How many remittance claims could answer a claim with this number.</summary>
    public int Remittances(string claim) => _remittances.GetValueOrDefault(claim) + (claim.Length > Kept ? _remittances.GetValueOrDefault(Shorten(claim)) : 0);

    /// <summary>The remittance claim that answers a claim with this number but could not be read, or the first of them; else null.</summary>
    public SkippedNumber? Unread(string claim) => _unread.GetValueOrDefault(claim) ?? _unread.GetValueOrDefault(Shorten(claim));

    /// <summary>
    /// The numbers that more than one claim or remittance claim has and whose lines can tell them apart (<see cref="RepeatedNumbers"/>):
    /// the job's, by the remittance's. Left out are those with a skipped claim, whose lines are not known, or a payment taken back.
    /// </summary>
    public IReadOnlyDictionary<string, string> Repeated() => _remittances
        .Where(r => !_takenBack.ContainsKey(r.Key) && Numbers(r.Key) == 1 && (r.Value > 1 || Claims(r.Key) > 1) && r.Value <= RepeatedNumbers.Most && Claims(r.Key) <= RepeatedNumbers.Most)
        .Select(r => (Remittance: r.Key, Claim: Whole(r.Key)))
        .Where(r => !_skipped.ContainsKey(r.Claim) && Returned(r.Claim) == r.Remittance && Remittances(r.Claim) == _remittances[r.Remittance])
        .ToDictionary(r => r.Remittance, r => r.Claim, StringComparer.Ordinal);

    /// <summary>How many of the job's claims a remittance claim with this number could answer.</summary>
    public int Claims(string remittance) => _claims.GetValueOrDefault(remittance) + _shortened.GetValueOrDefault(remittance).Count;

    /// <summary>How many different numbers those claims have: more than one only when they share the 20 characters Medicare keeps.</summary>
    private int Numbers(string remittance) => (_claims.ContainsKey(remittance) ? 1 : 0) + _shortened.GetValueOrDefault(remittance).Numbers;

    /// <summary>The number of the job's claims that a remittance claim with this number answers, when they have one.</summary>
    private string Whole(string remittance) => _claims.ContainsKey(remittance) ? remittance : _shortened[remittance].Claim;

    /// <summary>The number a remittance claim that answers a claim with this one has.</summary>
    public string Returned(string claim) => _remittances.ContainsKey(claim) ? claim : Shorten(claim);

    /// <summary>
    /// Why a remittance claim with this number is matched to none: claims whose numbers Medicare cut to the same 20
    /// characters, a claim the job has more than once, as when it was sent again, or a claim answered more than once.
    /// </summary>
    public Reason Uncertain(string remittance)
    {
        if (Claims(remittance) <= 1)
        {
            return new Reason(ReasonCodes.MatchUncertain, [("what", "remittance claim")]);
        }

        if (Numbers(remittance) > 1)
        {
            return new Reason(ReasonCodes.ClaimNumbersShortened, []);
        }

        // With one of them skipped, the report shows only the other, so it says where the skipped one is.
        return Claims(remittance) == 2 && _skipped.GetValueOrDefault(Whole(remittance)) is { Count: 1 } skipped
            ? new Reason(ReasonCodes.ClaimRepeatedSkipped, [("why", $"{skipped.Position}: {skipped.Reason}")])
            : new Reason(ReasonCodes.ClaimRepeated, []);
    }

    /// <summary>The number of the one remittance claim that answers a claim with this one, when neither could match another; else null.</summary>
    public string? Answer(string claim)
    {
        var number = Returned(claim);
        return Remittances(claim) == 1 && Claims(number) == 1 ? number : null;
    }

    /// <summary>The skipped claim, or the first of them, that a remittance claim with this number answers, when no claim read could be meant; else null.</summary>
    public SkippedNumber? Skipped(string remittance) =>
        Numbers(remittance) == 1 && _skipped.GetValueOrDefault(Whole(remittance)) is { } skipped && skipped.Count == Claims(remittance) ? skipped : null;

    /// <summary>Whether a remittance claim with this number answers one claim that no other could.</summary>
    public bool Answers(string remittance) =>
        Claims(remittance) == 1 && Remittances(Whole(remittance)) == 1;

    /// <summary>Whether this is the remittance claim that answers for its number: the only one, or the one left once payments taken back are settled.</summary>
    public bool Stands(StoredRemittance remittance) =>
        !_settled.TryGetValue(remittance.ControlNumber!, out var settled) || (settled.Claim.File, settled.Claim.Claim) == (remittance.File, remittance.Claim);

    /// <summary>Whether Medicare took back an earlier payment and the claim that answers for this number replaced it.</summary>
    public bool Corrected(string remittance) => _settled.TryGetValue(remittance, out var settled) && settled.Corrected;

    /// <summary>
    /// Which of the remittance claims with one number stands, when Medicare took a payment back (S28: a reversed claim
    /// negates the original, and another claim gives the corrected amounts, whose charge can be another): the one paid
    /// with or after the last reversal, or that reversal when nothing replaced it. Null, so the match stays uncertain,
    /// when a payment before it was never taken back, as when a clinic uses one number for two claims, when a
    /// date is missing, or when several could have replaced it.
    /// </summary>
    internal static (PaidClaim Claim, bool Corrected)? Settle(IReadOnlyList<PaidClaim> claims)
    {
        if (claims is [var only])
        {
            return (only, false);
        }

        var reversals = claims.Where(c => c.Status == RemittanceClaim.Reversal).OrderBy(c => c.Paid).ThenBy(c => c.File).ThenBy(c => c.Claim).ToList();
        if (reversals.Count == 0 || claims.Any(c => c.Paid is null))
        {
            return null;
        }

        var last = reversals[^1];
        var before = claims.Where(c => c.Status != RemittanceClaim.Reversal && c.Paid < last.Paid).ToList();
        var after = claims.Where(c => c.Status != RemittanceClaim.Reversal && c.Paid >= last.Paid).ToList();

        // The charge tells which payments the reversals took back: one left standing is another claim's.
        int Reversed(decimal charge) => reversals.Count(r => -r.Charge == charge);
        if (before.CountBy(c => c.Charge).Any(c => c.Value > Reversed(c.Key)))
        {
            return null;
        }

        // With more than one charge, it also tells a payment taken back the day it was made from what replaced it.
        if (after.Count > 1 && claims.Select(c => Math.Abs(c.Charge)).Distinct().Count() > 1)
        {
            after.RemoveAll(c => c.Paid == last.Paid && Reversed(c.Charge) > before.Count(b => b.Charge == c.Charge));
            if (after.Count != 1)
            {
                return null;
            }
        }

        return after switch
        {
            [] => (last, false),
            [var replaced] => (replaced, true),
            _ => null,
        };
    }

    private static string Shorten(string number) => number.Length > Kept ? number[..Kept].TrimEnd() : number;
}

/// <summary>
/// Runs payment reconciliations (RCN-01, RCN-02): takes one under a lease once its job is complete, matches the
/// remittance claims and lines to the job's claims in memory, prices each matched claim again with the deductible and
/// coinsurance the remittance reports, compares, and publishes the report a batch at a time while the lease holds.
/// </summary>
public sealed class Reconciler(NpgsqlDataSource database, JobRunner runner, TimeProvider clock, LeaseOptions options)
{
    /// <summary>
    /// The difference within which amounts match, a design value: CMS's Pricer and Breaking B can round a step
    /// differently by a cent (open items 82 and 85).
    /// </summary>
    public const decimal Tolerance = 0.01m;

    private const int RemittancePage = 500;

    private const string PhysicianFeeSchedule = "physician-fee-schedule";

    /// <summary>Reconciles one waiting job, if any; false when none waits.</summary>
    public async Task<bool> RunOneAsync(CancellationToken cancellationToken)
    {
        ReconciliationLease? lease;
        bool levelOneServed;
        ClaimNumbers numbers;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        {
            lease = await ReconciliationStore.TakeAsync(connection, clock.GetUtcNow(), options.Length, options.Attempts);
            if (lease is null)
            {
                return false;
            }

            levelOneServed = (await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))).Serving.Exports;
            numbers = new ClaimNumbers(await ReconciliationStore.ControlNumbersAsync(connection, lease.Job));
        }

        var written = 0;
        var renewed = clock.GetUtcNow();
        var after = 0;
        var repeated = await RepeatedAsync(lease.Job, numbers, cancellationToken);
        while (true)
        {
            IReadOnlyList<InputRow> page;
            IReadOnlyDictionary<int, ClaimLinks> links;
            Dictionary<string, StoredRemittance> remittances;
            Dictionary<(int File, int Claim), StoredRemittance> told;
            await using (var connection = await database.OpenConnectionAsync(cancellationToken))
            {
                page = await JobStore.InputsAsync(connection, lease.Job, after, options.ClaimsPerBatch);
                links = page.Count == 0 ? new Dictionary<int, ClaimLinks>() : await JobStore.LinksAsync(connection, lease.Job, after, page[^1].Claim);
                var certain = page.Select(l => l.ControlNumber).OfType<string>().Distinct(StringComparer.Ordinal).Select(numbers.Answer).OfType<string>().ToList();
                // A file finished since the counts were read requeues the reconciliation, so this run publishes nothing;
                // until it stops, a number now held twice is left unmatched rather than stopping the worker.
                var shared = page.Where(l => l.ControlNumber is not null && repeated.For(l.Claim) is { Answers.Count: > 0 }).Select(l => numbers.Returned(l.ControlNumber!)).Distinct(StringComparer.Ordinal).ToList();
                told = shared.Count == 0 ? [] : (await ReconciliationStore.RemittancesAsync(connection, lease.Job, shared)).Where(r => r.Fields is not null).ToDictionary(r => (r.File, r.Claim));
                remittances = certain.Count == 0 ? [] : (await ReconciliationStore.RemittancesAsync(connection, lease.Job, certain))
                    .Where(r => r.Fields is not null && numbers.Stands(r)).GroupBy(r => r.ControlNumber!, StringComparer.Ordinal).Where(g => g.Count() == 1)
                    .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
            }

            var rows = new List<ReconciliationResult>();
            foreach (var claim in page.GroupBy(r => r.Claim))
            {
                rows.AddRange(await ClaimAsync(lease, [.. claim], levelOneServed, links.GetValueOrDefault(claim.Key), numbers, remittances, repeated.For(claim.Key), told));
            }

            if (!await PublishAsync(lease, written, rows, complete: false, cancellationToken))
            {
                return true;
            }

            written += rows.Count;
            if (!await RenewAsync(lease, renewed, cancellationToken))
            {
                return true;
            }

            renewed = clock.GetUtcNow() - renewed >= options.Renew ? clock.GetUtcNow() : renewed;
            if (page.Select(r => r.Claim).Distinct().Count() < options.ClaimsPerBatch)
            {
                break;
            }

            after = page[^1].Claim;
        }

        // Then the remittance claims that answer no claim, or no single one, and those that could not be read.
        var cursor = (File: 0, Claim: 0);
        while (true)
        {
            IReadOnlyList<StoredRemittance> page;
            await using (var connection = await database.OpenConnectionAsync(cancellationToken))
            {
                page = await ReconciliationStore.AllRemittancesAsync(connection, lease.Job, cursor, RemittancePage);
            }

            var rows = page.SelectMany(r => Unanswered(r, numbers, repeated, lease)).ToList();
            var last = page.Count < RemittancePage;
            if (!await PublishAsync(lease, written, rows, last, cancellationToken) || last)
            {
                return true;
            }

            written += rows.Count;
            if (!await RenewAsync(lease, renewed, cancellationToken))
            {
                return true;
            }

            renewed = clock.GetUtcNow() - renewed >= options.Renew ? clock.GetUtcNow() : renewed;
            cursor = (page[^1].File, page[^1].Claim);
        }
    }

    /// <summary>Tells apart the claims that share a number, a few numbers at a time, so only what was told is held.</summary>
    private async Task<RepeatedNumbers> RepeatedAsync(Guid job, ClaimNumbers numbers, CancellationToken cancellationToken)
    {
        var told = new RepeatedNumbers();
        var repeated = numbers.Repeated();
        if (repeated.Count == 0)
        {
            return told;
        }

        await using var inputs = await database.OpenConnectionAsync(cancellationToken);
        await using var others = await database.OpenConnectionAsync(cancellationToken);
        var waiting = new Dictionary<string, List<InputRow>>(StringComparer.Ordinal);
        var lines = 0;
        await foreach (var row in JobStore.InputsWithAsync(inputs, job, [.. repeated.Values]).WithCancellation(cancellationToken))
        {
            if (lines >= RepeatedLines && !waiting.ContainsKey(row.ControlNumber!))
            {
                await TellAsync();
            }

            if (!waiting.TryGetValue(row.ControlNumber!, out var same))
            {
                waiting[row.ControlNumber!] = same = [];
            }

            same.Add(row);
            lines++;
        }

        await TellAsync();
        return told;

        async Task TellAsync()
        {
            var answers = (await ReconciliationStore.RemittancesAsync(others, job, [.. waiting.Keys.Select(numbers.Returned)]))
                .Where(r => r.Fields is not null).ToLookup(r => r.ControlNumber!, StringComparer.Ordinal);
            foreach (var (number, rows) in waiting)
            {
                told.Add([.. rows.GroupBy(r => r.Claim).Select(g => (IReadOnlyList<InputRow>)[.. g])], [.. answers[numbers.Returned(number)]]);
            }

            waiting.Clear();
            lines = 0;
        }
    }

    /// <summary>About how many lines of claims that share a number are held at a time, a design value.</summary>
    private const int RepeatedLines = 5_000;

    private async Task<bool> PublishAsync(ReconciliationLease lease, int after, List<ReconciliationResult> rows, bool complete, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await ReconciliationStore.PublishAsync(
            connection,
            lease,
            after,
            [.. rows.Select(ToStore)],
            clock.GetUtcNow(),
            complete);
    }

    /// <summary>
    /// A row as it is stored: with its code, and its differences and charge when it was paid less or more than estimated, or denied,
    /// so the report can add them up and put the largest first (RCN-05). Where the line has several estimates, the first,
    /// closest to what was reported, counts, so a total never says more than the least that differs.
    /// </summary>
    private static ReconciliationRowToStore ToStore(ReconciliationResult row)
    {
        var stored = new ReconciliationRowToStore(row.Kind, row.Status.Reason, JsonSerializer.Serialize(row, JobStore.Json), row.Priced?.Code ?? row.Remittance?.Code, row.Priced?.DateOfService ?? row.Remittance?.From);
        if (row.Status.Reason is not (ReasonCodes.PotentialUnderpayment or ReasonCodes.PotentialOverpayment or ReasonCodes.Denied))
        {
            return stored;
        }

        var closest = row.Comparisons is [var first, ..] ? first : null;
        return stored with
        {
            PaymentDifference = Amount(closest?.PaymentDifference),
            AllowedDifference = Amount(closest?.AllowedDifference),
            // A claim denied as a whole reports no charge for a line: the line's own is what was billed.
            Charge = Amount(row.Remittance?.Charge ?? row.Priced?.Charge),
        };
    }

    /// <summary>A line's estimates with the one closest to what was reported first, which is the one the totals count.</summary>
    private static IReadOnlyList<Comparison> ClosestFirst(IReadOnlyList<Comparison> comparisons)
    {
        static decimal Size(string? text) => Math.Abs(Amount(text) ?? decimal.MaxValue);
        return [.. comparisons.OrderBy(c => Size(c.PaymentDifference)).ThenBy(c => Size(c.AllowedDifference))];
    }

    private static decimal? Amount(string? text) =>
        text is null ? null : decimal.Parse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    private async Task<bool> RenewAsync(ReconciliationLease lease, DateTimeOffset renewed, CancellationToken cancellationToken)
    {
        if (clock.GetUtcNow() - renewed < options.Renew)
        {
            return true;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await ReconciliationStore.RenewAsync(connection, lease, clock.GetUtcNow(), options.Length);
    }

    /// <summary>The rows for one of the job's claims: its lines, matched or not, then its remittance claim's lines left over.</summary>
    private async Task<IReadOnlyList<ReconciliationResult>> ClaimAsync(
        ReconciliationLease lease,
        IReadOnlyList<InputRow> lines,
        bool levelOneServed,
        ClaimLinks? links,
        ClaimNumbers numbers,
        Dictionary<string, StoredRemittance> remittances,
        RepeatedAnswer? repeated,
        Dictionary<(int File, int Claim), StoredRemittance> told)
    {
        var number = lines[0].ControlNumber;
        if (number is null || numbers.Remittances(number) == 0)
        {
            return number is not null && numbers.Unread(number) is { } unread
                ? [.. lines.Select(l => Alone(l, ReasonCodes.NeedsReview, Body(ReasonCodes.RemittanceClaimUnread, ("why", $"{unread.Position}: {unread.Reason}")), lease))]
                : [.. lines.Select(l => Alone(l, ReasonCodes.Unmatched, Body(ReasonCodes.PricedClaimUnanswered), lease))];
        }

        if (repeated is { Answers.Count: 0 })
        {
            return [.. lines.Select(l => Alone(l, ReasonCodes.Unmatched, Body(ReasonCodes.PricedLineUnmatched), lease))];
        }

        // Almost always one; several only when each answers other lines of the claim.
        var answers = repeated is not null ? [.. repeated.Answers.Select(told.GetValueOrDefault)]
            : new[] { numbers.Answer(number) is { } certain ? remittances.GetValueOrDefault(certain) : null };
        if (answers.Any(a => a is null))
        {
            return [.. lines.Select(l => Alone(l, ReasonCodes.NeedsReview, ResultWriter.Reason(numbers.Uncertain(numbers.Returned(number))), lease))];
        }

        var pairs = new Dictionary<InputRow, RemittanceLine>();
        var from = new Dictionary<InputRow, StoredRemittance>();
        var uncertainLines = new HashSet<InputRow>();
        var leftOver = new List<(StoredRemittance Stored, RemittanceLine Line, bool Uncertain)>();
        foreach (var answer in answers.OfType<StoredRemittance>())
        {
            var (matched, unsure, uncertainRemittances) = Match(lines, answer.Fields!.Lines, answer.Fields.Status == RemittanceClaim.Reversal);
            foreach (var (line, remittance) in matched)
            {
                (pairs[line], from[line]) = (remittance, answer);
            }

            uncertainLines.UnionWith(unsure);
            var used = matched.Values.Select(r => r.Number).ToHashSet();
            leftOver.AddRange(answer.Fields.Lines.Where(r => !used.Contains(r.Number)).Select(r => (answer, r, uncertainRemittances.Contains(r))));
        }

        // The deductible and coinsurance the remittance reports for each matched line (S22 requirement 8297.2). A line paid
        // nothing that reports neither, denied or not, does not say that the patient owes nothing.
        var reported = pairs
            .Where(p => !Negative(from[p.Key].Fields!, p.Value) && !IsDenied(p.Value) && (p.Value.Payment != 0 || Sum(p.Value, "PR", "1") != 0 || Sum(p.Value, "PR", "2") != 0))
            .ToDictionary(
                p => p.Key.Line.ToString(CultureInfo.InvariantCulture),
                p => new ReportedShare(Sum(p.Value, "PR", "1"), Sum(p.Value, "PR", "2"), p.Value.Allowed),
                StringComparer.Ordinal);
        var priced = (await runner.PriceLinesAsync(lease.AsJobLease(), lines, levelOneServed, links, lease.PublishedAsOf, reported))
            .ToDictionary(r => r.Line);

        var rows = new List<ReconciliationResult>();
        foreach (var line in lines)
        {
            if (pairs.TryGetValue(line, out var remittance))
            {
                var row = Compare(line, priced[line.Line], from[line].Fields!, from[line], remittance, lease);
                rows.Add(Said(row with { Comparisons = ClosestFirst(row.Comparisons) }, from[line].Fields!));
            }
            else if (answers is [{ Fields.DeniedWhole: true } whole])
            {
                var row = DeniedWhole(line, priced[line.Line], whole, lease);
                rows.Add(Said(row with { Comparisons = ClosestFirst(row.Comparisons) }, whole.Fields));
            }
            else if (uncertainLines.Contains(line))
            {
                rows.Add(Said(Alone(line, ReasonCodes.NeedsReview, Body(ReasonCodes.MatchUncertain, ("what", "remittance line")), lease), answers[0]!.Fields!));
            }
            else
            {
                rows.Add(Said(Alone(line, ReasonCodes.Unmatched, Body(ReasonCodes.PricedLineUnmatched), lease), answers[0]!.Fields!));
            }
        }

        // A hospital's remittance lists its lines without a code too; those paid nothing apart say nothing to check.
        foreach (var (stored, remittance, unsure) in leftOver.Where(r => Coded(r.Line) || r.Line.Payment != 0))
        {
            var why = unsure ? Body(ReasonCodes.MatchUncertain, ("what", "priced line")) : Body(Coded(remittance) ? ReasonCodes.RemittanceLineUnmatched : ReasonCodes.RevenueLineNotPriced);
            rows.Add(Said(Remitted(stored, stored.Fields!, remittance, unsure ? ReasonCodes.NeedsReview : ReasonCodes.Unmatched, why, lease), stored.Fields!));
        }

        return rows;

        // Said last, after what decides each row's status, on every row that does not say it already.
        ReconciliationResult Said(ReconciliationResult row, RemittanceClaim claim)
        {
            var history = claim.Status == RemittanceClaim.Reversal ? Body(ReasonCodes.PaymentTakenBack)
                : numbers.Corrected(claim.ControlNumber) ? Body(ReasonCodes.PaymentCorrected)
                : repeated?.Again is { } paid ? Body(repeated.Later ? ReasonCodes.ClaimDeniedAgain : ReasonCodes.ClaimAnsweredAgain, ("date", paid.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
                : null;
            return history is null || row.Reasons.Any(o => o.Reason == history.Reason) ? row : row with { Reasons = [.. row.Reasons, history] };
        }
    }

    /// <summary>
    /// Pairs remittance lines with priced lines by the code, modifiers and charge the claim gave, and the date when the
    /// remittance reports one (S21 section 50.4); what is left, by the same with the modifiers in any order. A pair counts only when neither side could match anything else. A
    /// payment taken back reports the charge as a negative amount (S28).
    /// </summary>
    internal static (Dictionary<InputRow, RemittanceLine> Pairs, HashSet<InputRow> UncertainLines, HashSet<RemittanceLine> UncertainRemittances) Match(
        IReadOnlyList<InputRow> lines, IReadOnlyList<RemittanceLine> remittances, bool takenBack)
    {
        var pairs = new Dictionary<InputRow, RemittanceLine>();
        var uncertainLines = new HashSet<InputRow>();
        var uncertainRemittances = new HashSet<RemittanceLine>();
        var paired = new HashSet<RemittanceLine>();
        foreach (var ordered in new[] { true, false })
        {
            var left = lines.Where(l => !pairs.ContainsKey(l) && !uncertainLines.Contains(l)).ToList();
            var candidates = remittances.Where(r => !paired.Contains(r) && !uncertainRemittances.Contains(r)).ToDictionary(r => r, r => left.Where(l => Fits(l, r, takenBack, ordered)).ToList());
            var claimedBy = left.ToDictionary(l => l, l => candidates.Count(c => c.Value.Contains(l)));
            foreach (var (remittance, fits) in candidates)
            {
                if (fits is [var only] && claimedBy[only] == 1)
                {
                    pairs[only] = remittance;
                    paired.Add(remittance);
                }
                else if (fits.Count > 0)
                {
                    uncertainRemittances.Add(remittance);
                    uncertainLines.UnionWith(fits);
                }
            }
        }

        return (pairs, uncertainLines, uncertainRemittances);
    }

    /// <summary>Whether a remittance line is for a service with a code, and not a hospital's revenue code alone.</summary>
    internal static bool Coded(RemittanceLine line) => line.Submitted.Qualifier != "NU";

    internal static decimal? ChargeOf(InputRow line) =>
        decimal.TryParse(line.Fields.Charge, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var charge) ? charge : null;

    internal static bool Fits(InputRow line, RemittanceLine remittance, bool takenBack, bool ordered)
    {
        var (qualifier, code, modifiers) = remittance.Submitted;
        return qualifier is "HC" or "HP"
            && string.Equals(code, line.Fields.Code, StringComparison.OrdinalIgnoreCase)
            && (ordered ? modifiers.SequenceEqual(line.Fields.Modifiers, StringComparer.OrdinalIgnoreCase)
                : modifiers.Count == line.Fields.Modifiers.Count && modifiers.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(line.Fields.Modifiers.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
            && ChargeOf(line) is { } charge && charge == (takenBack ? -remittance.Charge : remittance.Charge)
            && (remittance.From is not { } from || (line.Fields.DateOfService is { } day && day >= from && day <= (remittance.Through ?? from)));
    }

    private static decimal Sum(RemittanceLine line, string group, string reason) =>
        line.Adjustments.Where(a => a.Group == group && a.Reason == reason).Sum(a => a.Amount);

    private static bool Negative(RemittanceClaim claim, RemittanceLine line) =>
        claim.Charge < 0 || claim.Payment < 0 || line.Charge < 0 || line.Payment < 0 || line.Allowed < 0;

    /// <summary>
    /// Whether Medicare allowed nothing and paid nothing for the line, its adjustments accounting for the whole charge
    /// (RCN-02). A denied line often has no allowed amount at all: then every adjustment must be the provider's to write
    /// off or the patient's to pay (groups CO and PR, S20 section 60.1), none of them the deductible or coinsurance,
    /// since those, or an amount another insurer paid, come with a service Medicare allowed.
    /// </summary>
    internal static bool IsDenied(RemittanceLine line) => AllowsNothing(line) && (line.Allowed == 0 || line.Adjustments.All(a => a.Group is "CO" or "PR"));

    /// <summary>
    /// Whether nothing was paid or allowed for the line, whoever its adjustments leave the charge to: what an answer that
    /// changes no other looks like, such as the one a claim sent twice gets.
    /// </summary>
    internal static bool AllowsNothing(RemittanceLine line) =>
        line.Charge > 0 && line.Payment == 0 && line.Adjustments.Sum(a => a.Amount) == line.Charge && !line.Adjustments.Any(IsAnotherInsurers)
        && (line.Allowed == 0 || (line.Allowed is null && Sum(line, "PR", "1") == 0 && Sum(line, "PR", "2") == 0));

    /// <summary>
    /// Whether an adjustment is what another insurer's payment took off Medicare's (S21 section 40.5.1: reason 23 conveys
    /// the primary payment that affected Medicare's; S27 reports it with group OA).
    /// </summary>
    private static bool IsAnotherInsurers(RemittanceAdjustment adjustment) => adjustment is { Group: "OA", Reason: "23", Amount: not 0 };

    /// <summary>The estimates of a line the remittance can be compared with: every one, those with an amount or a known $0, and those of them for a place.</summary>
    private static (IReadOnlyList<EstimateBody> Estimates, IReadOnlyList<EstimateBody> Comparable, IReadOnlyList<EstimateBody> Local) Estimates(InputRow line, JobLineResult priced)
    {
        // The hospital's estimate answers an 837I line, as the remittance answers the hospital's claim (EDI-02).
        var hospital = line.Fields.Setting == OppsSystem.Setting;
        var estimates = (priced.Requested?.Estimates ?? []).Where(e => !hospital || e.Payee != ResultWriter.Clinician).ToList();
        // A known $0 (ENG-09) has no allowed amount, and its Medicare payment is compared against $0 like any amount. A
        // line Medicare never pays apart was not denied: paid nothing, it matches.
        var comparable = priced.Status != "priced" ? [] : estimates.Where(e => Value(e, "allowed") is not null || KnownZero(e)).ToList();
        return (estimates, comparable, [.. comparable.Where(e => KnownZero(e) || e.Facts.GeographicBasis != "national")]);
    }

    /// <summary>A line of a claim Medicare denied as a whole (RCN-02): what it was estimated to be allowed, and the claim's reasons.</summary>
    private static ReconciliationResult DeniedWhole(InputRow line, JobLineResult priced, StoredRemittance stored, ReconciliationLease lease)
    {
        var claim = stored.Fields!;
        var row = new ReconciliationResult
        {
            Kind = "matched",
            Status = Body(ReasonCodes.NeedsReview),
            ControlNumber = line.ControlNumber,
            Priced = Side(line, lease),
            Remittance = Side(stored, claim, null),
            PublishedAsOf = lease.PublishedAsOf,
            BundleId = priced.BundleId,
        };
        if (claim.AnotherPayer)
        {
            return row with { Reasons = [Body(ReasonCodes.NotOriginalMedicare)] };
        }

        var nothing = new RemittanceLine { Number = 0, Qualifier = "HC", Code = line.Fields.Code, Charge = ChargeOf(line) ?? 0, Payment = 0, Allowed = 0 };
        return row with
        {
            Status = Body(ReasonCodes.Denied),
            Reasons = [Body(ReasonCodes.ClaimDeniedWhole, ("codes", Codes(claim.Adjustments)))],
            Comparisons = [.. Estimates(line, priced).Local.Where(e => !KnownZero(e)).Select(e =>
                Comparing(e, nothing, Body(ReasonCodes.DeniedShareUnknown), allowedCompared: true).Comparison with { ReportedAllowed = null })],
        };
    }

    /// <summary>
    /// Why a physician fee schedule line that differs may be another clinician's (RCN-02): the file named a specialty that gave no
    /// provider type, or named none, and Medicare allowed the share of the physician's amount it pays others. Null when nothing says so.
    /// </summary>
    private static ReasonBody? AnotherClinician(InputRow line, RemittanceLine remittance, IReadOnlyList<Comparison> compared)
    {
        if (line.Fields.ProviderType is not null || compared.Any(c => c.PaymentSystem != PhysicianFeeSchedule))
        {
            return null;
        }

        // The shares the Claims Processing Manual, chapter 12, gives: sections 110 and 120, 85 percent; 150, 240 and 250, 75
        // percent (docs/payment-systems/physician-fee-schedule.md, Practitioner type).
        foreach (var (percent, who) in new[]
        {
            (85, "nurse practitioners, physician assistants and clinical nurse specialists"),
            (75, "clinical social workers, marriage and family therapists and mental health counselors"),
        })
        {
            if (compared.Any(c => Amount(c.EstimatedAllowed) is { } estimated && remittance.Allowed is { } allowed && Math.Abs((estimated * percent / 100) - allowed) <= 2 * Tolerance))
            {
                return Body(
                    ReasonCodes.ProviderTypeMayDiffer,
                    ("why", line.Fields.ProviderTypeUnread == true ? "names the clinician's specialty by a taxonomy code that gives no provider type here" : "does not name the clinician's specialty"),
                    ("percent", percent.ToString(CultureInfo.InvariantCulture)),
                    ("who", who));
            }
        }

        return line.Fields.ProviderTypeUnread == true ? Body(ReasonCodes.ProviderTypeNotRead) : null;
    }

    /// <summary>A matched pair's row: its status, the reasons and the comparison (RCN-02).</summary>
    private static ReconciliationResult Compare(InputRow line, JobLineResult priced, RemittanceClaim claim, StoredRemittance stored, RemittanceLine remittance, ReconciliationLease lease)
    {
        var row = new ReconciliationResult
        {
            Kind = "matched",
            Status = Body(ReasonCodes.NeedsReview),
            ControlNumber = line.ControlNumber,
            Priced = Side(line, lease),
            Remittance = Side(stored, claim, remittance),
            PublishedAsOf = lease.PublishedAsOf,
            BundleId = priced.BundleId,
        };

        if (claim.AnotherPayer)
        {
            return row with { Reasons = [Body(ReasonCodes.NotOriginalMedicare)] };
        }

        if (claim.Status == RemittanceClaim.Reversal)
        {
            return row with { Reasons = [Body(ReasonCodes.PaymentTakenBack)] };
        }

        if (Negative(claim, remittance))
        {
            return row with { Reasons = [Body(ReasonCodes.NegativeAmounts)] };
        }

        var (estimates, comparable, local) = Estimates(line, priced);
        var denied = IsDenied(remittance) && !(comparable.Count > 0 && comparable.All(KnownZero));
        if (denied && comparable.Count == 0)
        {
            return row with { Status = Body(ReasonCodes.Denied) };
        }

        if (priced.Status != "priced" || estimates.Count == 0)
        {
            return row with { Status = Body(ReasonCodes.NoComparableEstimate), Reasons = [priced.Reason ?? priced.Requested?.Unavailable ?? Body(ReasonCodes.NoComparableEstimate)] };
        }

        if (comparable.Count == 0)
        {
            return row with { Status = Body(ReasonCodes.NoComparableEstimate), Reasons = [estimates[0].Amounts.GetValueOrDefault("allowed")?.Reason ?? Body(ReasonCodes.NoComparableEstimate)] };
        }

        if (denied && local.Count == 0)
        {
            return row with { Status = Body(ReasonCodes.Denied) };
        }

        if (local.Count == 0)
        {
            return row with { Status = Body(ReasonCodes.NoComparableEstimate), Reasons = [Body(ReasonCodes.EstimateNotComparable, ("why", "a national amount, for no locality"))] };
        }

        // What keeps the comparison from being reliable, each said (RCN-02: adjustments Breaking B cannot interpret).
        // With no allowed amount, nothing shows what reduced the payment, unless the line was never to be paid and was not; with amounts that do not add up, neither the
        // allowed amount nor the payment can be relied on: neither is compared.
        var reasons = new List<ReasonBody>();
        ReasonBody? paymentNotCompared = null;
        var allowedCompared = true;
        if (remittance.Allowed is null && !(comparable.All(KnownZero) && IsDenied(remittance)))
        {
            paymentNotCompared = Body(ReasonCodes.AllowedNotReported);
            reasons.Add(paymentNotCompared);
        }

        if (remittance.Charge - remittance.Adjustments.Sum(a => a.Amount) != remittance.Payment)
        {
            var unbalanced = Body(ReasonCodes.LineNotBalanced);
            paymentNotCompared ??= unbalanced;
            allowedCompared = false;
            reasons.Add(unbalanced);
        }

        var changed = new List<string>();
        if (remittance.OriginalCode is not null)
        {
            changed.Add("the code or modifiers");
        }

        if (remittance.OriginalUnits is not null)
        {
            changed.Add("the units");
        }

        if (changed.Count > 0)
        {
            reasons.Add(Body(ReasonCodes.ChangedInAdjudication, ("what", string.Join(" and ", changed))));
        }

        // Medicare reports the units submitted only when it paid a different number, so otherwise the units paid are the
        // units billed (S21 section 40.5.2): either way, other units than the line's mean the two do not agree.
        if ((remittance.OriginalUnits ?? remittance.UnitsPaid) is { } billed
            && decimal.TryParse(line.Fields.Units, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var claimed) && billed != claimed)
        {
            reasons.Add(Body(ReasonCodes.UnitsDiffer, ("billed", UnitCount(billed)), ("claimed", UnitCount(claimed))));
        }

        // What Medicare owes after another insurer is outside the estimates. An allowed amount of nothing then says only
        // that nothing was left to pay, so it is not compared either.
        var anotherPaid = remittance.Adjustments.Concat(claim.Adjustments).Any(IsAnotherInsurers);
        if (anotherPaid)
        {
            var first = Body(ReasonCodes.AnotherInsurerPaidFirst);
            paymentNotCompared ??= first;
            allowedCompared &= remittance.Allowed != 0;
            reasons.Add(first);
        }

        var claimWide = claim.Adjustments.Where(a => a.Amount != 0 && !IsAnotherInsurers(a)).ToList();
        if (claimWide.Count > 0)
        {
            var claimLevel = Body(ReasonCodes.ClaimAdjustmentsNotAllocated, ("codes", Codes(claimWide)));
            paymentNotCompared ??= claimLevel;
            reasons.Add(claimLevel);
        }

        var interpreted = Sum(remittance, "PR", "1") + Sum(remittance, "PR", "2") + remittance.Adjustments.Where(a => a.Reason == "253").Sum(a => a.Amount);
        if (remittance.Allowed is { } allowed && allowed - interpreted != remittance.Payment)
        {
            // The one that alone brings the charge down to the allowed amount is on lines that match too: the message names
            // only what can have reduced the payment further.
            var others = remittance.Adjustments.Where(a => Meaning(a) is null).ToList();
            if ((others.Count > 1 || anotherPaid) && others.Count(a => a.Amount == remittance.Charge - allowed) == 1)
            {
                others.RemoveAll(a => a.Amount == remittance.Charge - allowed);
            }

            // With another insurer's payment, only adjustments that also reduce Medicare's are left to name.
            var insurer = remittance.Adjustments.Where(IsAnotherInsurers).Sum(a => a.Amount);
            if (!anotherPaid || (others.Count > 0 && allowed - interpreted - insurer != remittance.Payment))
            {
                var uninterpreted = Body(ReasonCodes.AdjustmentsNotInterpreted, ("codes", others.Count == 0 ? "none reported" : Codes(others)));
                paymentNotCompared ??= uninterpreted;
                reasons.Add(uninterpreted);
            }
        }

        if (denied)
        {
            // What Medicare changed or adjusted for the whole claim is still worth knowing; the rest says it was denied.
            return row with
            {
                Status = Body(ReasonCodes.Denied),
                Reasons = [.. reasons.Where(r => r.Reason is ReasonCodes.ChangedInAdjudication or ReasonCodes.UnitsDiffer or ReasonCodes.ClaimAdjustmentsNotAllocated or ReasonCodes.AnotherInsurerPaidFirst)],
                Comparisons =
                [
                    .. local.Where(e => !KnownZero(e)).Select(e =>
                        Comparing(e, remittance with { Allowed = 0 }, Body(ReasonCodes.DeniedShareUnknown), allowedCompared: true).Comparison with { ReportedAllowed = Money(remittance.Allowed) }),
                ],
            };
        }

        var compared = local.Select(e => Comparing(e, remittance, paymentNotCompared, allowedCompared)).ToList();
        row = row with { Comparisons = [.. compared.Select(c => c.Comparison)] };
        if (reasons.Count > 0)
        {
            return row with { Reasons = reasons };
        }

        // A nurse practitioner's correct payment is no underpayment of a physician's.
        if (compared.All(c => c.Verdict != 0) && AnotherClinician(line, remittance, row.Comparisons) is { } clinician)
        {
            return row with { Reasons = [clinician] };
        }

        // One verdict for every estimate, or Needs review when the setting or QP status would change it (ADJ-10).
        return compared.Select(c => c.Verdict).Distinct().ToList() switch
        {
            [0] => row with { Status = Body(ReasonCodes.MatchesEstimate) },
            [-1] => row with { Status = Body(ReasonCodes.PotentialUnderpayment) },
            [1] => row with { Status = Body(ReasonCodes.PotentialOverpayment) },
            [_] => row with { Reasons = [Body(ReasonCodes.AmountsDifferBothWays)] },
            // Where the QP status alone decides it, the user can answer for the whole job (ADR 0070).
            _ when compared.GroupBy(c => c.Comparison.QpStatus).All(g => g.Select(c => c.Verdict).Distinct().Count() == 1) => row with { Reasons = [Body(ReasonCodes.BetweenQualifyingRates)] },
            _ => row with { Reasons = [Body(ReasonCodes.BetweenAlternatives)] },
        };
    }

    /// <summary>
    /// One estimate against the remittance: the differences, and a verdict of 0 when both amounts compared are within
    /// <see cref="Tolerance"/>, -1 when the reported ones are lower, 1 when higher, and 2 when they differ both ways. An
    /// amount not compared has no difference.
    /// </summary>
    private static (Comparison Comparison, int Verdict) Comparing(EstimateBody estimate, RemittanceLine remittance, ReasonBody? paymentNotCompared, bool allowedCompared)
    {
        var estimatedAllowed = Value(estimate, "allowed");
        var estimatedPayment = Value(estimate, "medicarePayment");
        var payment = estimate.Amounts.GetValueOrDefault("medicarePayment");
        var notCompared = paymentNotCompared ?? (estimatedPayment is null ? payment?.Reason ?? Body(ReasonCodes.NoComparableEstimate) : null);
        var allowedDifference = allowedCompared ? remittance.Allowed - estimatedAllowed : null;
        var paymentDifference = notCompared is null ? remittance.Payment - estimatedPayment : null;
        var comparison = new Comparison
        {
            PaymentSystem = estimate.PaymentSystem,
            Setting = estimate.Setting,
            QpStatus = estimate.QpStatus,
            EstimatedAllowed = Money(estimatedAllowed),
            ReportedAllowed = Money(remittance.Allowed),
            AllowedDifference = Money(allowedDifference),
            EstimatedPayment = Money(estimatedPayment),
            ReportedPayment = Money(remittance.Payment),
            PaymentDifference = Money(paymentDifference),
            PaymentNotCompared = notCompared,
            Estimate = estimate,
        };
        decimal?[] differences = [allowedDifference, paymentDifference];
        var lower = differences.Any(d => d < -Tolerance);
        var higher = differences.Any(d => d > Tolerance);
        return (comparison, (lower, higher) switch
        {
            (false, false) => 0,
            (true, false) => -1,
            (false, true) => 1,
            _ => 2,
        });
    }

    /// <summary>
    /// Whether the engine established that Medicare pays nothing for the line under a verified payment rule, such as a
    /// packaged service (ENG-09, PS-08): no allowed amount, and a Medicare payment of $0.
    /// </summary>
    private static bool KnownZero(EstimateBody estimate) => Value(estimate, "allowed") is null && Value(estimate, "medicarePayment") == 0;

    /// <summary>An amount's value when it is one amount: not unavailable, and not one per deductible case.</summary>
    private static decimal? Value(EstimateBody estimate, string amount) =>
        estimate.Amounts.GetValueOrDefault(amount) is { Status: "available", Value: { } text }
        && decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>The rows for a remittance claim the claim pass did not cover: one that answers no claim, or no single one, or was not read.</summary>
    private static IEnumerable<ReconciliationResult> Unanswered(StoredRemittance stored, ClaimNumbers numbers, RepeatedNumbers repeated, ReconciliationLease lease)
    {
        if (stored.Skipped is { } skipped)
        {
            yield return new ReconciliationResult
            {
                Kind = "skipped",
                Status = Body(ReasonCodes.Unmatched),
                Reasons = [Body(ReasonCodes.RemittanceClaimSkipped, ("why", $"{skipped.Position}: {skipped.Reason}"))],
                ControlNumber = stored.ControlNumber,
                PublishedAsOf = lease.PublishedAsOf,
            };
            yield break;
        }

        // A claim skipped while reading is checked first: it is never compared, so the claim pass wrote nothing for it.
        // Each remittance claim that answers it says so, however many do.
        // A claim denied as a whole has no lines, so it is one row.
        var number = stored.ControlNumber!;
        IReadOnlyList<RemittanceLine?> lines = [.. stored.Fields!.Lines.Cast<RemittanceLine?>().DefaultIfEmpty()];
        if (numbers.Skipped(number) is { } claim)
        {
            var answers = Body(ReasonCodes.RemittanceAnswersSkippedClaim, ("why", $"{claim.Position}: {claim.Reason}"));
            foreach (var line in lines)
            {
                yield return Remitted(stored, stored.Fields, line, ReasonCodes.Unmatched, answers, lease);
            }

            yield break;
        }

        if (repeated.Answered(stored) is var told && (told == true || (told is null && numbers.Answers(number))))
        {
            yield break;
        }

        var (status, why) = told == false ? (ReasonCodes.Unmatched, Body(ReasonCodes.RemittanceLineUnmatched))
            : numbers.Claims(number) == 0 ? (ReasonCodes.Unmatched, Body(ReasonCodes.RemittanceClaimUnmatched))
            : (ReasonCodes.NeedsReview, ResultWriter.Reason(numbers.Uncertain(number)));
        foreach (var line in lines)
        {
            yield return Remitted(stored, stored.Fields, line, status, why, lease);
        }
    }

    private static ReconciliationResult Alone(InputRow line, string status, ReasonBody why, ReconciliationLease lease) => new()
    {
        Kind = "priced",
        Status = Body(status),
        Reasons = [why],
        ControlNumber = line.ControlNumber,
        Priced = Side(line, lease),
        PublishedAsOf = lease.PublishedAsOf,
    };

    private static ReconciliationResult Remitted(StoredRemittance stored, RemittanceClaim claim, RemittanceLine? line, string status, ReasonBody why, ReconciliationLease lease) => new()
    {
        Kind = "remittance",
        Status = Body(status),
        Reasons = [why],
        ControlNumber = claim.ControlNumber,
        Remittance = Side(stored, claim, line),
        PublishedAsOf = lease.PublishedAsOf,
    };

    private static PricedSide Side(InputRow line, ReconciliationLease lease)
    {
        var side = new PricedSide(line.Claim, line.Line, line.Fields.Code, line.Fields.Modifiers, line.Fields.DateOfService, line.Fields.Charge, line.Fields.Units);
        if (lease.ClaimFiles is not { Length: > 0 } starts)
        {
            return side;
        }

        var before = starts.Count(s => s <= line.Claim);
        return side with { File = before + 1, FileClaim = line.Claim - (before == 0 ? 1 : starts[before - 1]) + 1 };
    }

    private static RemittanceSide Side(StoredRemittance stored, RemittanceClaim claim, RemittanceLine? line)
    {
        var side = new RemittanceSide
        {
            File = stored.File,
            Claim = stored.Claim,
            Paid = claim.Paid,
            ClaimStatus = claim.Status,
            ClaimCharge = Money(claim.Charge),
            ClaimPayment = Money(claim.Payment),
            ClaimPatientResponsibility = Money(claim.PatientResponsibility),
            ClaimAdjustments = [.. claim.Adjustments.Select(Reported)],
            ClaimRemarks = claim.Remarks,
        };
        return line is null ? side : side with
        {
            Line = line.Number,
            Qualifier = line.Qualifier,
            Code = line.Code,
            Modifiers = line.Modifiers,
            OriginalCode = line.OriginalCode,
            OriginalModifiers = line.OriginalModifiers,
            From = line.From,
            Through = line.Through,
            UnitsPaid = Quantity(line.UnitsPaid),
            OriginalUnits = Quantity(line.OriginalUnits),
            Charge = Money(line.Charge),
            Payment = Money(line.Payment),
            Allowed = Money(line.Allowed),
            Adjustments = [.. line.Adjustments.Select(Reported)],
            Remarks = line.Remarks,
        };
    }

    private static ReportedAdjustment Reported(RemittanceAdjustment adjustment) =>
        new(adjustment.Group, adjustment.Reason, ResultWriter.Money(adjustment.Amount), Quantity(adjustment.Quantity), Meaning(adjustment));

    /// <summary>An amount as the API shows every amount: a string with at least two decimal places.</summary>
    internal static string? Money(decimal? value) => value is { } amount ? ResultWriter.Money(amount) : null;

    internal static string? Quantity(decimal? value) => value?.ToString("0.###", CultureInfo.InvariantCulture);

    private static string UnitCount(decimal units) => $"{Quantity(units)} unit{(units == 1 ? string.Empty : "s")}";

    /// <summary>
    /// What an adjustment means, only where a CMS source documents the code (RCN-03): group PR with reason 1 or 2 is the
    /// deductible or coinsurance (S22 requirement 8297.2), reason 253 is sequestration (S23 requirement 8378.1), and group OA
    /// with reason 23 is what another insurer's payment took off Medicare's, not what that insurer paid (S21 section
    /// 40.5.1, S27).
    /// </summary>
    internal static string? Meaning(RemittanceAdjustment adjustment) => (adjustment.Group, adjustment.Reason) switch
    {
        ("PR", "1") => "Deductible",
        ("PR", "2") => "Coinsurance",
        (_, "253") => "Sequestration",
        ("OA", "23") => "Less because another insurer paid first",
        _ => null,
    };

    private static string Codes(IEnumerable<RemittanceAdjustment> adjustments) =>
        string.Join(", ", adjustments.Select(a => $"{a.Group}-{a.Reason}").Distinct(StringComparer.Ordinal));

    private static ReasonBody Body(string code, params (string Name, string Value)[] details) => ResultWriter.Reason(new Reason(code, details));
}
