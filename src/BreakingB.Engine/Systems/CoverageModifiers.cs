using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>Who pays the charge of a line Medicare denies.</summary>
internal enum Owes
{
    /// <summary>Nobody: the patient cannot be billed.</summary>
    Nobody,

    /// <summary>The patient owes the whole charge.</summary>
    Patient,

    /// <summary>CMS's instructions do not say.</summary>
    NotSaid,
}

/// <summary>
/// The Level II modifiers that say whether the biller expects Medicare to cover a line, or only who gave the service and how
/// (Claims Processing Manual, chapter 1, 60.4.2 and 60.5; chapter 15, 30.2.4; chapter 20, 100.4, 120 and 120.1). The first
/// kind can deny the line in any payment system; the second changes no amount.
/// </summary>
internal static class CoverageModifiers
{
    private const string NoNotice = "GZ";
    private const string Excluded = "GY";
    private const string NoticeByChoice = "GX";
    private const string Volunteers = "TQ";
    private const string NoOrder = "EY";
    private const string WithNotice = "GA";

    // An upgrade given free of charge: the supplier bills the item Medicare covers with GL, which is paid as usual (chapter
    // 20, 120.1). Home health claims, where GL denies the line (chapter 1, 60.4.2), are not priced here.
    private const string FreeUpgrade = "GL";

    // Identify the clinician, the visit or the reason, or say documentation is on file: the principal physician (AI), a split
    // visit (FS), a resident (GC, GE; chapter 12, 30.6 and 100), a disaster (CR; chapter 38, 10), a hospice patient (GV, GW;
    // chapter 11, 40.1.3), a substitute (Q5, Q6; chapter 1, 30.2.10 and 30.2.11), therapy above the threshold (KX; chapter
    // 5, 10.3), and the covered item beside an upgrade (GK; chapter 20, 120). None has an amount of its own.
    private static readonly FrozenSet<string> Unpriced =
        new[] { "AI", "CR", "FS", WithNotice, "GC", "GE", "GK", "GV", "GW", "KX", "Q5", "Q6" }.ToFrozenSet();

    // Deny a line in every payment system, the one the biller is liable for first.
    private static readonly string[] Everywhere = [NoNotice, Excluded, NoticeByChoice];

    /// <summary>Whether one of the line's modifiers denies it whatever pays for it.</summary>
    public static bool Denies(LineRequest line) => Everywhere.Any(m => Has(line, m));

    // On an ambulance trip GX says where it began and ended, whatever else it means (chapter 15, 30 A).
    private static bool Has(LineRequest line, string modifier) => line.Modifiers.Contains(modifier) && !AmbulanceSystem.IsTrip(line.Code, modifier);

    /// <summary>Whether the modifier is read here: it denies the line, or it changes nothing.</summary>
    public static bool Reads(PaymentSystem system, string modifier) =>
        Unpriced.Contains(modifier) || Everywhere.Contains(modifier)
        || (system is AmbulanceSystem && modifier == Volunteers)
        || (system is EquipmentSystem && modifier is NoOrder or FreeUpgrade);

    /// <summary>Why the line's modifiers deny it, and who owes the charge; null when none does.</summary>
    public static (Reason Reason, Owes Owes)? Denial(PaymentSystem system, LineRequest line) =>
        Has(line, NoNotice)
            ? Denied(NoNotice, "you expect Medicare to find this not medically necessary, and the patient did not sign a notice (ABN)", Owes.Nobody)
        : Has(line, Excluded)
            ? Denied(Excluded, "Medicare does not cover this by law", Owes.Patient)
        : Has(line, NoticeByChoice)
            ? Denied(NoticeByChoice, "you told the patient in writing that Medicare does not cover this", Owes.Patient)
        : system is AmbulanceSystem && line.Modifiers.Contains(Volunteers)
            ? Denied(Volunteers, "a volunteer ambulance gave this transport, which Medicare does not pay for", Owes.Nobody)
        : system is EquipmentSystem && line.Modifiers.Contains(NoOrder)
            ? Denied(NoOrder, "there is no order from a physician or other practitioner for this item", Owes.NotSaid)
        : null;

    /// <summary>What to say of a line expected to be denied for which the patient signed a notice: Medicare decides, so the amount stays.</summary>
    public static Reason? Expected(PaymentSystem system, LineRequest line) =>
        line.Modifiers.Contains(WithNotice) && Denial(system, line) is null ? new Reason(ReasonCodes.DenialExpected, ("modifier", WithNotice)) : null;

    private static (Reason, Owes) Denied(string modifier, string says, Owes owes) => (
        new Reason(ReasonCodes.ModifierDenied, ("modifier", modifier), ("says", says), ("owes", owes switch
        {
            Owes.Nobody => "and the patient cannot be billed for it",
            Owes.Patient => "and the patient owes your charge",
            _ => "and CMS's instructions do not say whether the patient owes your charge",
        })),
        owes);
}
