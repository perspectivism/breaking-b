namespace BreakingB.Engine;

/// <summary>
/// The payment rules a modifier can trigger (ADR 0021). The code knows each rule; which modifier triggers it comes from
/// CMS's manual and an Admin's confirmation, in <see cref="Snapshot.PaymentModifiers"/>. Keys match the Admin's list.
/// </summary>
internal static class PaymentModifierRoles
{
    public const string AnesthesiaWithoutTime = "anesthesia-without-time";
    public const string AssistantAtSurgery = "assistant-at-surgery";
    public const string Bilateral = "bilateral";
    public const string CoSurgeons = "co-surgeons";
    public const string DistinctService = "distinct-service";
    public const string EditAssociated = "edit-associated";
    public const string MultipleProcedures = "multiple-procedures";
    public const string NoAdjustment = "no-adjustment";
    public const string PostoperativeOnly = "postoperative-only";
    public const string PreoperativeOnly = "preoperative-only";
    public const string PreventiveAorticAneurysm = "preventive-aortic-aneurysm";
    public const string PreventiveBoneMass = "preventive-bone-mass";
    public const string PreventiveBoneStrength = "preventive-bone-strength";
    public const string PreventiveColorectal = "preventive-colorectal";
    public const string PreventiveLungCancer = "preventive-lung-cancer";
    public const string PreventiveMammography = "preventive-mammography";
    public const string PreventiveNutritionTherapy = "preventive-nutrition-therapy";
    public const string PreventiveTobacco = "preventive-tobacco";
    public const string ReducedServices = "reduced-services";
    public const string RepeatByOtherPractitioner = "repeat-by-other-practitioner";
    public const string RepeatBySamePractitioner = "repeat-by-same-practitioner";
    public const string ReturnToOperatingRoom = "return-to-operating-room";
    public const string SameDayVisitCodes = "same-day-visit-codes";
    public const string SameDayVisitModifier = "same-day-visit-modifier";
    public const string ScreeningSupport = "screening-support";
    public const string SeparatePayment = "separate-payment";
    public const string SurgicalCareOnly = "surgical-care-only";
    public const string TeamSurgeons = "team-surgeons";
    public const string TerminatedAfterAnesthesia = "terminated-after-anesthesia";
    public const string TerminatedBeforeAnesthesia = "terminated-before-anesthesia";
    public const string UnusualServices = "unusual-services";
    public const string VisitComplexityCodes = "visit-complexity-codes";
    public const string VisitComplexityServices = "visit-complexity-services";

    /// <summary>The modifier on the line that an Admin confirmed for the role, if any.</summary>
    public static string? On(LineContext line, string role) =>
        line.Data.PaymentModifiers.TryGetValue(role, out var modifiers) ? line.Line.Modifiers.FirstOrDefault(modifiers.Contains) : null;

    /// <summary>Whether an Admin confirmed the modifier for one of the roles.</summary>
    public static bool Listed(Snapshot data, string modifier, params ReadOnlySpan<string> roles)
    {
        foreach (var role in roles)
        {
            if (data.PaymentModifiers.TryGetValue(role, out var modifiers) && modifiers.Contains(modifier))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the line has a modifier an Admin confirmed for the role.</summary>
    public static bool Has(LineContext line, string role) => On(line, role) is not null;

    /// <summary>
    /// The modifiers on the line that trigger a rule whose modifiers an Admin confirmed otherwise than CMS's manual
    /// names them, so the result says so (ADR 0021).
    /// </summary>
    public static IEnumerable<string> ChangedByAdmin(LineContext line) =>
        line.Line.Modifiers.Where(m => line.Data.PaymentModifiersChanged.Any(r => line.Data.PaymentModifiers.TryGetValue(r, out var listed) && listed.Contains(m))).Distinct();

    /// <summary>The roles only the hospital outpatient system reads, from chapter 4 of CMS's claims manual.</summary>
    public static readonly IReadOnlySet<string> HospitalOutpatient = new HashSet<string>(StringComparer.Ordinal)
    {
        RepeatByOtherPractitioner, RepeatBySamePractitioner, TerminatedAfterAnesthesia, TerminatedBeforeAnesthesia,
    };

    /// <summary>
    /// Whether an Admin confirmed the modifier for a role the physician fee schedule reads. That a modifier can bypass a code
    /// pair edit says nothing of what it does to a fee.
    /// </summary>
    public static bool Confirmed(LineContext line, string modifier) =>
        line.Data.PaymentModifiers.Any(p => p.Key != EditAssociated && !HospitalOutpatient.Contains(p.Key) && p.Value.Contains(modifier));
}
