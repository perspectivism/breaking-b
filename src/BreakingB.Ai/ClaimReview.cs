using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Ai;

/// <summary>
/// The answer to <b>What is wrong with this claim?</b> (AI-01): what Breaking B's own checks found on each line, what to
/// confirm before the claim is sent, and what was not checked. All of it is the engine's, so no model writes it and nothing
/// is sent: a model asked the same told of denials that no line had.
/// </summary>
internal static class ClaimReview
{
    /// <summary>The most sentences said; the estimate shows the rest on each line.</summary>
    public const int MostSentences = 14;

    // An edit that leaves the line paid, but only where something the claim does not show is so.
    private static readonly HashSet<string> ToConfirm = new(StringComparer.Ordinal)
    {
        ReasonCodes.AddOnContractorPrimary,
        ReasonCodes.MueBothSidesUndetermined,
        ReasonCodes.PtpBypassed,
        ReasonCodes.PtpUndetermined,
    };

    // What Breaking B could not look at, and how Medicare pays some services: no fault of the claim, so nothing to fix.
    private static readonly HashSet<string> Notes = new(StringComparer.Ordinal)
    {
        ReasonCodes.AnesthesiaTimeUnconfirmed,
        ReasonCodes.Assumes,
        ReasonCodes.BeforeEdits,
        ReasonCodes.ByReport,
        ReasonCodes.ClaimsNotLinked,
        ReasonCodes.ContractorDependent,
        ReasonCodes.ContractorPriced,
        ReasonCodes.CostBased,
        ReasonCodes.DeductibleNotTheSame,
        ReasonCodes.DependsOnLines,
        ReasonCodes.DeviceOffsetNotApplied,
        ReasonCodes.DiagnosticLinkedRankedLower,
        ReasonCodes.ImagingLinkedUndetermined,
        ReasonCodes.IndividualConsideration,
        ReasonCodes.InsulinLimitShared,
        ReasonCodes.LevelOneRowsFiltered,
        ReasonCodes.LinkedLineUnavailable,
        ReasonCodes.MueNotPublished,
        ReasonCodes.MueTableAssumed,
        ReasonCodes.NearestPriorRelease,
        ReasonCodes.NeedsClaimInformation,
        ReasonCodes.NoSeparatePayment,
        ReasonCodes.NotImplementedInRelease,
        ReasonCodes.NotPublishedByCms,
        ReasonCodes.PaidAtCost,
        ReasonCodes.PreventiveCodesUnconfirmed,
        ReasonCodes.PreventiveSupportUnconfirmed,
        ReasonCodes.PreventiveSupportUnsettled,
        ReasonCodes.PricedByReport,
        ReasonCodes.RequiresClaimHistory,
        ReasonCodes.ReturnLaterDay,
    };

    public static AnswerResponse Answer(PriceResponse result, IReadOnlyList<string> asked)
    {
        var lines = result.Lines.Where(l => asked.Count == 0 || asked.Contains(l.Id, StringComparer.Ordinal)).ToList();
        var (fix, confirm, open) = (new List<(string Line, string Text)>(), new List<(string Line, string Text)>(), new List<(string Line, string Text)>());
        foreach (var line in lines)
        {
            var none = ClaimAmounts.WhyNone(line);
            var lacking = line.Estimates.Select(e => e.Amounts.GetValueOrDefault("allowed")).Where(a => a is { Status: "unavailable" }).Select(a => a!.Reason).OfType<ReasonBody>()
                .Where(_ => none.Count == 0).ToList();
            foreach (var (reason, text) in none.Select(r => (r.Reason, $"It has no price. {r.Text}")).Concat(lacking.Select(r => (r.Reason, $"Part of it has no price. {r.Text}"))))
            {
                (Notes.Contains(reason) ? open : fix).Add((line.Id, text));
            }

            fix.AddRange(LineAnswers.Denied(line).Select(d => (line.Id, d)));

            // What leaves it without a price is said once, above.
            foreach (var item in line.Attention.Concat(line.Estimates.SelectMany(e => e.Attention)).Where(a => !none.Concat(lacking).Any(r => r.Text == a.Text)))
            {
                (Notes.Contains(item.Reason) ? open : fix).Add((line.Id, item.Text));
            }

            confirm.AddRange(line.Estimates.SelectMany(e => e.Checks).SelectMany(c => c.Findings).Where(f => ToConfirm.Contains(f.Reason)).Select(f => (line.Id, f.Text)));
        }

        var said = fix.Select(f => f.Text).ToHashSet(StringComparer.Ordinal);
        confirm.RemoveAll(c => said.Contains(c.Text));
        var only = result.Lines.Count == 1;
        List<string> says =
        [
            .. fix.Count > 0 ? Each(fix, only)
                : [$"Breaking B found nothing to fix{(only || asked.Count == 0 ? "" : $" on {ClaimAmounts.Lines([.. lines.Select(l => l.Id)])}")}{(lines.Exists(l => ClaimAmounts.WhyNone(l).Count > 0) ? "" : lines.Count == 1 ? ": the line has a price and is not denied" : ": every line has a price and none is denied")}."],
            .. confirm.Count > 0 ? Each(confirm, only).Prepend(ToConfirmHeading) : [],
            .. open.Count > 0 ? Each(open, only).Prepend(NotesHeading) : [],
        ];
        if (says.Count > MostSentences)
        {
            says = [.. says.Take(says[MostSentences - 1] is ToConfirmHeading or NotesHeading ? MostSentences - 1 : MostSentences), "The estimate shows the rest on each line."];
        }

        says.Add("Breaking B checks Medicare's prices and coding edits. It cannot see the medical record.");
        return new AnswerResponse
        {
            Label = GeneralAnswers.Label,
            Answer = [.. says.Select(s => new AnswerSentence(s, "notice", []))],
            Citations = [],
            NoSource = false,
            PromptVersion = GeneralAnswers.Version,
        };
    }

    private const string ToConfirmHeading = "Confirm before the claim is sent:";
    private const string NotesHeading = "Good to know:";

    // Each thing found once, with the lines it was found on.
    private static IEnumerable<string> Each(List<(string Line, string Text)> found, bool only) =>
        found.Distinct().GroupBy(f => f.Text, f => f.Line).Select(same => only ? same.Key : $"{ClaimAmounts.Capital(ClaimAmounts.Lines([.. same]))}: {same.Key}");
}
