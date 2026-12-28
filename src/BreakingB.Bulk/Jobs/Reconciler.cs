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

    public int? Line { get; init; }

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

        (_claims, _skipped, _remittances) = (claims, counts.Skipped, remittances);
        _shortened = _claims.Where(c => c.Key.Length > Kept).GroupBy(c => Shorten(c.Key), StringComparer.Ordinal).ToDictionary(g => g.Key, g => (g.Sum(c => c.Value), g.Count(), g.First().Key), StringComparer.Ordinal);
    }

    /// <summary>How many remittance claims could answer a claim with this number.</summary>
    public int Remittances(string claim) => _remittances.GetValueOrDefault(claim) + (claim.Length > Kept ? _remittances.GetValueOrDefault(Shorten(claim)) : 0);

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
        while (true)
        {
            IReadOnlyList<InputRow> page;
            IReadOnlyDictionary<int, ClaimLinks> links;
            Dictionary<string, StoredRemittance> remittances;
            await using (var connection = await database.OpenConnectionAsync(cancellationToken))
            {
                page = await JobStore.InputsAsync(connection, lease.Job, after, options.ClaimsPerBatch);
                links = page.Count == 0 ? new Dictionary<int, ClaimLinks>() : await JobStore.LinksAsync(connection, lease.Job, after, page[^1].Claim);
                var certain = page.Select(l => l.ControlNumber).OfType<string>().Distinct(StringComparer.Ordinal).Select(numbers.Answer).OfType<string>().ToList();
                // A file finished since the counts were read requeues the reconciliation, so this run publishes nothing;
                // until it stops, a number now held twice is left unmatched rather than stopping the worker.
                remittances = certain.Count == 0 ? [] : (await ReconciliationStore.RemittancesAsync(connection, lease.Job, certain))
                    .Where(r => r.Fields is not null && numbers.Stands(r)).GroupBy(r => r.ControlNumber!, StringComparer.Ordinal).Where(g => g.Count() == 1)
                    .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
            }

            var rows = new List<ReconciliationResult>();
            foreach (var claim in page.GroupBy(r => r.Claim))
            {
                rows.AddRange(await ClaimAsync(lease, [.. claim], levelOneServed, links.GetValueOrDefault(claim.Key), numbers, remittances));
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

            var rows = page.SelectMany(r => Unanswered(r, numbers, lease)).ToList();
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
            Charge = Amount(row.Remittance?.Charge),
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
        Dictionary<string, StoredRemittance> remittances)
    {
        var number = lines[0].ControlNumber;
        if (number is null || numbers.Remittances(number) == 0)
        {
            return [.. lines.Select(l => Alone(l, ReasonCodes.Unmatched, Body(ReasonCodes.PricedClaimUnanswered), lease))];
        }

        if (numbers.Answer(number) is not { } answer || !remittances.TryGetValue(answer, out var stored))
        {
            return [.. lines.Select(l => Alone(l, ReasonCodes.NeedsReview, ResultWriter.Reason(numbers.Uncertain(numbers.Returned(number))), lease))];
        }

        var claim = stored.Fields!;
        var (pairs, uncertainLines, uncertainRemittances) = Match(lines, claim.Lines, claim.Status == RemittanceClaim.Reversal);

        // The deductible and coinsurance the remittance reports for each matched line (S22 requirement 8297.2). A line paid
        // nothing that reports neither, denied or not, does not say that the patient owes nothing.
        var reported = pairs
            .Where(p => !Negative(claim, p.Value) && !IsDenied(p.Value) && (p.Value.Payment != 0 || Sum(p.Value, "PR", "1") != 0 || Sum(p.Value, "PR", "2") != 0))
            .ToDictionary(
                p => p.Key.Line.ToString(CultureInfo.InvariantCulture),
                p => new ReportedShare(Sum(p.Value, "PR", "1"), Sum(p.Value, "PR", "2")),
                StringComparer.Ordinal);
        var priced = (await runner.PriceLinesAsync(lease.AsJobLease(), lines, levelOneServed, links, lease.PublishedAsOf, reported))
            .ToDictionary(r => r.Line);

        var rows = new List<ReconciliationResult>();
        foreach (var line in lines)
        {
            if (pairs.TryGetValue(line, out var remittance))
            {
                var row = Compare(line, priced[line.Line], claim, stored, remittance, lease);
                rows.Add(row with { Comparisons = ClosestFirst(row.Comparisons) });
            }
            else if (uncertainLines.Contains(line))
            {
                rows.Add(Alone(line, ReasonCodes.NeedsReview, Body(ReasonCodes.MatchUncertain, ("what", "remittance line")), lease));
            }
            else
            {
                rows.Add(Alone(line, ReasonCodes.Unmatched, Body(ReasonCodes.PricedLineUnmatched), lease));
            }
        }

        var matched = pairs.Values.ToHashSet();
        foreach (var remittance in claim.Lines.Where(r => !matched.Contains(r)))
        {
            var why = uncertainRemittances.Contains(remittance) ? Body(ReasonCodes.MatchUncertain, ("what", "priced line")) : Body(ReasonCodes.RemittanceLineUnmatched);
            rows.Add(Remitted(stored, claim, remittance, uncertainRemittances.Contains(remittance) ? ReasonCodes.NeedsReview : ReasonCodes.Unmatched, why, lease));
        }

        // Said last, after what decides each row's status, on every row that does not say it already.
        var history = claim.Status == RemittanceClaim.Reversal ? ReasonCodes.PaymentTakenBack : numbers.Corrected(answer) ? ReasonCodes.PaymentCorrected : null;
        return history is null ? rows
            : [.. rows.Select(r => r.Reasons.Any(o => o.Reason == history) ? r : r with { Reasons = [.. r.Reasons, Body(history)] })];
    }

    /// <summary>
    /// Pairs remittance lines with priced lines by the code, modifiers and charge the claim gave, and the date when the
    /// remittance reports one (S21 section 50.4). A pair counts only when neither side could match anything else. A
    /// payment taken back reports the charge as a negative amount (S28).
    /// </summary>
    internal static (Dictionary<InputRow, RemittanceLine> Pairs, HashSet<InputRow> UncertainLines, HashSet<RemittanceLine> UncertainRemittances) Match(
        IReadOnlyList<InputRow> lines, IReadOnlyList<RemittanceLine> remittances, bool takenBack)
    {
        var candidates = remittances.ToDictionary(r => r, r => lines.Where(l => Fits(l, r, takenBack)).ToList());
        var claimedBy = lines.ToDictionary(l => l, l => candidates.Count(c => c.Value.Contains(l)));
        var pairs = new Dictionary<InputRow, RemittanceLine>();
        var uncertainLines = new HashSet<InputRow>();
        var uncertainRemittances = new HashSet<RemittanceLine>();
        foreach (var (remittance, fits) in candidates)
        {
            if (fits is [var only] && claimedBy[only] == 1)
            {
                pairs[only] = remittance;
            }
            else if (fits.Count > 0)
            {
                uncertainRemittances.Add(remittance);
                uncertainLines.UnionWith(fits);
            }
        }

        return (pairs, uncertainLines, uncertainRemittances);
    }

    private static bool Fits(InputRow line, RemittanceLine remittance, bool takenBack)
    {
        var (qualifier, code, modifiers) = remittance.Submitted;
        return qualifier is "HC" or "HP"
            && string.Equals(code, line.Fields.Code, StringComparison.Ordinal)
            && modifiers.SequenceEqual(line.Fields.Modifiers, StringComparer.Ordinal)
            && decimal.TryParse(line.Fields.Charge, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var charge) && charge == (takenBack ? -remittance.Charge : remittance.Charge)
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
    internal static bool IsDenied(RemittanceLine line) =>
        line.Charge > 0 && line.Payment == 0 && line.Adjustments.Sum(a => a.Amount) == line.Charge && !line.Adjustments.Any(IsAnotherInsurers)
        && (line.Allowed == 0
            || (line.Allowed is null && line.Adjustments.All(a => a.Group is "CO" or "PR") && Sum(line, "PR", "1") == 0 && Sum(line, "PR", "2") == 0));

    /// <summary>
    /// Whether an adjustment is what another insurer's payment took off Medicare's (S21 section 40.5.1: reason 23 conveys
    /// the primary payment that affected Medicare's; S27 reports it with group OA).
    /// </summary>
    private static bool IsAnotherInsurers(RemittanceAdjustment adjustment) => adjustment is { Group: "OA", Reason: "23", Amount: not 0 };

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

        if (claim.Status == RemittanceClaim.Reversal)
        {
            return row with { Reasons = [Body(ReasonCodes.PaymentTakenBack)] };
        }

        if (Negative(claim, remittance))
        {
            return row with { Reasons = [Body(ReasonCodes.NegativeAmounts)] };
        }

        // The hospital's estimate answers an 837I line, as the remittance answers the hospital's claim (EDI-02).
        var hospital = line.Fields.Setting == OppsSystem.Setting;
        var estimates = (priced.Requested?.Estimates ?? []).Where(e => !hospital || e.Payee != ResultWriter.Clinician).ToList();
        // A known $0 (ENG-09) has no allowed amount, and its Medicare payment is compared against $0 like any amount. A
        // line Medicare never pays apart was not denied: paid nothing, it matches.
        var comparable = priced.Status != "priced" ? [] : estimates.Where(e => Value(e, "allowed") is not null || KnownZero(e)).ToList();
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

        var local = comparable.Where(e => KnownZero(e) || e.Facts.GeographicBasis != "national").ToList();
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
    private static IEnumerable<ReconciliationResult> Unanswered(StoredRemittance stored, ClaimNumbers numbers, ReconciliationLease lease)
    {
        if (stored.Skipped is { } skipped)
        {
            yield return new ReconciliationResult
            {
                Kind = "skipped",
                Status = Body(ReasonCodes.Unmatched),
                Reasons = [Body(ReasonCodes.RemittanceClaimSkipped, ("why", $"{skipped.Position}: {skipped.Reason}"))],
                PublishedAsOf = lease.PublishedAsOf,
            };
            yield break;
        }

        // A claim skipped while reading is checked first: it is never compared, so the claim pass wrote nothing for it.
        // Each remittance claim that answers it says so, however many do.
        var number = stored.ControlNumber!;
        if (numbers.Skipped(number) is { } claim)
        {
            var answers = Body(ReasonCodes.RemittanceAnswersSkippedClaim, ("why", $"{claim.Position}: {claim.Reason}"));
            foreach (var line in stored.Fields!.Lines)
            {
                yield return Remitted(stored, stored.Fields, line, ReasonCodes.Unmatched, answers, lease);
            }

            yield break;
        }

        if (numbers.Answers(number))
        {
            yield break;
        }

        var (status, why) = numbers.Claims(number) == 0
            ? (ReasonCodes.Unmatched, Body(ReasonCodes.RemittanceClaimUnmatched))
            : (ReasonCodes.NeedsReview, ResultWriter.Reason(numbers.Uncertain(number)));
        foreach (var line in stored.Fields!.Lines)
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

    private static ReconciliationResult Remitted(StoredRemittance stored, RemittanceClaim claim, RemittanceLine line, string status, ReasonBody why, ReconciliationLease lease) => new()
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

    private static RemittanceSide Side(StoredRemittance stored, RemittanceClaim claim, RemittanceLine line) => new()
    {
        File = stored.File,
        Claim = stored.Claim,
        Line = line.Number,
        ClaimStatus = claim.Status,
        ClaimCharge = Money(claim.Charge),
        ClaimPayment = Money(claim.Payment),
        ClaimPatientResponsibility = Money(claim.PatientResponsibility),
        ClaimAdjustments = [.. claim.Adjustments.Select(Reported)],
        ClaimRemarks = claim.Remarks,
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
