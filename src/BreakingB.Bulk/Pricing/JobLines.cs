using System.Globalization;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Reading;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Pricing;

/// <summary>Turns stored inputs into pricing requests, and decides which lines wait for review (EDI-07, MOD-03).</summary>
public static class JobLines
{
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
    };

    /// <summary>The fields a line's inputs came from, so results and worksheets opened from them stay upload-marked (WS-05).</summary>
    public static IReadOnlyList<string> Marked(LineFields fields) =>
    [
        "code",
        .. fields.Modifiers.Count > 0 ? ["modifiers"] : Array.Empty<string>(),
        .. fields.Units is null ? Array.Empty<string>() : ["units"],
        .. fields.DateOfService is null ? Array.Empty<string>() : ["dateOfService"],
        .. fields.Zip is null && fields.State is null ? Array.Empty<string>() : ["zip"],
        .. fields.Charge is null ? Array.Empty<string>() : ["charge"],
    ];

    public static LineBody Body(int line, LineFields fields) => new()
    {
        Id = line.ToString(CultureInfo.InvariantCulture),
        Code = fields.Code,
        Modifiers = fields.Modifiers,
        DateOfService = fields.DateOfService,
        Units = fields.Units is { } units && decimal.TryParse(units, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var count) ? count : null,
        Location = fields.Zip is null && fields.State is null ? null : new LocationBody { Zip = fields.Zip, State = fields.Zip is null ? fields.State : null },
        Charge = fields.Charge,
        RentalMonth = fields.RentalMonth,
        Patients = fields.Patients,
        UploadMarked = Marked(fields),
    };

    /// <summary>Whether a line holds a Level I code or modifier, which is priced only where bulk results may show it (CPT-10).</summary>
    public static bool IsLevelOne(LineFields fields) =>
        CodeShape.IsLevelOne(fields.Code) || fields.Modifiers.Any(CodeShape.IsLevelOneModifier);

    public static readonly LineFlag LevelOneOff = new(ReasonCodes.CptContentDisabled, "CPT codes and modifiers are not enabled for bulk results. An Admin can enable them on the CPT content page.");

    /// <summary>
    /// Checks a claim against the catalogs the way a worksheet would, and returns each line's flag, or null. From an
    /// 837, an equipment line is priced in the patient's state, which the subscriber's address gives (S2, S6), and an
    /// ambulance line needs its pickup point, which no source read places (S5): neither takes the ZIP code where the
    /// service was performed (EDI-12). Nor does a line whose payment systems are not priced by location. A line needs
    /// the patient's ZIP code too where the state has a rural amount or a former bidding area (EquipmentSystem).
    /// </summary>
    public static async Task<IReadOnlyList<(LineFields Fields, LineFlag? Flag)>> CheckAsync(
        PricingService pricing, IReadOnlyList<ReadLine> lines, string? residenceState, bool levelOneServed, bool professional = false)
    {
        var checkable = lines.Where(l => l.Flag is null && (levelOneServed || !IsLevelOne(l.Fields))).ToList();
        var byLine = await NeedsAsync(pricing, checkable.Select(l => (l.Number, l.Fields)));

        // From an 837, a line's location depends on its payment systems, so a line whose location changes is checked
        // again: the engine then decides whether the patient's state alone prices it.
        var located = professional ? lines.ToDictionary(l => l.Number, l => Located(l.Fields, byLine.GetValueOrDefault(Key(l.Number)), residenceState)) : [];
        var moved = checkable.Where(l => located.TryGetValue(l.Number, out var f) && f != l.Fields).Select(l => (l.Number, located[l.Number])).ToList();
        foreach (var (key, needs) in await NeedsAsync(pricing, moved))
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

            if (!byLine.TryGetValue(Key(line.Number), out var needs))
            {
                return (fields, new LineFlag(ReasonCodes.InputInvalid, "The line could not be checked."));
            }

            if (needs.Unavailable is { } unavailable && ReviewReasons.Contains(unavailable.Reason))
            {
                return (fields, new LineFlag(unavailable.Reason, unavailable.Text));
            }

            var missing = needs.Required.FirstOrDefault(n => n.Input switch
            {
                "zip" => fields.Zip is null,
                "units" => fields.Units is null,
                "modifiers" => fields.Modifiers.Count == 0,
                "patients" => fields.Patients is null,
                "rentalMonth" => fields.RentalMonth is null,
                _ => false,
            });
            return missing is null ? (fields, null)
                : professional && missing.Input == "zip" ? (fields, new LineFlag(ReasonCodes.MissingInput, $"Needs {Where(needs.PaymentSystems, fields)}, which Breaking B could not take from the file: {missing.Reason}", missing.Input))
                : (fields, new LineFlag(ReasonCodes.MissingInput, $"Needs {Needed(missing.Input)}: {missing.Reason}", missing.Input));
        })];
    }

    private static string Key(int line) => line.ToString(CultureInfo.InvariantCulture);

    private static async Task<Dictionary<string, LineInputs>> NeedsAsync(PricingService pricing, IEnumerable<(int Number, LineFields Fields)> lines)
    {
        var bodies = lines.Select(l => Body(l.Number, l.Fields)).ToList();
        // A request the service refuses checks nothing, so each of its lines reads as not checked.
        return bodies.Count == 0 ? []
            : (await pricing.InputsAsync(new PriceRequestBody { Lines = bodies }, dates: false)).Result?.Lines.ToDictionary(l => l.Line, StringComparer.Ordinal) ?? [];
    }

    // An 837 line's location: the patient's state for equipment (S2, S6), none for ambulance (S5) or for a line no
    // ZIP code prices (ADR 0009, ADR 0027), and else the ZIP code where the service was performed. A line whose
    // payment system is not known yet (flagged, not checked, or a code or modifier waiting for review) takes no ZIP code from the file, so a
    // code fixed in review can never be priced at a ZIP code meant for another party; it keeps the patient's state.
    private static LineFields Located(LineFields fields, LineInputs? needs, string? residenceState) =>
        needs is null || needs.PaymentSystems.Count == 0 || needs.Unavailable is { } held && ReviewReasons.Contains(held.Reason) || needs.PaymentSystems.Contains("dmepos")
            ? fields with { Zip = null, State = residenceState }
        : needs.PaymentSystems.Contains("ambulance") || !needs.Required.Concat(needs.Optional).Any(n => n.Input == "zip") ? fields with { Zip = null }
        : fields;

    private static string Where(IReadOnlyList<string> systems, LineFields fields) =>
        systems.Contains("dmepos") ? fields.State is null ? "the patient's state" : "the ZIP code where the patient lives" : systems.Contains("ambulance") ? "the ZIP code of the pickup point" : "the ZIP code where the service was performed";

    private static string Needed(string input) => input switch
    {
        "zip" => "a ZIP code",
        "rentalMonth" => "the rental month",
        "patients" => "the number of patients",
        "units" => "units",
        _ => input,
    };
}
