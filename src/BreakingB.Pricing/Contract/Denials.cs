using System.Globalization;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>Why Medicare denies a line: a modifier that says it does not cover it, or a coding edit (ENG-10).</summary>
public static class Denials
{
    // The web app names the same ones (results/view.ts, denials).
    public static readonly IReadOnlySet<string> Reasons = new HashSet<string>(StringComparer.Ordinal)
    {
        ReasonCodes.AddOnPrimaryDenied,
        ReasonCodes.ModifierDenied,
        ReasonCodes.MueDayDenied,
        ReasonCodes.MueDayDeniedWithClaims,
        ReasonCodes.MueDaysDenied,
        ReasonCodes.MueLineDenied,
        ReasonCodes.PtpDenied,
        ReasonCodes.PtpDeniedSameModifier,
        ReasonCodes.PtpDeniedWithoutModifier,
        ReasonCodes.VisitComplexityAddOnNotPaid,
    };

    /// <summary>What denies all of an estimate; null where nothing does.</summary>
    public static ReasonBody? Of(EstimateBody? estimate) =>
        estimate?.Amounts.GetValueOrDefault("allowed") is { Status: "available", Value: { } allowed } && decimal.Parse(allowed, CultureInfo.InvariantCulture) == 0
            ? estimate.Facts.Defaults.FirstOrDefault(d => Reasons.Contains(d.Reason))
            : null;
}
