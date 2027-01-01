using BreakingB.Bulk.Data;
using BreakingB.Bulk.Reading;

namespace BreakingB.Bulk.Jobs;

/// <summary>The remittance claims that answer one of the job's claims, as the lines of both tell.</summary>
/// <param name="Answers">Where each is: one, several that each answer some of its lines, or none.</param>
/// <param name="Again">The day the answer compared was paid, when an earlier one paid nothing; else null.</param>
internal sealed record RepeatedAnswer(IReadOnlyList<(int File, int Claim)> Answers, DateOnly? Again);

/// <summary>
/// Tells apart claims that share a control number by their lines (RCN-02): a practice can send its patient's account number
/// as the number of every claim, a claim denied and sent again is answered twice, and Medicare can answer one claim in
/// parts. A claim missing here, while its number is shared, stays uncertain.
/// </summary>
internal sealed class RepeatedNumbers
{
    /// <summary>The most claims, and the most remittance claims, with one number that are told apart, a design value.</summary>
    public const int Most = 100;

    /// <summary>The most pairs of lines compared for one number, a design value: past it the claims stay uncertain.</summary>
    public const long MostPairs = 5_000_000;

    private readonly Dictionary<int, RepeatedAnswer> _claims = [];
    private readonly Dictionary<(int File, int Claim), bool> _remittances = [];

    /// <summary>What answers a claim of the job; null when it is not told.</summary>
    public RepeatedAnswer? For(int claim) => _claims.GetValueOrDefault(claim);

    /// <summary>Whether a remittance claim answers a claim, or an earlier answer to it was left out; false when it fits no claim with its number, null when it is not told.</summary>
    public bool? Answered(StoredRemittance remittance) => _remittances.TryGetValue((remittance.File, remittance.Claim), out var answered) ? answered : null;

    /// <summary>Tells apart the claims with one number, when that is certain.</summary>
    /// <param name="claims">The lines of each of the job's claims with the number.</param>
    /// <param name="remittances">Every remittance claim with it, none of them a payment taken back.</param>
    public void Add(IReadOnlyList<IReadOnlyList<InputRow>> claims, IReadOnlyList<StoredRemittance> remittances)
    {
        if (claims.Count > Most || remittances.Count > Most || claims.Sum(c => (long)c.Count) * remittances.Sum(r => (long)Math.Max(1, r.Fields!.Lines.Count)) > MostPairs)
        {
            return;
        }

        var fits = remittances.Select(r => (Remittance: r, Claims: claims.Where(c => Fits(c, r.Fields!, claims.Count == 1)).ToList())).ToList();
        // One that could answer several leaves each of them uncertain, as when a claim was sent twice.
        var uncertain = fits.Where(f => f.Claims.Count > 1).SelectMany(f => f.Claims).Select(c => c[0].Claim).ToHashSet();
        foreach (var (remittance, _) in fits.Where(f => f.Claims.Count == 0))
        {
            _remittances[(remittance.File, remittance.Claim)] = false;
        }

        foreach (var claim in claims.Where(c => !uncertain.Contains(c[0].Claim)))
        {
            var answers = fits.Where(f => f.Claims.Contains(claim)).Select(f => f.Remittance).ToList();
            if (Settle(claim, answers) is not { } settled)
            {
                continue;
            }

            _claims[claim[0].Claim] = settled;
            foreach (var answer in answers)
            {
                _remittances[(answer.File, answer.Claim)] = true;
            }
        }
    }

    /// <summary>Whether every coded line of a remittance claim is one of the claim's; a claim denied as a whole has only its charge to go by.</summary>
    private static bool Fits(IReadOnlyList<InputRow> claim, RemittanceClaim remittance, bool only)
    {
        if (remittance.DeniedWhole)
        {
            return only || claim.Sum(l => Reconciler.ChargeOf(l) ?? 0) == remittance.Charge;
        }

        var coded = remittance.Lines.Where(Reconciler.Coded).ToList();
        return coded.Count > 0 && coded.All(r => claim.Any(l => Reconciler.Fits(l, r, takenBack: false, ordered: false)));
    }

    /// <summary>
    /// What several remittance claims for one claim come to: together, when each answers other lines; or the latest, when
    /// every earlier one paid nothing. Null when neither is so, since one of them could have replaced another.
    /// </summary>
    private static RepeatedAnswer? Settle(IReadOnlyList<InputRow> claim, List<StoredRemittance> answers)
    {
        if (answers.Count <= 1)
        {
            return new RepeatedAnswer([.. answers.Select(Place)], null);
        }

        var coded = answers.SelectMany(a => a.Fields!.Lines).Where(Reconciler.Coded).ToList();
        if (!answers.Any(a => a.Fields!.DeniedWhole)
            && coded.All(r => claim.Count(l => Reconciler.Fits(l, r, takenBack: false, ordered: false)) == 1)
            && claim.All(l => coded.Count(r => Reconciler.Fits(l, r, takenBack: false, ordered: false)) <= 1))
        {
            return new RepeatedAnswer([.. answers.Select(Place)], null);
        }

        var latest = answers.MaxBy(a => a.Fields!.Paid)!;
        return latest.Fields!.Paid is { } paid && answers.All(a => a == latest || (a.Fields!.Paid < paid && a.Fields.Payment == 0 && a.Fields.Lines.All(l => l.Payment == 0)))
            ? new RepeatedAnswer([Place(latest)], paid)
            : null;
    }

    private static (int File, int Claim) Place(StoredRemittance remittance) => (remittance.File, remittance.Claim);
}
