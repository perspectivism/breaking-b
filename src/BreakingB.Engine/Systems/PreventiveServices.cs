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
    public static bool? Lists(LineContext line) => Lists(line, line.Line.Code);

    /// <summary>The same, for the code of another line of the claim.</summary>
    public static bool? Lists(LineContext line, string code)
    {
        if (!CodeShape.IsLevelOne(code))
        {
            return LevelTwo.Contains(code);
        }

        var lists = Roles.Select(r => line.Data.PaymentModifiers.TryGetValue(r, out var codes) ? codes : []).ToList();
        return lists.Any(l => l.Contains(code)) ? true : lists.All(l => l.Count > 0) ? false : null;
    }

    /// <summary>
    /// The cost sharing of a line when a colorectal cancer screening became diagnostic or therapeutic; null when none did,
    /// or the line is none of its services. Modifier PT on a service CMS lists extends to every one it lists that was
    /// performed that day and is on the claim (Transmittal 11772; chapter 18, 60.1.1; 42 CFR 410.152(l)(5) and
    /// 410.160(b)(8)).
    /// </summary>
    /// <param name="standard">What applies to the line otherwise.</param>
    /// <param name="surgical">
    /// Whether the line is a surgical procedure. CMS's list has no Level II one, but the rule holds "regardless of the code
    /// that is billed" (chapter 14, 30), so modifier PT on such a line counts for that line.
    /// </param>
    /// <param name="same">Whether another line of the request is on the same provider's claim.</param>
    public static CostShare? Became(LineContext line, CostShare standard, bool surgical, Func<LineRequest, bool> same)
    {
        var listed = Listed(line, line.Line.Code);
        if (line.Line.Modifiers.Contains(BecameDiagnostic))
        {
            return listed == true || (surgical && !CodeShape.IsLevelOne(line.Line.Code)) ? Lower(line, standard)
                : standard with { Deductible = false, Unknown = new Reason(listed is null ? ReasonCodes.PreventiveSupportUnconfirmed : ReasonCodes.PreventiveSupportUnsettled) };
        }

        var (on, unknown) = listed == false ? (false, null) : OnClaim(line, same, code => Listed(line, code));
        if (!on && unknown is null)
        {
            return null;
        }

        unknown ??= listed is null ? new Reason(ReasonCodes.PreventiveSupportUnconfirmed) : null;
        return unknown is null ? Lower(line, standard) : standard with { Unknown = unknown };
    }

    /// <summary>
    /// Whether modifier PT is on a line of the claim for the line's date, held out of pricing or not; or why that is not
    /// known: the only line with it has no date that could be read, or a code whose place on CMS's list is not confirmed.
    /// </summary>
    /// <param name="same">Whether another line of the request is on the claim.</param>
    /// <param name="counts">Whether the modifier counts on a line with the code; null when that is not known.</param>
    public static (bool On, Reason? Unknown) OnClaim(LineContext line, Func<LineRequest, bool> same, Func<string, bool?> counts)
    {
        var day = line.Line.DateOfService;
        var marked = line.Claim.Append(line.Line).Where(o => o.DateOfService == day && o.Modifiers.Contains(BecameDiagnostic) && (o.Id == line.Line.Id || same(o)))
            .Select(o => (o.Id, Dated: true, Counts: counts(o.Code)))
            .Concat(line.HeldOut.Where(o => (o.DateOfService ?? day) == day && o.Modifiers.Contains(BecameDiagnostic)).Select(o => (o.Id, Dated: o.DateOfService is not null, Counts: counts(o.Code))))
            .Where(m => m.Counts != false).ToList();
        return marked.Any(m => m is { Dated: true, Counts: true }) ? (true, null)
            : marked.Where(m => !m.Dated).Select(m => m.Id).ToList() is { Count: > 0 } undated ? (false, Reason.LinkedUnavailable(undated))
            : (false, marked.Count > 0 ? new Reason(ReasonCodes.PreventiveSupportUnconfirmed) : null);
    }

    /// <summary>No deductible, and the year's lower coinsurance.</summary>
    public static CostShare Lower(LineContext line, CostShare standard) =>
        line.Data.Policy.Find("screening-became-diagnostic", line.Day) is { } lower
            ? new CostShare(false, new TraceValue("Coinsurance for a screening that became diagnostic", lower.Value, new PolicySource(lower), ValueFormat.Percent), Label: new Reason(ReasonCodes.PreventiveBecameDiagnostic))
            : standard with { Deductible = false, Unknown = NoData(line, "Coinsurance for a screening that became diagnostic") };

    // Whether the transmittal lists the code: CPT's surgery section, whose codes start with 1 to 6, the sedation G0500, and
    // one anesthesia and one other sedation code, which an Admin confirms; null until then for a code that could be one.
    private static bool? Listed(LineContext line, string code)
    {
        if (code == "G0500" || (CodeShape.IsLevelOne(code) && code[0] is >= '1' and <= '6'))
        {
            return true;
        }

        var support = line.Data.PaymentModifiers.TryGetValue(PaymentModifierRoles.ScreeningSupport, out var codes) ? codes : [];
        return support.Count > 0 ? support.Contains(code) : CodeShape.IsLevelOne(code) && code[0] is '0' or '9' ? null : false;
    }

    /// <summary>The cost sharing of a service a practitioner bills.</summary>
    /// <param name="standard">What applies to a service that is not preventive.</param>
    /// <param name="surgical">Whether the line is a surgical procedure (<see cref="Became"/>).</param>
    public static CostShare CostShare(LineContext line, CostShare standard, bool surgical)
    {
        if (Became(line, standard, surgical, o => PhysicianLines.SamePractitioner(line, line with { Line = o })) is { } became)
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
