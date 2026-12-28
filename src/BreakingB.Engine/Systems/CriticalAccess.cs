using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// A critical access hospital that chose the optional payment method, Method II, and bills for its clinicians (Claims
/// Processing Manual, chapter 4, 250.2; PS-01). Medicare pays the hospital 101 percent of its reasonable cost for its own
/// services, which no fee schedule gives, and for the clinicians' 115 percent of what the fee schedule would have it pay.
/// See docs/payment-systems/critical-access.md.
/// </summary>
public static class CriticalAccess
{
    public const string Setting = "criticalAccessHospital";

    // Section 250.2 names the practitioner by modifier; 250.14 has AJ for the three kinds paid 75 percent.
    private static readonly FrozenDictionary<string, (ProviderType Type, string Words)> Practitioners = new Dictionary<string, (ProviderType, string)>
    {
        ["AE"] = (ProviderType.PhysicianAssistant, "registered dietitian or nutrition professional"),
        ["AH"] = (ProviderType.ClinicalPsychologist, "clinical psychologist"),
        ["AJ"] = (ProviderType.ClinicalSocialWorker, "clinical social worker, marriage and family therapist or mental health counselor"),
        ["GF"] = (ProviderType.NursePractitioner, "nurse practitioner, clinical nurse specialist or physician assistant"),
        ["SB"] = (ProviderType.CertifiedNurseMidwife, "certified nurse-midwife"),
    }.ToFrozenDictionary();

    // A physician who does not participate (250.2).
    private const string NonParticipating = "AK";

    // Telehealth, on the claim of the hospital whose clinician gives it from there (chapter 12, 190.6.1).
    private const string Telehealth = "GT";

    internal static bool At(LineContext line) => line.Line.Setting == Setting;

    /// <summary>Whether two lines of a request are one critical access hospital's claim.</summary>
    internal static bool SameClaim(LineRequest a, LineRequest b) => a.Setting == Setting && b.Setting == Setting && a.Ccn == b.Ccn;

    /// <summary>Whether the modifier is one such a hospital bills with, for who provided a service or for telehealth.</summary>
    internal static bool Reads(LineContext line, string modifier) => At(line) && (modifier is NonParticipating or Telehealth || Practitioners.ContainsKey(modifier));

    /// <summary>The practitioner a modifier names, and the modifier; null for none. AE's share is the same as a physician assistant's.</summary>
    internal static (ProviderType Type, string Words, string Modifier)? Practitioner(LineContext line) =>
        At(line) && line.Line.Modifiers.FirstOrDefault(Practitioners.ContainsKey) is { } modifier
            ? (Practitioners[modifier].Type, Practitioners[modifier].Words, modifier) : null;

    /// <summary>Whether modifier AK says the physician does not participate.</summary>
    internal static bool SaysNonParticipating(LineContext line) => At(line) && line.Line.Modifiers.Contains(NonParticipating);

    /// <summary>
    /// Whether the line is telehealth, which Medicare pays the hospital "at 80 percent of the MPFS amount" (chapter 12,
    /// 190.6.1), without the 115 percent.
    /// </summary>
    internal static bool IsTelehealth(LineContext line) => At(line) && line.Line.Modifiers.Contains(Telehealth);

    /// <summary>What raises Medicare's payment, after the deductible and coinsurance; the allowed amount and the patient's share stay as they are.</summary>
    internal static PaymentFactor? Factor(LineContext line, string rule) =>
        At(line) && !IsTelehealth(line) && line.Data.Policy.Find(Policy.CriticalAccessShare, line.Day) is { } share
            ? new PaymentFactor(rule, "Payment to a critical access hospital for its clinician", new TraceValue("Share under the optional method", share.Value, new PolicySource(share), ValueFormat.Percent))
            : null;

    /// <summary>Why a service of the hospital's own has no price.</summary>
    internal static Reason AtCost(string what) => new(ReasonCodes.CostBased, ("what", what));
}
