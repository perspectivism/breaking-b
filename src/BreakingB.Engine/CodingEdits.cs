using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace BreakingB.Engine;

/// <summary>
/// The National Correct Coding Initiative (NCCI) edits (ENG-10): procedure-to-procedure (PTP), medically unlikely (MUE)
/// and add-on code edits, over the lines of one request, before any rule across lines. A match is a finding on the
/// check. It denies a line only where CMS documents that effect and every input is there (docs/payment-systems/coding-edits.md).
/// </summary>
internal static class CodingEdits
{
    internal const string Pairs = "common.ptp-edits";
    internal const string Units = "common.mue";
    internal const string AddOns = "common.add-on-edits";

    private const string PairsName = "Procedure-to-procedure edits";
    private const string UnitsName = "Medically unlikely edits";
    private const string AddOnsName = "Add-on code edits";

    /// <summary>What a person calls each family, as "Before edits" names it (RES-04).</summary>
    internal static readonly FrozenDictionary<string, string> Names =
        new Dictionary<string, string> { [AddOns] = AddOnsName, [Pairs] = PairsName, [Units] = UnitsName }.ToFrozenDictionary();

    // The NCCI PTP-associated modifiers that are HCPCS Level II (Medicare NCCI Policy Manual, 2027, chapter I, section
    // E). The others are CPT modifiers, read from CMS's booklet into two lists an Admin confirms (ADR 0021).
    private static readonly FrozenSet<string> Bypass = new[]
    {
        "E1", "E2", "E3", "E4", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "FA", "LC", "LD", "LM", "LT", "RC", "RI", "RT",
        "T1", "T2", "T3", "T4", "T5", "T6", "T7", "T8", "T9", "TA", "XE", "XP", "XS", "XU",
    }.ToFrozenSet();

    // Of those, the ones that bypass an edit from either line, for dates of service from July 1, 2019 (Transmittal 2259).
    internal static readonly FrozenSet<string> BypassFromEither = new[] { "XE", "XP", "XS", "XU" }.ToFrozenSet();
    private static readonly DateOnly EitherFrom = new(2019, 7, 1);

    // From this date of service, an associated modifier on either code bypasses an edit, except an anatomic one that both
    // codes have (Claims Processing Manual, chapter 23, 20.9.1, part 1.A).
    private static readonly DateOnly AnyFromEither = new(2025, 6, 3);

    // A line that is not valid on its date is not on a claim the edits could see.
    private static readonly FrozenSet<string> Invalid = new[]
    {
        ReasonCodes.CodeEnded, ReasonCodes.CodeNotYet, ReasonCodes.CodeUnknown, ReasonCodes.CodeUnknownBefore,
        ReasonCodes.ModifierEnded, ReasonCodes.ModifierNotYet, ReasonCodes.ModifierUnknown, ReasonCodes.ModifierUnknownBefore,
        ReasonCodes.VisitComplexityReplaced,
    }.ToFrozenSet();

    /// <summary>The lines whose code or modifier is not valid, of those refused for a reason: no edit counts them.</summary>
    public static IReadOnlyDictionary<string, Reason> NotValid(IReadOnlyDictionary<string, Reason> refused) =>
        refused.Where(r => Invalid.Contains(r.Value.Code)).ToDictionary();

    /// <summary>Whether a line has no estimate because its code or a modifier is not valid.</summary>
    public static bool IsInvalid(Reason? gap) => gap is not null && Invalid.Contains(gap.Code);

    // What an edit family found for a line.
    private sealed record Outcome(string Rule, string Name, CheckStatus Status, IReadOnlyList<Reason> Reasons, IReadOnlyList<Finding> Findings)
    {
        /// <summary>Whether an edit that could change the amounts was not fully evaluated: the amounts are before edits.</summary>
        public bool Unevaluated { get; init; }

        /// <summary>The finding that denies the line, with the published value that decides it.</summary>
        public (Reason Reason, TraceValue Edit)? Denial { get; init; }
    }

    // A line in one setting, with the other lines its edits see, and what they found.
    private sealed record Tested(EditSetting Setting, LineContext Line, IReadOnlyList<LineContext> SameDay, IReadOnlyList<Draft> Drafts, IReadOnlyList<Outcome> Outcomes);

    // Each line of a claim asks which of them the edits deny, which depends only on the claim, the data and the hospital.
    private static readonly ConditionalWeakTable<IReadOnlyList<LineRequest>, ConditionalWeakTable<Snapshot, ConcurrentDictionary<(DateBasis? Reference, string? Ccn), HospitalDenial>>> HospitalDenials = new();

    /// <param name="Lines">The lines an edit or their own modifier denies.</param>
    /// <param name="ByPair">Those of them that only a code pair edit denies.</param>
    private sealed record HospitalDenial(FrozenSet<string> Lines, FrozenSet<string> ByPair);

    /// <summary>
    /// The lines of a hospital's claim that its edits deny. Packaging and the discount leave them out (IOCE specification,
    /// 5.3, 5.4.1, 5.5 and 5.6.4), so they are known before any line has a rate.
    /// </summary>
    internal static IReadOnlySet<string> DeniedOnHospitalClaim(LineContext line) => DenialsOf(line).Lines;

    /// <summary>
    /// The lines of a hospital's claim that a code pair edit alone denies. A comprehensive procedure among them still
    /// packages the claim, which Medicare then pays nothing for (IOCE edit 47).
    /// </summary>
    internal static IReadOnlySet<string> DeniedByPairOnHospitalClaim(LineContext line) => DenialsOf(line).ByPair;

    private static HospitalDenial DenialsOf(LineContext line) =>
        line.Claim.Count == 0
            ? HospitalDenied(line)
            : HospitalDenials.GetOrCreateValue(line.Claim).GetOrCreateValue(line.Data)
                .GetOrAdd((line.Basis.Provisional ? line.Basis : null, line.Line.Ccn), _ => HospitalDenied(line));

    private static HospitalDenial HospitalDenied(LineContext line)
    {
        const EditSetting setting = EditSetting.OutpatientHospital;
        var claim = OppsSystem.ClaimOf(line).Where(l => !OppsSystem.Invalid(line, l))
            .Select(l => line with { Line = l, Basis = line.Basis.Provisional ? line.Basis : new DateBasis(l.DateOfService, false) }).ToList();
        var tested = claim.ConvertAll(l =>
        {
            var sameDay = claim.Where(o => o != l && o.Line.DateOfService == l.Line.DateOfService).ToList();
            // CMS returns a claim with too many units of a discontinued or bilateral procedure to be corrected, so no unit
            // limit denies that line; what it does to the others is not known until it is.
            var units = UnitOutcome(setting, l, sameDay, line.Data, false, false);
            return new Tested(setting, l, sameDay, [], [PairOutcome(setting, l, sameDay, line.Data), OppsSystem.ReturnedForUnits(l) is null ? units : units with { Denial = null }]);
        });
        return new(
            Denied(tested, line.Data).Select(d => d.Line).ToFrozenSet(),
            tested.Where(t => t.Outcomes[0].Denial is not null && t.Outcomes[1].Denial is null && !CoverageModifiers.Denies(t.Line.Line)).Select(t => t.Line.Line.Id).ToFrozenSet());
    }

    // The lines an edit denies, by setting. An add-on code can be another's primary code, so a denial can lead to the next;
    // each round denies at least one more line.
    private static HashSet<(EditSetting Setting, string Line)> Denied(IReadOnlyList<Tested> lines, Snapshot data)
    {
        var denied = lines.Where(p => p.Outcomes.Any(o => o.Denial is not null) || CoverageModifiers.Denies(p.Line.Line)).Select(p => (p.Setting, p.Line.Line.Id)).ToHashSet();
        var candidates = denied.Count == 0 ? [] : lines.Where(p => p.Setting != EditSetting.Supplier).ToList();
        while (candidates.RemoveAll(p => AddOnOutcome(p.Line, p.SameDay, data, id => denied.Contains((p.Setting, id))).Denial is not null && denied.Add((p.Setting, p.Line.Line.Id))) > 0)
        {
        }

        return denied;
    }

    // NCCI edits apply to one provider's services: an assistant's lines, or another practitioner type's, are another
    // provider's, as they are for the reductions across lines. A hospital's are those of one claim. A critical access
    // hospital's claim has the services of each clinician it bills for, who are providers of their own.
    private static bool SameProvider(EditSetting setting, LineContext a, LineContext b) => setting switch
    {
        EditSetting.AmbulatorySurgicalCenter => AscSystem.SameCenter(a, b),
        EditSetting.OutpatientHospital => OppsSystem.SameClaim(a.Line, b.Line) || (CriticalAccess.SameClaim(a.Line, b.Line) && PhysicianLines.SamePractitioner(a, b)),
        _ => PhysicianLines.SamePractitioner(a, b),
    };

    // At an ambulatory surgical center a laboratory test, equipment or an ambulance trip is a supplier's of its own, not the
    // clinician's (PS-04). Null for a line without an estimate, which may be anyone's.
    private static bool? Suppliers(List<Draft> drafts) => drafts.Count == 0 ? null : drafts.All(d => d.System.PayeeOf(d.Line) == Payee.Supplier);

    private static Dataset<PairEdits> PairsOf(EditSetting setting, Snapshot data) => setting == EditSetting.OutpatientHospital ? data.HospitalPairs : data.PractitionerPairs;

    private static Dataset<UnitLimits> LimitsOf(EditSetting setting, Snapshot data) => setting switch
    {
        EditSetting.OutpatientHospital => data.HospitalUnitLimits,
        EditSetting.Supplier => data.SupplierUnitLimits,
        _ => data.PractitionerUnitLimits,
    };

    /// <summary>Evaluates the edits for every line with an estimate, and denies what CMS denies.</summary>
    /// <param name="request">Its linked lines of other claims, for the date of service MUE (EDI-14).</param>
    public static void Apply(IReadOnlyList<EvaluatedLine> lines, Snapshot data, PricingRequest request)
    {
        // A line without an estimate is on the claim too; its setting is unknown, so every setting's edits see it. Another line
        // is seen as entered, not as the part of it one side bills.
        var billed = lines
            .Where(l => l.Gap is null || !Invalid.Contains(l.Gap.Code))
            .Select(l => (AtCost: AtCost(l), Supplier: Suppliers(l.Drafts), Context: (l.Drafts.FirstOrDefault()?.Line ?? new LineContext(l.Request, l.Basis, data)) with { Line = l.Request, ForHospital = false, Component = ServiceComponent.AsEntered }, Settings: l.Drafts.Select(d => d.System.EditSettingOf(d.Line)).OfType<EditSetting>().ToHashSet()))
            .ToList();
        // Whether an add-on code's primary code is paid is known only once every line's own edits are.
        var pending = new List<Tested>();
        foreach (var line in lines.Where(l => l.Gap is null))
        {
            foreach (var setting in line.Drafts.Select(d => d.System.EditSettingOf(d.Line)).OfType<EditSetting>().Distinct())
            {
                var drafts = line.Drafts.Where(d => d.System.EditSettingOf(d.Line) == setting).ToList();
                var context = drafts[0].Line;
                // Every line on a hospital's claim is the hospital's, whichever fee schedule pays for it. What a critical
                // access hospital is paid its cost for is its own service, beside its clinician's with the same code, such
                // as a visit or the two parts of a test, so each is seen with its own kind.
                var atCost = AtCost(line);
                var supplier = Suppliers(drafts);
                var sameDay = billed
                    .Where(b => b.Context.Line.Id != context.Line.Id && b.Context.Line.DateOfService == context.Line.DateOfService
                        && (b.Settings.Count == 0 || b.Settings.Contains(setting) || setting == EditSetting.OutpatientHospital))
                    .Where(b => b.AtCost == atCost && (atCost ? CriticalAccess.SameClaim(b.Context.Line, context.Line) : SameProvider(setting, b.Context, context)))
                    .Where(b => setting == EditSetting.OutpatientHospital || b.Supplier is null || b.Supplier == supplier)
                    .Select(b => b.Context)
                    .ToList();
                var minutes = drafts[0].System.CountsMinutes && context.Line.CountsMinutes != false;
                // CMS publishes PTP and add-on code edits for practitioners, whose tables ASC claims use too, and outpatient
                // hospitals; DME MACs use only their MUEs, so for a supplier's line those families do not apply and are not
                // listed (EXP-08).
                Outcome[] outcomes = setting != EditSetting.Supplier
                    ? [PairOutcome(setting, context, sameDay, data), UnitOutcome(setting, context, sameDay, data, request.Unlinked, minutes)]
                    : [UnitOutcome(setting, context, sameDay, data, request.Unlinked, minutes)];
                if (drafts[0].System.OtherEditSetting(context) is { } other && other != setting)
                {
                    var units = Array.FindIndex(outcomes, o => o.Rule == Units);
                    outcomes[units] = Assumed(outcomes[units], UnitOutcome(other, context, sameDay, data, request.Unlinked, minutes));
                }

                pending.Add(new Tested(setting, context, sameDay, drafts, outcomes));
            }
        }

        var denied = Denied(pending, data);
        foreach (var (setting, line, sameDay, drafts, outcomes) in pending)
        {
            IEnumerable<Outcome> all = setting == EditSetting.Supplier ? outcomes : [.. outcomes, AddOnOutcome(line, sameDay, data, id => denied.Contains((setting, id)))];
            foreach (var (outcome, draft) in all.SelectMany(o => drafts.Select(d => (o, d))))
            {
                Record(draft, outcome);
            }
        }
    }

    private static bool AtCost(EvaluatedLine line) => line.Request.Setting == CriticalAccess.Setting
        && (line.Gap?.Code == ReasonCodes.CostBased || (line.Drafts.Count > 0 && line.Drafts.All(d => d.FeeGap?.Code == ReasonCodes.CostBased)));

    // Where the line's contractor is not known and the other setting's MUE would decide its units otherwise, the check
    // says which table it took.
    private static Outcome Assumed(Outcome taken, Outcome other) =>
        taken.Unevaluated || other.Unevaluated || (taken.Denial is null) == (other.Denial is null) ? taken
        : taken with
        {
            Status = taken.Status == CheckStatus.Checked ? CheckStatus.PartiallyChecked : taken.Status,
            Reasons = [.. taken.Reasons, new Reason(ReasonCodes.MueTableAssumed, ("outcome", other.Denial is null ? "allow" : "deny"))],
        };

    private static void Record(Draft draft, Outcome outcome)
    {
        // How to bill for the units is no help on a line Medicare pays nothing for.
        IReadOnlyList<Finding> findings = draft.PaysNothing is null ? outcome.Findings : [.. outcome.Findings.Where(f => f.Reason.Code != ReasonCodes.MueDaysNeeded)];
        // Nor can an edit that could not be evaluated change what one of its own modifiers already denies.
        var open = outcome.Unevaluated && draft.Owes is null;
        draft.Check(new CheckResult(outcome.Rule, outcome.Status, outcome.Reasons, open ? Draft.AfterFee : []) { Findings = findings });
        if (open)
        {
            draft.BeforeEdits.Add(outcome.Name);
        }

        if (outcome.Denial is { } denial && draft.Fee is not null && draft.PaysNothing is null && draft.Denied is null)
        {
            draft.Deny(outcome.Rule, denial.Reason, denial.Edit);
        }
    }

    // The modifier that bypasses an edit whose indicator allows one, if either line has one. Only an anatomic one, all of
    // them Level II, does not when both lines have it.
    private static string? Bypassing(LineRequest two, LineRequest one, Snapshot data)
    {
        return two.Modifiers.FirstOrDefault(Counts) ?? one.Modifiers.FirstOrDefault(m => Counts(m) && two.DateOfService >= (Separate(m) ? EitherFrom : AnyFromEither));

        bool Separate(string m) => BypassFromEither.Contains(m) || PaymentModifierRoles.Listed(data, m, PaymentModifierRoles.DistinctService);

        bool Counts(string m) => Associated(data, m) && (!Bypass.Contains(m) || Separate(m) || !(one.Modifiers.Contains(m) && two.Modifiers.Contains(m)));
    }

    private static bool Associated(Snapshot data, string modifier) =>
        Bypass.Contains(modifier) || PaymentModifierRoles.Listed(data, modifier, PaymentModifierRoles.DistinctService, PaymentModifierRoles.EditAssociated);

    // Whether what the modifier does to an edit is not known: a CPT one until an Admin confirmed both lists, or, before the
    // manual settled it, an associated one on the column one line or an anatomic one on both.
    private static bool Unsettled(Snapshot data, string modifier, DateOnly day)
    {
        return Associated(data, modifier) ? day < AnyFromEither
            : CodeShape.IsLevelOneModifier(modifier) && !(Confirmed(PaymentModifierRoles.DistinctService) && Confirmed(PaymentModifierRoles.EditAssociated));

        bool Confirmed(string role) => data.PaymentModifiers.TryGetValue(role, out var listed) && listed.Count > 0;
    }

    // The edits are for services of one provider. A pair of an operation and its anesthesia denies anesthesia the operating
    // physician gave (NCCI Policy Manual, chapter II, sections A and E.1), which an anesthesia payment modifier rules out:
    // that line is another person's. The other way around, a service in column two of anesthesia, such as a visit or an
    // intubation, is included in it when the same person gave both. Entered with an operation it may as well be the
    // surgeon's, whose own edits it is checked against, so it is denied only without one.
    private static bool AnotherGaveAnesthesia(LineContext line, LineContext other, IReadOnlyList<LineContext> others, IReadOnlyList<Served<PairEdits>> parts)
    {
        if (AnesthesiaSystem.ByAnesthetist(line.Line) == AnesthesiaSystem.ByAnesthetist(other.Line))
        {
            return false;
        }

        return AnesthesiaSystem.ByAnesthetist(line.Line)
            || others.Any(o => !AnesthesiaSystem.ByAnesthetist(o.Line)
                && (Find(parts, o.Line.Code, other.Line.Code, line.Day) is { Edit.Modifier: not '9' }
                    || (PhysicianSystem.RateOf(o)?.GlobalDays is "000" or "010" or "090" && Find(parts, other.Line.Code, o.Line.Code, line.Day) is null)));
    }

    private static Outcome PairOutcome(EditSetting setting, LineContext line, IReadOnlyList<LineContext> others, Snapshot data)
    {
        const string name = PairsName;
        var dataset = PairsOf(setting, data);
        var parts = dataset.AllOn(line.Day);
        if (parts.Count == 0)
        {
            return new Outcome(Pairs, name, CheckStatus.Skipped, [Missing(data, dataset.Id)], []) { Unevaluated = true };
        }

        var findings = new List<Finding>();
        (Reason, TraceValue)? denial = null;
        string? unsettled = null;
        foreach (var other in others)
        {
            // This line in column two may be denied. In column one, the other line is the one CMS denies, and its own
            // check reports that.
            // A modifier indicator of 9 marks a pair deleted on its effective date, never in effect (NCCI Policy Manual,
            // chapter I, section E).
            if (Find(parts, other.Line.Code, line.Line.Code, line.Day) is not { } found || found.Edit.Modifier == '9')
            {
                continue;
            }

            var (release, edit) = found;
            if (AnotherGaveAnesthesia(line, other, others, parts))
            {
                continue;
            }

            var source = dataset.Source(release, edit.Row, "column_two", line.Day) with
            {
                // A corrected or re-read file has the name of the one before it.
                Method = edit.FirstListedIn is not { } first ? null
                    : first == release.Name ? "The row is from an earlier copy of this file, the first one loaded with this pair. The current copy lists it unchanged."
                    : $"The row is from {first}, the first file loaded with this pair. This release lists it unchanged.",
            };
            (string, string)[] details = [("one", edit.ColumnOne), ("oneLine", other.Line.Id), ("two", edit.ColumnTwo), ("release", release.Name)];
            Reason reason;
            if (edit.Modifier == '0')
            {
                reason = new Reason(ReasonCodes.PtpDenied, details);
                denial ??= (reason, new TraceValue("Procedure-to-procedure edit", 0, source, ValueFormat.Number));
            }
            else if (Bypassing(line.Line, other.Line, data) is { } modifier)
            {
                reason = new Reason(ReasonCodes.PtpBypassed, [.. details, ("modifier", modifier)]);
            }
            else if (line.Line.Modifiers.Concat(other.Line.Modifiers).FirstOrDefault(m => Unsettled(data, m, line.Line.DateOfService)) is { } open)
            {
                reason = new Reason(ReasonCodes.PtpUndetermined, [.. details, ("modifier", open)]);
                unsettled ??= open;
            }
            else if (line.Line.Modifiers.FirstOrDefault(Bypass.Contains) is { } shared)
            {
                reason = new Reason(ReasonCodes.PtpDeniedSameModifier, [.. details, ("modifier", shared)]);
                denial ??= (reason, new TraceValue("Procedure-to-procedure edit", 1, source, ValueFormat.Number));
            }
            else
            {
                reason = new Reason(ReasonCodes.PtpDeniedWithoutModifier, details);
                denial ??= (reason, new TraceValue("Procedure-to-procedure edit", 1, source, ValueFormat.Number));
            }

            findings.Add(new Finding(reason, [line.Line.Id, other.Line.Id], source));
        }

        var gaps = new List<Reason>();
        var filtered = parts.Any(p => p.Data.Filtered) && others.Append(line).Any(l => CodeShape.IsLevelOne(l.Line.Code));
        if (filtered)
        {
            gaps.Add(new Reason(ReasonCodes.LevelOneRowsFiltered));
        }

        if (unsettled is not null)
        {
            gaps.Add(new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", unsettled)));
        }

        if (line.Basis.Provisional)
        {
            gaps.Add(new Reason(ReasonCodes.NearestPriorRelease));
        }

        return new Outcome(Pairs, name, gaps.Count > 0 ? CheckStatus.PartiallyChecked : CheckStatus.Checked, gaps, findings.Count > 0 ? findings : [None(line)])
        {
            Unevaluated = (filtered || unsettled is not null) && denial is null,
            Denial = denial,
        };
    }

    private static (Served<PairEdits> Release, PairEdit Edit)? Find(IReadOnlyList<Served<PairEdits>> parts, string one, string two, DateOnly day)
    {
        foreach (var part in parts)
        {
            if (part.Data.Find(one, two, day) is { } edit)
            {
                return (part, edit);
            }
        }

        return null;
    }

    private static Outcome UnitOutcome(EditSetting setting, LineContext line, IReadOnlyList<LineContext> others, Snapshot data, bool unlinked, bool countsMinutes)
    {
        const string name = UnitsName;
        var dataset = LimitsOf(setting, data);
        if (dataset.On(line.Day) is not { } release)
        {
            return new Outcome(Units, name, CheckStatus.Skipped, [Missing(data, dataset.Id)], []) { Unevaluated = true };
        }

        Reason[] prior = line.Basis.Provisional ? [new Reason(ReasonCodes.NearestPriorRelease)] : [];
        var status = prior.Length > 0 ? CheckStatus.PartiallyChecked : CheckStatus.Checked;
        if (release.Data.Find(line.Line.Code) is not { } limit)
        {
            // CMS keeps some MUEs confidential (EXP-08); without the Level I rows, a Level I code's is not loaded.
            return release.Data.Filtered && CodeShape.IsLevelOne(line.Line.Code)
                ? new Outcome(Units, name, CheckStatus.PartiallyChecked, [new Reason(ReasonCodes.LevelOneRowsFiltered), .. prior], []) { Unevaluated = true }
                : new Outcome(Units, name, CheckStatus.PartiallyChecked, [new Reason(ReasonCodes.NotPublishedByCms), new Reason(ReasonCodes.MueNotPublished), .. prior], []);
        }

        if (countsMinutes)
        {
            // A published limit is on units of service, which an anesthesia line's minutes are not.
            return new Outcome(Units, name, CheckStatus.Skipped, [new Reason(ReasonCodes.NotImplementedInRelease, ("what", "comparing anesthesia minutes with a limit on units")), .. prior], []) { Unevaluated = true };
        }

        var source = dataset.Source(release, limit.Row, "units", line.Day);
        var edit = new TraceValue("Medically unlikely edit", limit.Units, source, ValueFormat.Number);
        (string, string)[] details = [("code", line.Line.Code), ("limit", Number(limit.Units)), ("release", release.Name)];

        // The limits of surgical procedures assume one unit with the bilateral modifier for both sides, which an ASC does
        // not report: it bills each side as a unit (NCCI Policy Manual, chapter III; Claims Processing Manual, chapter 14,
        // 40.5). Up to twice the limit may be the two sides, and CMS does not say how the edit then counts them.
        Outcome? BothSides(decimal units, IReadOnlyList<LineContext> counted) =>
            setting == EditSetting.AmbulatorySurgicalCenter && units > limit.Units && units <= 2 * limit.Units && AscSystem.RateOf(line) is { Surgical: true }
                ? new Outcome(Units, name, CheckStatus.PartiallyChecked, [new Reason(ReasonCodes.ContractorDependent), .. prior], [new Finding(new Reason(ReasonCodes.MueBothSidesUndetermined, [.. details, ("units", Number(units))]), [.. counted.Select(l => l.Line.Id)], source)]) { Unevaluated = true }
                : null;
        // A line for a range of dates: its units are divided by the days it covers, to the nearest whole number, and then
        // compared (NCCI Policy Manual, chapter I, section V). A DME MAC takes nutrition, test strips and lancets only with
        // such a range, so above the limit without one the claim lacks it, and nothing is denied. A limit of none is one for
        // any number of days.
        var spans = limit.Units > 0 && setting == EditSetting.Supplier && EquipmentSystem.CoversDays(line.Line.Code);
        Outcome Denies(Reason finding, IReadOnlyList<LineContext> counted) =>
            new(Units, name, status, prior, [new Finding(finding, [.. counted.Select(l => l.Line.Id)], source)]) { Denial = (finding, edit) };
        static (string, string)[] Over(decimal units) => [("units", Number(units)), ("counted", units == 1 ? "1 unit" : $"{Number(units)} units"), ("are", units == 1 ? "is" : "are")];
        Reason OverDays() => new(ReasonCodes.MueDaysDenied, [.. details, .. Over(line.Units), ("days", line.Line.Days is 1 or null ? "1 day" : string.Create(CultureInfo.InvariantCulture, $"{line.Line.Days} days"))]);
        Outcome? LacksRange(decimal units, IReadOnlyList<LineContext> counted) =>
            spans && counted.Any(l => l.Line.Days is null)
                ? new Outcome(
                    Units,
                    name,
                    CheckStatus.PartiallyChecked,
                    [new Reason(ReasonCodes.NeedsClaimInformation, ("what", "the days the claim line covers")), .. prior],
                    [new Finding(new Reason(ReasonCodes.MueDaysNeeded, [.. details, ("units", Number(units)), ("days", Number(decimal.Ceiling(units / limit.Units)))]), [.. counted.Select(l => l.Line.Id)], source)])
                : null;
        if (!limit.PerDay)
        {
            if (PerDay(line.Units, line.Line.Days) <= limit.Units)
            {
                return new Outcome(Units, name, status, prior, [None(line)]);
            }

            if (LacksRange(line.Units, [line]) is { } lacks)
            {
                return lacks;
            }

            if (BothSides(line.Units, [line]) is { } sides)
            {
                return sides;
            }

            return Denies(spans || line.Line.Days > 1 ? OverDays() : new Reason(ReasonCodes.MueLineDenied, [.. details, .. Over(line.Units)]), [line]);
        }

        // Per date of service: the units of every line with the code that day, from this request and, in an uploaded
        // file, from earlier claims for the same patient and billing provider (EDI-14). Claims Breaking B cannot see may
        // add more.
        var same = others.Where(o => o.Line.Code == line.Line.Code).Prepend(line).ToList();
        // An earlier claim's line is the same provider's as this one unless it marks an assistant at surgery.
        var linked = line.Linked
            .Where(l => l.Code == line.Line.Code && l.DateOfService == line.Line.DateOfService)
            .Where(l => (setting == EditSetting.OutpatientHospital && !CriticalAccess.At(line)) || PhysicianLines.SamePractitioner(line, line with { Line = line.Line with { Modifiers = l.Modifiers } }))
            .ToList();
        var own = same.Sum(l => PerDay(l.Units, l.Line.Days));
        var total = own + linked.Sum(l => PerDay(l.Units, l.Days));
        (string, string)[] Day(decimal units) => [.. details, .. Over(units), ("lines", Reason.Lines(same.Select(l => l.Line.Id))), ("date", Reason.Day(line.Line.DateOfService))];
        var day = Day(total);
        Reason[] unseen = [new Reason(ReasonCodes.RequiresClaimHistory), .. unlinked ? [new Reason(ReasonCodes.ClaimsNotLinked)] : Array.Empty<Reason>(), .. prior];
        if (BothSides(own, same) is { } both)
        {
            return both;
        }

        if (own > limit.Units)
        {
            // Above the limit on this claim alone, whatever other claims add.
            return LacksRange(own, same) ?? Denies(same.Count == 1 && (spans || line.Line.Days > 1) ? OverDays() : new Reason(ReasonCodes.MueDayDenied, Day(own)), same);
        }

        if (total > limit.Units && setting is EditSetting.OutpatientHospital or EditSetting.Supplier)
        {
            // The units of the code on the current claim are denied (S2's questions and answers, MUE question 4). A hospital's
            // or a DME supplier's claims name no rendering provider, so the billing provider is the one the edit is for.
            return Denies(new Reason(ReasonCodes.MueDayDeniedWithClaims, [.. day, ("linked", Lines(linked))]), same);
        }

        if (total > limit.Units)
        {
            // A group's billing provider bills for several clinicians, and the file's rendering provider is not read,
            // so whether the edit applies is not known: the amounts are before edits.
            var finding = new Reason(ReasonCodes.MueDayLinkedUndetermined, [.. day, ("linked", Lines(linked))]);
            return new Outcome(Units, name, CheckStatus.PartiallyChecked, unseen, [new Finding(finding, [.. same.Select(l => l.Line.Id)], source)]) { Unevaluated = true };
        }

        return linked.Count == 0
            ? new Outcome(Units, name, CheckStatus.PartiallyChecked, unseen, [None(line)])
            : new Outcome(Units, name, CheckStatus.PartiallyChecked, unseen, [new Finding(new Reason(ReasonCodes.MueDayLinked, [.. day, ("linked", Lines(linked))]), [.. same.Select(l => l.Line.Id)], source)]);
    }

    // The units an edit compares.
    private static decimal PerDay(decimal units, int? days) => days > 1 ? decimal.Round(units / days.Value, MidpointRounding.AwayFromZero) : units;

    /// <summary>Other claims' lines, by claim and line number, such as "claim 1 line 2".</summary>
    private static string Lines(IEnumerable<LinkedLine> lines) =>
        string.Join(", ", lines.Select(l => string.Create(CultureInfo.InvariantCulture, $"claim {l.Claim} line {l.Line}")));

    private static Outcome AddOnOutcome(LineContext line, IReadOnlyList<LineContext> others, Snapshot data, Func<string, bool> isDenied)
    {
        const string name = AddOnsName;
        var dataset = data.AddOnEdits;
        if (dataset.On(line.Day) is not { } release)
        {
            // Informational: no dollar effect is applied, so the amounts are not before edits (ENG-11).
            return new Outcome(AddOns, name, CheckStatus.Skipped, [Missing(data, dataset.Id)], []);
        }

        var gaps = new List<Reason>();
        if (release.Data.Filtered)
        {
            gaps.Add(new Reason(ReasonCodes.LevelOneRowsFiltered));
        }

        if (line.Basis.Provisional)
        {
            gaps.Add(new Reason(ReasonCodes.NearestPriorRelease));
        }

        var status = gaps.Count > 0 ? CheckStatus.PartiallyChecked : CheckStatus.Checked;
        var edits = release.Data.On(line.Line.Code, line.Day);
        if (edits.Count == 0)
        {
            return new Outcome(AddOns, name, status, gaps, [None(line)]);
        }

        // A primary code on the same day; CMS notes rare cases on another day, which one request date cannot show.
        var pairs = edits.SelectMany(e => others.Where(o => o.Line.Code == e.Primary).Select(o => (Edit: e, With: o))).ToList();
        if (pairs.Exists(p => !isDenied(p.With.Line.Id)))
        {
            var (paired, with) = pairs.Find(p => !isDenied(p.With.Line.Id));
            switch (VisitComplexityRule.AddOnPaid(line, [.. pairs.Where(p => !isDenied(p.With.Line.Id)).Select(p => p.With)]))
            {
                case { Paid: false } refused:
                    var visit = dataset.Source(release, paired.Row, "primary_code", line.Day);
                    var why = new Reason(ReasonCodes.VisitComplexityAddOnNotPaid, ("code", line.Line.Code), ("separate", refused.Modifier), ("visitLine", refused.Visit));
                    return new Outcome(AddOns, name, status, gaps, [new Finding(why, [line.Line.Id, refused.Visit], visit)]) { Denial = (why, new TraceValue("Add-on code edit", paired.Type, visit, ValueFormat.Number)) };
                case { Paid: null } open:
                    return new Outcome(AddOns, name, CheckStatus.PartiallyChecked, [new Reason(ReasonCodes.ModifierRuleUnconfirmed, ("modifier", open.Modifier)), .. gaps], []) { Unevaluated = true };
                default:
                    break;
            }

            return new Outcome(AddOns, name, status, gaps, [new Finding(new Reason(ReasonCodes.AddOnWithPrimary, ("code", line.Line.Code), ("primary", paired.Primary!), ("primaryLine", with.Line.Id), ("release", release.Name)), [line.Line.Id, with.Line.Id], dataset.Source(release, paired.Row, "primary_code", line.Day))]);
        }

        var first = edits[0];
        (string, string)[] details = [("code", line.Line.Code), ("release", release.Name)];
        var source = dataset.Source(release, first.Row, "add_on", line.Day);
        if (pairs.Count > 0 && edits.All(e => e.Type == 1))
        {
            // "If an edit prevents payment of the primary procedure code, the AOC shall not be paid" (NCCI Policy Manual,
            // chapter I, section R).
            if (release.Data.Filtered && others.Any(o => CodeShape.IsLevelOne(o.Line.Code)))
            {
                // Another line may be a primary code whose row is not loaded.
                return new Outcome(AddOns, name, status, gaps, []) { Unevaluated = true };
            }

            var (edit, with) = pairs[0];
            var row = dataset.Source(release, edit.Row, "primary_code", line.Day);
            var reason = new Reason(ReasonCodes.AddOnPrimaryDenied, [.. details, ("primary", edit.Primary!), ("primaryLine", with.Line.Id)]);
            return new Outcome(AddOns, name, status, gaps, [new Finding(reason, [line.Line.Id, with.Line.Id], row)]) { Denial = (reason, new TraceValue("Add-on code edit", edit.Type, row, ValueFormat.Number)) };
        }

        if (edits.All(e => e.Type == 1))
        {
            return new Outcome(AddOns, name, status, gaps, [new Finding(new Reason(ReasonCodes.AddOnWithoutPrimary, details), [line.Line.Id], source)]);
        }

        // Types 2 and 3, without a listed primary code that is paid: the contractor may accept a primary code CMS does not list, so this is undetermined (ENG-10).
        return new Outcome(AddOns, name, CheckStatus.PartiallyChecked, [new Reason(ReasonCodes.ContractorDependent), .. gaps], [new Finding(new Reason(ReasonCodes.AddOnContractorPrimary, details), [line.Line.Id], source)]);
    }

    /// <summary>
    /// The code's own edits on a day in each setting that pays for it (CODE-07): its MUE and whether it is an add-on code.
    /// CMS reference information that decides no amount; pairs are only evaluated between lines.
    /// </summary>
    public static IReadOnlyList<EditFact> Facts(string code, DateOnly day, IEnumerable<EditSetting> settings, Snapshot data)
    {
        // A Level I code's edits are CPT content, served only while it is enabled (CPT-09).
        if (CodeShape.IsLevelOne(code) && !data.CptContent)
        {
            return [];
        }

        // An ASC's claims use the practitioner tables, so beside a practitioner's they are listed once.
        var facts = new List<EditFact>();
        settings = [.. settings];
        foreach (var setting in settings.Select(s => s == EditSetting.AmbulatorySurgicalCenter ? EditSetting.Practitioner : s).Distinct().Order())
        {
            facts.Add(UnitFact(code, day, setting, data));
        }

        // One table for practitioners and hospitals.
        if (settings.Any(s => s != EditSetting.Supplier))
        {
            facts.AddRange(AddOnFacts(code, day, data));
        }

        return facts;
    }

    private static EditFact UnitFact(string code, DateOnly day, EditSetting setting, Snapshot data)
    {
        var dataset = LimitsOf(setting, data);
        if (dataset.On(day) is not { } release)
        {
            return new EditFact(Units, dataset.Title, Missing(data, dataset.Id), null);
        }

        if (release.Data.Find(code) is not { } limit)
        {
            return new EditFact(Units, dataset.Title, new Reason(release.Data.Filtered && CodeShape.IsLevelOne(code) ? ReasonCodes.LevelOneRowsFiltered : ReasonCodes.MueNotPublished), null);
        }

        var text = limit.Indicator switch
        {
            _ when setting == EditSetting.Supplier && EquipmentSystem.CoversDays(code) => ReasonCodes.MueLimitDays,
            1 => ReasonCodes.MueLimitLine,
            2 => ReasonCodes.MueLimitDay,
            _ => ReasonCodes.MueLimitDayClinical,
        };
        return new EditFact(
            Units,
            dataset.Title,
            new Reason(text, ("code", code), ("limit", Number(limit.Units)), ("units", limit.Units == 1 ? "unit" : "units"), ("rationale", limit.Rationale), ("release", release.Name)),
            dataset.Source(release, limit.Row, "units", day));
    }

    private static IEnumerable<EditFact> AddOnFacts(string code, DateOnly day, Snapshot data)
    {
        var dataset = data.AddOnEdits;
        if (dataset.On(day) is not { } release)
        {
            // Without the table, nothing says whether the code is an add-on code.
            yield return new EditFact(AddOns, dataset.Title, Missing(data, dataset.Id), null);
            yield break;
        }

        // Without its Level I rows, an add-on code whose primary codes are all Level I is missing, and other codes may
        // miss some primary codes (CPT-09).
        var edits = release.Data.On(code, day);
        if (edits.Count == 0)
        {
            if (release.Data.Filtered)
            {
                yield return new EditFact(AddOns, dataset.Title, new Reason(ReasonCodes.LevelOneRowsFiltered), null);
            }

            yield break;
        }

        foreach (var type in edits.GroupBy(e => e.Type).OrderBy(g => g.Key))
        {
            var text = type.Key switch
            {
                1 => ReasonCodes.AddOnCodeListed,
                2 => ReasonCodes.AddOnCodeContractor,
                _ => ReasonCodes.AddOnCodeSomeListed,
            };
            yield return new EditFact(AddOns, dataset.Title, new Reason(text, ("code", code), ("release", release.Name)), dataset.Source(release, type.First().Row, "add_on", day))
            {
                Primaries = [.. type.Select(e => e.Primary).OfType<string>().Where(p => data.CptContent || !CodeShape.IsLevelOne(p)).Distinct().Order(StringComparer.Ordinal)],
                Notes = release.Data.Filtered ? [new Reason(ReasonCodes.LevelOneRowsFiltered)] : [],
            };
        }
    }

    // A check that ran and matched nothing (EXP-08).
    private static Finding None(LineContext line) => new(new Reason(ReasonCodes.NoEditMatched), [line.Line.Id], null);

    // Why the data for a date is missing (EXP-08).
    private static Reason Missing(Snapshot data, string dataset) =>
        data.Loading.Contains(dataset) ? Snapshot.StillLoading("the coding edits")
        : !data.AwaitingLicense.Contains(dataset) ? new Reason(ReasonCodes.NoDatasetForDateOrSetting)
        : data.CptContent ? new Reason(ReasonCodes.SourceAuthorizationMissing)
        : new Reason(ReasonCodes.CptContentDisabled);

    private static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
