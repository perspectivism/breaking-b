using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// The Level II modifiers that change what a hospital is paid for an outpatient service (chapter 4, 20.6.11 to 20.6.18;
/// IOCE specification v27.3, 5.19, 5.24 and 5.25): the off-campus department it was given in, and imaging on older
/// equipment. Each is a share of the national rate, rounded to the cent before any other adjustment, as CMS's OPPS Pricer
/// 2026.2 applies them (PerformApcAdjustments2026).
/// </summary>
internal static class OppsModifiers
{
    internal const string OffCampusShare = "opps-off-campus-share";
    internal const string OlderScannerShare = "opps-older-scanner-share";
    internal const string FilmShare = "opps-film-xray-share";
    internal const string ComputedRadiographyShare = "opps-computed-radiography-share";

    private const string Nonexcepted = "PN";
    private const string Excepted = "PO";
    private const string OlderScanner = "CT";
    private const string Film = "FX";
    private const string ComputedRadiography = "FY";

    // Modifier ER names an off-campus emergency department and changes no payment (20.6.18).
    private static readonly FrozenSet<string> Departments = FrozenSet.Create("ER", Nonexcepted, Excepted);
    private static readonly FrozenSet<string> Equipment = FrozenSet.Create(OlderScanner, Film, ComputedRadiography);

    // Device credits, which hospitals stopped reporting by modifier on January 1, 2014 (20.6.9, 20.6.10).
    private static readonly FrozenSet<string> DeviceCredit = FrozenSet.Create("FB", "FC");

    // What a nonexcepted department is paid under the physician fee schedule, by status indicator (IOCE specification,
    // under 5.24.1): R and U at the OPPS rate, the others at the share, apart from the services the code editor lists. O1, from
    // 2027, is paid as S is (91 FR 70284, sections X.B and X.C).
    private static readonly FrozenSet<string> AtRate = FrozenSet.Create("R", "U");
    private static readonly FrozenSet<string> AtShare = FrozenSet.Create("J1", "J2", "O1", "Q1", "Q2", "Q3", "S", "T", "V");

    private const string ClinicVisit = "G0463";
    private const string ObservationApc = "8011";

    // Emergency department visits and critical care, which CMS does not accept with modifier PN (edit 101): the APCs of the
    // Level I codes, and the Level II visits whose place among them the specification does not say.
    private static readonly FrozenSet<string> EmergencyApcs = FrozenSet.Create("5021", "5022", "5023", "5024", "5025", "5041");
    private static readonly FrozenSet<string> UnsettledVisits = FrozenSet.Create("G0175", "G0379", "G0380", "G0381", "G0382", "G0383", "G0384");

    // Paid at the share in an excepted department too: the clinic visit; drug administration, from 2026 (20.6.11); and
    // imaging without contrast, alone or through a composite APC, from 2027 (91 FR 70284, section X.A).
    private static readonly FrozenSet<string> DrugAdministration = FrozenSet.Create("5691", "5692", "5693", "5694");
    private static readonly DateOnly DrugAdministrationStart = new(2026, 1, 1);
    private static readonly FrozenSet<string> PlainImaging = FrozenSet.Create("5521", "5522", "5523", "5524", "8004", "8005", "8007");
    private static readonly DateOnly PlainImagingStart = new(2027, 1, 1);

    /// <summary>A share of the national rate the line is paid.</summary>
    internal sealed record Cut(string Rule, string Step, string Label, PolicyParameter Share);

    /// <summary>What the modifiers do to the line's rate, or why that is not known.</summary>
    /// <param name="Nonexcepted">
    /// Paid under the physician fee schedule: no reduction for quality reporting, no rural adjustment, no outlier payment,
    /// and a coinsurance of 20 percent without a cap (OPPS Pricer 2026.2).
    /// </param>
    internal sealed record Reading(bool Nonexcepted, IReadOnlyList<Cut> Cuts, Reason? Problem = null)
    {
        public static readonly Reading None = new(false, []);
    }

    /// <summary>Whether the OPPS reads the modifier here.</summary>
    internal static bool Reads(string modifier) => NamesDepartment(modifier) || Equipment.Contains(modifier) || DeviceCredit.Contains(modifier);

    /// <summary>Whether the modifier only names the off-campus department, which changes nothing another fee schedule pays a hospital (20.6.12).</summary>
    internal static bool NamesDepartment(string modifier) => Departments.Contains(modifier);

    /// <summary>Whether a nonexcepted department is paid for the line under the physician fee schedule, whatever its share.</summary>
    internal static bool IsNonexcepted(LineContext line, string indicator) =>
        line.Line.Modifiers.Contains(Nonexcepted) && (AtShare.Contains(indicator) || AtRate.Contains(indicator));

    /// <summary>Why CMS returns the line to the hospital for these modifiers (edits 101 and 102), or cannot use one of them.</summary>
    internal static Reason? Returned(LineContext line, OppsRate? row)
    {
        var modifiers = line.Line.Modifiers;
        if (modifiers.FirstOrDefault(DeviceCredit.Contains) is { } credit)
        {
            return new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {credit}"), ("problem", "hospitals stopped using it on January 1, 2014: remove it, and report the manufacturer's credit on the claim with value code FD"), ("field", "modifiers"));
        }

        foreach (var set in new[] { Departments, Equipment })
        {
            var given = modifiers.Where(set.Contains).Distinct().Order(StringComparer.Ordinal).ToList();
            if (given.Count > 1)
            {
                return new Reason(ReasonCodes.ModifiersConflict, ("modifiers", string.Join(" and ", given)), ("field", "modifiers"));
            }
        }

        if (!modifiers.Contains(Nonexcepted))
        {
            return null;
        }

        return UnsettledVisits.Contains(line.Line.Code)
            ? new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"telling whether CMS accepts modifier {Nonexcepted} on this visit"))
            : CodeShape.IsLevelOne(line.Line.Code) && row?.Apc is { } apc && EmergencyApcs.Contains(apc)
                ? new Reason(ReasonCodes.InputInvalid, ("input", $"Modifier {Nonexcepted}"), ("problem", "CMS does not accept it on an emergency department visit or critical care, and returns the claim (code editor edit 101)"), ("field", "modifiers"))
                : null;
    }

    /// <summary>What the line's modifiers do to a rate with the status indicator and APC.</summary>
    internal static Reading Of(LineContext line, string indicator, string? apc, bool ruralSch)
    {
        var modifiers = line.Line.Modifiers;
        var nonexcepted = IsNonexcepted(line, indicator);
        if (!nonexcepted && !modifiers.Contains(Excepted) && !modifiers.Any(Equipment.Contains) && !CompositeOnOlderScanner(line))
        {
            return Reading.None;
        }

        var cuts = new List<Cut>();
        Reason? problem = null;
        if (nonexcepted)
        {
            var (applies, unknown) = NonexceptedShare(line, indicator);
            problem = unknown ?? (OppsSystem.LivingFactor(line).Factor is null ? null
                : new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"telling whether the cost-of-living adjustment in Alaska and Hawaii applies to a department that bills modifier {Nonexcepted}")));
            if (applies)
            {
                problem ??= Add(OppsSystem.OffCampus, "Rate at a nonexcepted off-campus department", "Share of the OPPS rate paid under the physician fee schedule", OffCampusShare);
            }
        }
        else if (modifiers.Contains(Excepted) && !ruralSch && ExceptedShare(line, apc))
        {
            // The code editor flags every clinic visit line; whether the one payment for a whole observation stay is cut with it, no source says.
            problem = apc == ObservationApc
                ? new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"telling whether modifier {Excepted} on the clinic visit cuts the single payment for observation services (APC {ObservationApc})"))
                : Add(OppsSystem.OffCampus, "Rate at an excepted off-campus department", "Share of the OPPS rate, equivalent to the physician fee schedule", OffCampusShare);
        }

        var (older, unlisted) = CompositeOnOlderScanner(line) ? (true, null) : Listed(line, line.Line, OlderScanner, c => c.CtScan);
        problem ??= unlisted;
        if (older)
        {
            problem ??= Add(OppsSystem.OlderImaging, "Rate for a CT scan on older equipment", "Share paid with modifier CT", OlderScannerShare);
        }

        foreach (var (modifier, step, share) in new[] { (Film, "Rate for an X-ray on film", FilmShare), (ComputedRadiography, "Rate for an X-ray by computed radiography", ComputedRadiographyShare) })
        {
            var (applies, unknown) = Listed(line, line.Line, modifier, c => c.XRay);
            problem ??= unknown;
            if (applies)
            {
                problem ??= Add(OppsSystem.OlderImaging, step, $"Share paid with modifier {modifier}", share);
            }
        }

        return new Reading(nonexcepted, cuts, problem);

        Reason? Add(string rule, string step, string label, string name)
        {
            if (line.Data.Policy.Find(name, line.Day) is not { } share)
            {
                return new Reason(ReasonCodes.NoDataForDate, ("source", label), ("date", Reason.Day(line.Day)));
            }

            cuts.Add(new Cut(rule, step, label, share));
            return null;
        }
    }

    /// <summary>
    /// What the members of a composite APC do to its one payment: a CT scan among them on older equipment lowers it, whichever
    /// line is paid (IOCE specification, 5.19.1). Where their departments or X-ray modifiers differ and that would matter,
    /// no source says which one counts.
    /// </summary>
    internal static (bool OlderScanner, Reason? Problem) Composite(LineContext line, IReadOnlyList<LineRequest> members, string apc)
    {
        var older = false;
        var films = new HashSet<string?>();
        foreach (var member in members)
        {
            var (listed, unknown) = Listed(line, member, OlderScanner, c => c.CtScan);
            older |= listed;
            string? film = null;
            foreach (var modifier in new[] { Film, ComputedRadiography })
            {
                var (applies, unread) = Listed(line, member, modifier, c => c.XRay);
                unknown ??= unread;
                film = applies ? modifier : film;
            }

            if (unknown is not null)
            {
                return (false, unknown);
            }

            films.Add(film);
        }

        var departments = members.Select(m => m.Modifiers.FirstOrDefault(d => d == Nonexcepted || (d == Excepted && PlainImaging.Contains(apc) && line.Day >= PlainImagingStart))).Distinct().Count();
        return films.Count > 1 || departments > 1
            ? (false, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"one payment (composite APC {apc}) for services billed with different modifiers for the off-campus department or the X-ray equipment")))
            : (older, null);
    }

    private static bool CompositeOnOlderScanner(LineContext line) => OppsClaim.Of(line).Outcome(line.Line.Id) is OppsClaim.PaidAs { OlderScanner: true };

    private static bool ExceptedShare(LineContext line, string? apc) =>
        line.Line.Code == ClinicVisit
        || (apc is not null && ((line.Day >= DrugAdministrationStart && DrugAdministration.Contains(apc)) || (line.Day >= PlainImagingStart && PlainImaging.Contains(apc))));

    // IOCE specification, 5.24.1: the clinic visit always takes the share; the services the code editor lists, preventive
    // services, and a procedure on the date of a screening that became one (payment adjustment flag 25) are paid in full.
    private static (bool Applies, Reason? Problem) NonexceptedShare(LineContext line, string indicator)
    {
        if (AtRate.Contains(indicator) || line.Line.Code == ClinicVisit)
        {
            return (!AtRate.Contains(indicator), null);
        }

        var (editor, problem) = Lists(line, line.Line, Nonexcepted);
        if (problem is not null)
        {
            return (false, problem);
        }

        var code = editor!.Code(line.Line.Code, line.Day);
        if (code is { OtherOffCampusApc: true })
        {
            return (false, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"radiation treatment with modifier {Nonexcepted}, which CMS pays through another APC that its files do not name")));
        }

        if (code is { OffCampusInFull: true })
        {
            return (false, null);
        }

        var (screening, unread) = indicator is "J1" or "T" ? OppsSystem.Screening(line) : (false, null);
        return (!screening && unread is null, unread);
    }

    // Whether the modifier is on the line and the code is on the code editor's list for it; on any other code it changes nothing.
    private static (bool Applies, Reason? Problem) Listed(LineContext context, LineRequest line, string modifier, Func<EditorCode, bool> listed)
    {
        if (!line.Modifiers.Contains(modifier))
        {
            return (false, null);
        }

        var (editor, problem) = Lists(context, line, modifier);
        return (editor?.Code(line.Code, context.Day) is { } code && listed(code), problem);
    }

    private static (CodeEditorData? Editor, Reason? Problem) Lists(LineContext context, LineRequest line, string modifier)
    {
        var (editor, problem) = OppsSystem.EditorOf(context with { Line = line });
        return editor is { ReadsModifierLists: false }
            ? (null, new Reason(ReasonCodes.NotImplementedInRelease, ("what", $"modifier {modifier} until CMS's code editor files are read again for its list of codes, which the next check for new files does")))
            : (editor, problem);
    }
}
