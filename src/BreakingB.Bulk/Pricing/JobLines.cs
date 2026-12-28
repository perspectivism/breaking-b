using System.Collections.Frozen;
using System.Globalization;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Jobs;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Pricing;

/// <summary>Turns stored inputs into pricing requests, and decides which lines wait for review (EDI-07, MOD-03).</summary>
public static class JobLines
{
    /// <summary>
    /// A hospital line whose estimates a line held out of its claim could change (EDI-07), or that waits for its CCN
    /// (EDI-02): every estimate but the practitioner's keeps its payment system and loses its amounts, the labels that
    /// describe them and its math, each amount unavailable with the reason; with no practitioner's estimate, the line
    /// has none.
    /// </summary>
    public static LineBodyResult WithholdHospital(LineBodyResult result, ReasonBody reason) =>
        result.Estimates.Any(e => e.Payee == ResultWriter.Clinician)
            ? result with
            {
                Estimates = [.. result.Estimates.Select(e => e.Payee == ResultWriter.Clinician ? e : e with
                {
                    Amounts = e.Amounts.ToDictionary(a => a.Key, a => new AmountBody { Status = "unavailable", Reason = reason, BeforeEdits = [] }),
                    Bonuses = [],
                    Facts = e.Facts with { Defaults = [] },
                    Trace = null,
                })],
            }
            : result with { Unavailable = reason, Estimates = [] };

    /// <summary>
    /// The one estimate a line's row and the job's totals report. A file gives no setting or qualifying APM participant
    /// status (open item 56), so where they change the amount, the non-facility rate for a clinician who is not a
    /// qualifying participant, named in the row's own columns; the worksheet shows every alternative. On a hospital's claim,
    /// what the hospital is paid, never the clinician's amount where it has one (PS-04).
    /// </summary>
    public static EstimateBody? Shown(IReadOnlyList<EstimateBody>? estimates) =>
        estimates is null or [] ? null
        : estimates.Any(e => e.Payee is not (null or ResultWriter.Clinician)) && estimates.Any(e => e.Payee == ResultWriter.Clinician) ? Shown([.. estimates.Where(e => e.Payee != ResultWriter.Clinician)])
        : estimates.FirstOrDefault(e => e.Setting is null or "nonFacility" && e.QpStatus is null or "notQp") ?? estimates[0];

    /// <summary>
    /// Whether the result has any amount: without one the line is not priced, as a line priced alone is not (RES-04), so
    /// what a claim's other lines come to never changes what a line is called.
    /// </summary>
    public static bool HasAmount(LineBodyResult? result) =>
        result is { Unavailable: null } && result.Estimates.Any(e => e.Amounts.Values.Any(a => a.Status != "unavailable"));

    /// <summary>The estimate a stored line shows: the one its status is about, and none for a line that is not priced.</summary>
    public static EstimateBody? Shown(JobLineResult line) => line.Status switch
    {
        "priced" => Shown(line.Requested?.Estimates),
        "provisional" => Shown(line.Provisional?.Estimates),
        _ => null,
    };

    /// <summary>Why Medicare's coding edits deny all of an estimate (ENG-10); null where they do not.</summary>
    public static ReasonBody? Denial(EstimateBody? estimate) =>
        estimate?.Amounts.GetValueOrDefault("allowed") is { Status: "available", Value: { } allowed } && decimal.Parse(allowed, CultureInfo.InvariantCulture) == 0
            ? estimate.Facts.Defaults.FirstOrDefault(d => Denials.Contains(d.Reason))
            : null;

    // The web app names the same ones (results/view.ts, denials).
    public static readonly IReadOnlySet<string> Denials = new HashSet<string>(StringComparer.Ordinal)
    {
        ReasonCodes.AddOnPrimaryDenied,
        ReasonCodes.MueDayDenied,
        ReasonCodes.MueDayDeniedWithClaims,
        ReasonCodes.MueDaysDenied,
        ReasonCodes.MueLineDenied,
        ReasonCodes.PtpDenied,
        ReasonCodes.PtpDeniedSameModifier,
        ReasonCodes.PtpDeniedWithoutModifier,
    };

    /// <summary>Reasons that mean a line's code or modifiers are not in the date-effective catalogs, or conflict (EDI-07).</summary>
    public static readonly IReadOnlySet<string> ReviewReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        ReasonCodes.CodeEnded,
        ReasonCodes.CodeNotYet,
        ReasonCodes.CodeUnknown,
        ReasonCodes.InputInvalid,
        ReasonCodes.ModifierEnded,
        ReasonCodes.ModifierNotYet,
        ReasonCodes.ModifierUnknown,
        ReasonCodes.ModifiersConflict,
        ReasonCodes.VisitComplexityReplaced,
    };

    /// <summary>Those that say the code or a modifier is not in the code set for the date.</summary>
    private static readonly FrozenSet<string> Unlisted = new[]
    {
        ReasonCodes.CodeEnded, ReasonCodes.CodeNotYet, ReasonCodes.CodeUnknown, ReasonCodes.ModifierEnded, ReasonCodes.ModifierNotYet, ReasonCodes.ModifierUnknown,
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The fields a line's inputs came from, so results and worksheets opened from them stay upload-marked (WS-05).</summary>
    public static IReadOnlyList<string> Marked(LineFields fields) =>
    [
        "code",
        .. fields.Modifiers.Count > 0 ? ["modifiers"] : Array.Empty<string>(),
        .. fields.Units is null ? Array.Empty<string>() : ["units"],
        .. fields.DateOfService is null ? Array.Empty<string>() : ["dateOfService"],
        .. fields.Zip is null && fields.State is null ? Array.Empty<string>() : ["zip"],
        .. fields.Charge is null ? Array.Empty<string>() : ["charge"],
        .. fields.Setting is null ? Array.Empty<string>() : ["setting"],
        .. fields.Ccn is null ? Array.Empty<string>() : ["location.ccn"],
    ];

    public static LineBody Body(int line, LineFields fields) => new()
    {
        Id = line.ToString(CultureInfo.InvariantCulture),
        Code = fields.Code,
        Modifiers = fields.Modifiers,
        DateOfService = fields.DateOfService,
        Units = fields.Units is { } units && decimal.TryParse(units, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var count) ? count : null,
        CountsMinutes = fields.CountsMinutes,
        Days = fields.Days,
        Location = fields.Zip is null && fields.State is null && fields.Ccn is null ? null : new LocationBody { Zip = fields.Zip, State = fields.Zip is null ? fields.State : null, Ccn = fields.Ccn },
        Setting = fields.Setting,
        Charge = fields.Charge,
        RentalMonth = fields.RentalMonth,
        Patients = fields.Patients,
        UploadMarked = Marked(fields),
        ProviderType = fields.ProviderType is { } type && RequestReader.ProviderTypes.TryGetValue(type, out var found) ? found : null,
    };

    /// <summary>Whether a line holds a Level I code or modifier, which is priced only where bulk results may show it (CPT-10).</summary>
    public static bool IsLevelOne(LineFields fields) =>
        CodeShape.IsLevelOne(fields.Code) || fields.Modifiers.Any(CodeShape.IsLevelOneModifier);

    private const string UnitBasis = "unitBasis";

    /// <summary>
    /// Why a line whose count is not what its code is paid by waits for review (EDI-12), or null: minutes for a code only
    /// other payment systems price, or a count that is not minutes for anesthesia paid by its time.
    /// </summary>
    private static LineFlag? BasisFlag(LineFields fields, LineInputs needs, IReadOnlyList<string> systems) => fields.CountsMinutes switch
    {
        true when systems.Count > 0 && !systems.Contains(Anesthesia) => new(ReasonCodes.InputInvalid, "The line counts minutes, and Medicare pays only anesthesia by the minute.", UnitBasis),
        false when systems.Count > 0 && systems.All(s => s == Anesthesia) && needs.Required.Any(n => n.Input == "units") => new(ReasonCodes.InputInvalid, "The line does not count minutes, and Medicare pays anesthesia by the minute.", UnitBasis),
        _ => null,
    };

    private const string Anesthesia = "anesthesia";

    /// <summary>
    /// Whether a flag keeps its line out of pricing and of a worksheet opened from its claim, whatever else review edits: a
    /// line this version cannot price as it was read, or whose count its code is not paid by.
    /// </summary>
    public static bool KeepsOut(LineFlag? flag) => flag?.Reason is ReasonCodes.NotImplementedInRelease || flag?.Input is UnitBasis;

    /// <summary>
    /// Why a critical access hospital's own service has no estimate (EDI-02): nothing for review to fix, so it is no flag.
    /// It stays out of a worksheet opened from its claim, which would price it as a clinician's.
    /// </summary>
    public static readonly LineFlag HospitalsOwn = new(ReasonCodes.CostBased, "It is the hospital's own service: Medicare pays a critical access hospital 101 percent of its reasonable cost for it, and publishes no amount.");

    public static readonly LineFlag LevelOneOff = new(ReasonCodes.CptContentDisabled, "CPT codes and modifiers are not enabled for bulk results. An Admin can enable them on the CPT content page.");

    /// <summary>
    /// Checks a claim against the catalogs the way a worksheet would, and returns each line's fields and flag, or null.
    /// From an 837 (<paramref name="places"/> given), each line is first located by its payment system (ADR 0027):
    /// except the lines in <paramref name="entered"/>, whose location a reviewer typed and which keep it.
    /// A line whose date has no rates is located by the last day before it with data, and asked for what an estimate with
    /// that day's rates needs only where the job gives one (<paramref name="earlier"/>, ENG-12).
    /// </summary>
    public static async Task<IReadOnlyList<(LineFields Fields, LineFlag? Flag)>> CheckAsync(
        PricingService pricing, IReadOnlyList<ReadLine> lines, ClaimPlaces? places, bool levelOneServed, IReadOnlySet<int>? entered = null, bool earlier = false)
    {
        var professional = places is not null;
        var checkable = lines.Where(l => l.Flag is null && (levelOneServed || !IsLevelOne(l.Fields))).ToList();
        var byLine = await NeedsAsync(pricing, checkable.Select(l => (l.Number, l.Fields)), earlier);

        // A line's location depends on its payment systems, so a line whose location changes is checked again: the
        // engine then decides whether what it has prices it.
        var located = places is null ? [] : lines.Where(l => entered?.Contains(l.Number) != true)
            .ToDictionary(l => l.Number, l => Locate(l.Fields, byLine.GetValueOrDefault(Key(l.Number)), places.For(l.Places)));
        var moved = checkable.Where(l => located.TryGetValue(l.Number, out var f) && f != l.Fields).Select(l => (l.Number, located[l.Number])).ToList();
        foreach (var (key, needs) in await NeedsAsync(pricing, moved, earlier))
        {
            byLine[key] = needs;
        }

        return [.. lines.Select(line =>
        {
            var fields = located.GetValueOrDefault(line.Number) ?? line.Fields;
            if (line.Flag is { } read)
            {
                return (fields, (LineFlag?)read);
            }

            if (!levelOneServed && IsLevelOne(line.Fields))
            {
                return (fields, LevelOneOff);
            }

            byLine.TryGetValue(Key(line.Number), out var needs);
            if (fields.PaidAtCost is not null)
            {
                fields = fields with { PaidAtCost = !OnFeeSchedule(needs) };
                if (fields.PaidAtCost == true)
                {
                    return (fields with { Zip = null, State = null, RentalRule = null }, null);
                }
            }

            if (needs is null)
            {
                return (fields, new LineFlag(ReasonCodes.InputInvalid, "The line could not be checked."));
            }

            fields = fields with { RentalRule = needs.Required.Concat(needs.Optional).FirstOrDefault(n => n.Input == "rentalMonth")?.Rule };

            if (BasisFlag(fields, needs, earlier ? Systems(needs) : needs.PaymentSystems) is { } basis)
            {
                return (fields, basis);
            }

            if (needs.Unavailable is { } unavailable && ReviewReasons.Contains(unavailable.Reason))
            {
                return (fields, new LineFlag(unavailable.Reason, unavailable.Text));
            }

            if (earlier && needs.NearestRefusal is { } refused && ReviewReasons.Contains(refused.Reason))
            {
                return (fields, new LineFlag(refused.Reason, refused.Text));
            }

            // A hospital outpatient line of a bulk job, which only an 837I gives, is priced by the CCN the user confirmed
            // (EDI-02), never by the ZIP code's area fallback (ADR 0041), so the CCN stays required.
            var asked = fields.Setting == OppsSystem.Setting ? needs.Required.Concat(needs.Optional.Where(n => n.Input == "ccn")) : needs.Required;
            var missing = asked.FirstOrDefault(n => n.Input switch
            {
                "zip" => fields.Zip is null,
                "units" => fields.Units is null,
                "modifiers" => fields.Modifiers.Count == 0,
                "patients" => fields.Patients is null,
                "rentalMonth" => fields.RentalMonth is null,
                "ccn" => fields.Ccn is null,
                _ => false,
            });
            // Nothing entered beside the line's modifiers gives it an amount: said first, with what the price list has.
            if (needs.Lacks is { Code: ReasonCodes.OtherModifiersPublished or ReasonCodes.RuralAmountOnly } published)
            {
                return (fields, new LineFlag(published.Code, published.Text));
            }

            // A modifier missing beside those it has, which no list of required inputs says.
            var beside = needs.Lacks is { Code: ReasonCodes.MissingInput } lacks && lacks.Details.GetValueOrDefault("field") == "modifiers" && fields.Modifiers.Count > 0 ? lacks : null;
            return missing is null ? (fields, beside is null ? null : new LineFlag(beside.Code, beside.Text, "modifiers"))
                : professional && missing.Input == "zip" ? (fields, new LineFlag(ReasonCodes.MissingInput, $"Needs {Where(Systems(needs), fields)}, which Breaking B could not take from the file: {missing.Reason}", missing.Input))
                : missing.Input == "modifiers" && ModifierChoices.ToAdd(missing.Choices, []) is { Count: > 0 } ways ? (fields, new LineFlag(ReasonCodes.MissingInput, $"Needs modifier {ModifierChoices.Words(ways)}. {missing.Reason}", missing.Input))
                : missing.Choices.Count > 0 ? (fields, new LineFlag(ReasonCodes.MissingInput, $"Needs one of these {missing.Input}: {string.Join(", ", missing.Choices)}. {missing.Reason}", missing.Input))
                : (fields, new LineFlag(ReasonCodes.MissingInput, $"Needs {Needed(missing.Input)}: {missing.Reason}", missing.Input, missing.Input == "rentalMonth" ? missing.Rule : null));
        })];
    }

    private const string Equipment = "dmepos";

    // Whether a line under a critical access hospital's own revenue code is not known to be paid at cost: equipment, braces and
    // supplies are "subject to fee schedule" (chapter 20, 110.2), also when the rates for their date are not loaded or the
    // contractor sets their price, and a code or modifier that is on no list says nothing of what the service is.
    private static bool OnFeeSchedule(LineInputs? needs) =>
        needs is not null && (Systems(needs).Contains(Equipment) || needs.ContractorEquipment
            || new[] { needs.Unavailable, needs.NearestRefusal }.Any(r => r is not null && Unlisted.Contains(r.Reason)));

    // The payment systems that take a line, from the last day before it with data when its own has none.
    private static IReadOnlyList<string> Systems(LineInputs? needs) =>
        needs is null ? [] : needs.PaymentSystems.Count > 0 ? needs.PaymentSystems : needs.NearestSystems;

    private static string Key(int line) => line.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The setting of a line edited in review: an 837I line's, the hospital, stays; an 837P line's
    /// physician setting comes again from its place of service, as read, and its edited date and modifiers, as reading
    /// the line gave it (chapter 12, 20.4.2).
    /// </summary>
    public static string? SettingOf(LineFields stored, LineFields edited) =>
        stored.Setting is CriticalAccess.Setting or OppsSystem.Setting ? stored.Setting : PlacesOfService.Setting(stored.PlaceOfService, edited.DateOfService, edited.Modifiers);

    private static async Task<Dictionary<string, LineInputs>> NeedsAsync(PricingService pricing, IEnumerable<(int Number, LineFields Fields)> lines, bool earlier)
    {
        var bodies = lines.Select(l => Body(l.Number, l.Fields)).ToList();
        // A request the service refuses checks nothing, so each of its lines reads as not checked.
        return bodies.Count == 0 ? []
            : (await pricing.InputsAsync(new PriceRequestBody { Lines = bodies }, dates: false, earlier)).Result?.Lines.ToDictionary(l => l.Line, StringComparer.Ordinal) ?? [];
    }

    /// <summary>
    /// An 837P line's location for its payment systems (ADR 0027): where the patient lives for equipment (S6), the
    /// pickup point for ambulance (S5, S11), none for a line no ZIP code prices, and else where the service was
    /// performed (S8): the service facility, or the billing provider's address when the claim names none. A service in
    /// the patient's home with no service facility address gets the patient's state instead, which the engine accepts
    /// only where every ZIP code in it has the same amount. A line whose payment system is not known yet (flagged, not
    /// checked, or a code or modifier waiting for review) keeps only the patient's state until review fixes it and
    /// locates it again, so it is never priced at a ZIP code meant for another party.
    /// </summary>
    public static LineFields Locate(LineFields fields, LineInputs? needs, ClaimPlaces at) =>
        needs is null || Systems(needs).Count == 0 || needs.Unavailable is { } held && ReviewReasons.Contains(held.Reason)
            || needs.NearestRefusal is { } refused && ReviewReasons.Contains(refused.Reason)
            ? fields with { Zip = null, State = at.PatientState }
        : Systems(needs).Contains(Equipment) ? fields with { Zip = at.PatientZip, State = at.PatientState }
        : Systems(needs).Contains("ambulance") ? fields with { Zip = at.PickupZip, State = null }
        : !needs.Required.Concat(needs.Optional).Any(n => n.Input == "zip") ? fields with { Zip = null, State = null }
        : fields.PlaceOfService == Home && at.ServiceAtBilling ? fields with { Zip = null, State = at.PatientState }
        : fields with { Zip = at.ServiceZip, State = null };

    /// <summary>The place of service code for the patient's home (S8 section 10.1.1).</summary>
    private const string Home = "12";

    private static string Where(IReadOnlyList<string> systems, LineFields fields) =>
        systems.Contains(Equipment) ? fields.State is null ? "the patient's state" : "the ZIP code where the patient lives"
        : systems.Contains("ambulance") ? "the ZIP code of the pickup point"
        : fields.PlaceOfService == Home ? "the ZIP code of the patient's home, where the service was performed"
        : "the ZIP code where the service was performed";

    private static string Needed(string input) => input switch
    {
        "zip" => "a ZIP code",
        "rentalMonth" => "the rental month",
        "patients" => "the number of patients",
        "units" => "units",
        "ccn" => "the hospital's CMS Certification Number (CCN), which CMS's outpatient Provider Specific File does not give for the billing provider's NPI on the date",
        _ => input,
    };
}
