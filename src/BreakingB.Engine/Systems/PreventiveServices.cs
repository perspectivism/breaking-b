using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// Preventive services with no deductible, copayment or coinsurance (42 CFR 410.152(l) and 410.160(b); ADR 0052). The
/// Level II codes are built in from data/rules/preventive.json. CMS's Level I codes are read from its preventive services
/// pages and a transmittal, and confirmed by an Admin (ADR 0021); until they are, the cost sharing of a Level I code is unknown, since it
/// could be one of them.
/// </summary>
internal static class PreventiveServices
{
    /// <summary>The modifier of a colorectal cancer screening that became diagnostic or therapeutic.</summary>
    public const string BecameDiagnostic = "PT";

    // How the section of CPT that holds sedation starts.
    private const string Sedation = "99";

    /// <summary>The roles that hold CMS's Level I codes: one for each of its pages with a code a practitioner's schedule pays, and one for the transmittal that adds codes no page lists.</summary>
    public static readonly IReadOnlyList<string> Roles =
    [
        PaymentModifierRoles.PreventiveAorticAneurysm, PaymentModifierRoles.PreventiveBoneMass, PaymentModifierRoles.PreventiveBoneStrength,
        PaymentModifierRoles.PreventiveColorectal, PaymentModifierRoles.PreventiveLungCancer, PaymentModifierRoles.PreventiveMammography,
        PaymentModifierRoles.PreventiveNutritionTherapy, PaymentModifierRoles.PreventiveTobacco,
    ];

    private static readonly FrozenSet<string> LevelTwo =
        EmbeddedData.Read<PreventiveFile>("preventive.json").Services.SelectMany(s => s.Codes).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Whether CMS lists the line's code; null when an Admin has not confirmed every list it could be in.</summary>
    public static bool? Lists(LineContext line)
    {
        var code = line.Line.Code;
        if (!CodeShape.IsLevelOne(code))
        {
            return LevelTwo.Contains(code);
        }

        var lists = Roles.Select(r => line.Data.PaymentModifiers.TryGetValue(r, out var codes) ? codes : []).ToList();
        return lists.Any(l => l.Contains(code)) ? true : lists.All(l => l.Count > 0) ? false : null;
    }

    /// <summary>
    /// The cost sharing of a line when a colorectal cancer screening became diagnostic or therapeutic; null when none did,
    /// or the line is none of its services. Modifier PT on any line of the claim extends to every procedure CMS lists that
    /// was performed that day: surgery, the sedation G0500, and one anesthesia and one other sedation service, which are
    /// reported with PT themselves (Transmittal 11772; chapter 18, 60.1.1; 42 CFR 410.152(l)(5) and 410.160(b)(8)).
    /// </summary>
    /// <param name="standard">What applies to the line otherwise.</param>
    /// <param name="supported">Whether the line is a surgical procedure or anesthesia, for which PT on the line itself counts.</param>
    /// <param name="same">Whether another line of the request is on the same provider's claim.</param>
    public static CostShare? Became(LineContext line, CostShare standard, bool supported, Func<LineRequest, bool> same)
    {
        var own = line.Line.Modifiers.Contains(BecameDiagnostic);
        var listed = Performed(line.Line.Code);
        if (!own && !(listed && OnClaim(line, same)))
        {
            return null;
        }

        return listed || supported || line.Line.Code.StartsWith(Sedation, StringComparison.Ordinal) ? Lower(line, standard)
            : standard with { Deductible = false, Unknown = new Reason(ReasonCodes.PreventiveSupportUnsettled) };
    }

    /// <summary>Whether modifier PT is on a line of the claim for the line's date, held out of pricing or not.</summary>
    public static bool OnClaim(LineContext line, Func<LineRequest, bool> same) =>
        line.Line.Modifiers.Contains(BecameDiagnostic)
        || line.Claim.Any(o => o.DateOfService == line.Line.DateOfService && o.Modifiers.Contains(BecameDiagnostic) && same(o))
        || line.HeldOut.Any(o => o.DateOfService == line.Line.DateOfService && o.Modifiers.Contains(BecameDiagnostic));

    /// <summary>No deductible, and the year's lower coinsurance.</summary>
    public static CostShare Lower(LineContext line, CostShare standard) =>
        line.Data.Policy.Find("screening-became-diagnostic", line.Day) is { } lower
            ? new CostShare(false, new TraceValue("Coinsurance for a screening that became diagnostic", lower.Value, new PolicySource(lower), ValueFormat.Percent), Label: new Reason(ReasonCodes.PreventiveBecameDiagnostic))
            : standard with { Deductible = false, Unknown = NoData(line, "Coinsurance for a screening that became diagnostic") };

    // The codes the transmittal lists by range: CPT's surgery section, whose codes start with 1 to 6, and the sedation G0500.
    private static bool Performed(string code) => code == "G0500" || (CodeShape.IsLevelOne(code) && code[0] is >= '1' and <= '6');

    /// <summary>The cost sharing of a service a practitioner bills.</summary>
    /// <param name="standard">What applies to a service that is not preventive.</param>
    /// <param name="supported">Whether the line is a surgical procedure or anesthesia (<see cref="Became"/>).</param>
    public static CostShare CostShare(LineContext line, CostShare standard, bool supported)
    {
        if (Became(line, standard, supported, o => PhysicianLines.SamePractitioner(line, line with { Line = o })) is { } became)
        {
            return became;
        }

        return Lists(line) switch
        {
            false => standard,
            null => standard with { Unknown = new Reason(ReasonCodes.PreventiveCodesUnconfirmed) },
            true => line.Data.Policy.Find("preventive-coinsurance", line.Day) is { } none
                ? new CostShare(false, new TraceValue("Coinsurance for a preventive service", none.Value, new PolicySource(none), ValueFormat.Percent), Label: new Reason(ReasonCodes.PreventiveService))
                : standard with { Unknown = NoData(line, "Preventive services without cost sharing") },
        };
    }

    /// <summary>Reports the check (EXP-08).</summary>
    public static void Check(Draft draft, CostShare share)
    {
        if (share.Unknown is { } unknown)
        {
            draft.Check(CommonRules.PreventiveServices, CheckStatus.Skipped, unknown.Definition.AnotherDate ? new Reason(ReasonCodes.NoDatasetForDateOrSetting) : unknown, AmountKind.MedicarePayment, AmountKind.PatientResponsibility);
        }
        else
        {
            draft.Check(CommonRules.PreventiveServices, CheckStatus.Checked);
        }
    }

    private static Reason NoData(LineContext line, string source) => new(ReasonCodes.NoDataForDate, ("source", source), ("date", Reason.Day(line.Day)));

    private sealed record PreventiveFile(int Version, List<Service> Services);

    private sealed record Service(string Name, List<string> Codes);
}
