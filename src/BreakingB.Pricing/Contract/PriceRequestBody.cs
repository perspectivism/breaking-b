using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>A pricing request as the REST API and MCP take it (API-01, MCP-01).</summary>
public sealed record PriceRequestBody
{
    /// <summary>The most lines one request may have; more are a batch job (MCP-01).</summary>
    public const int MostLines = 50;

    [Description("One patient's lines, at most 50. Lines with the same session label were in the same session.")]
    public IReadOnlyList<LineBody> Lines { get; init; } = [];

    public SettingsBody? Settings { get; init; }

    [Description("Extra groups to return. \"trace\" adds the step-by-step math to each estimate.")]
    public IReadOnlyList<string> Include { get; init; } = [];

    [Description("Price with what CMS had published by this day, whenever Breaking B loaded it (ING-19).")]
    public DateOnly? PublishedAsOf { get; init; }

    [Description("Reference dates accepted from an earlier result's offer, one per set of lines (ENG-12).")]
    public IReadOnlyList<AcceptedDateBody> ReferenceDates { get; init; } = [];

    [Description("Replay a result with the data it was priced with: the bundleId it returned.")]
    public string? BundleId { get; init; }

    [Description("Two dates to price every line on, as if each were its date of service, returned as comparison (EXP-07).")]
    public IReadOnlyList<DateOnly> CompareDates { get; init; } = [];

    [Description("Price every line on each day in the range where its estimate can change, returned as comparison (EXP-07). At most ten years.")]
    public DateRangeBody? DateRange { get; init; }

    /// <summary>
    /// The web findings that <c>web_lookup</c> supplied rates name, by line ID, read by the server from the finding records
    /// for this caller and checked against each line (ENG-13). Never read from the request.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, WebFindingRate> Findings { get; init; } = new Dictionary<string, WebFindingRate>();
}

/// <summary>A web finding's rate and qualifiers, from its record (ENG-13).</summary>
/// <param name="FindingId">The finding the line names.</param>
/// <param name="Mismatch">Which of its qualifiers does not match the line, as the server found; null when they match.</param>
public sealed record WebFindingRate(string FindingId, decimal Amount, string PaymentSystem, string? Setting, string? State, bool Traceable, bool Verified, string? Mismatch)
{
    /// <summary>Whether the finding's amount is a kind of Medicare rate, read per unit; any other kind is refused (ENG-13 condition 3).</summary>
    public bool PerUnit { get; init; } = true;
}

public sealed record SettingsBody
{
    [Description("By calendar year, such as \"2026\". A year that is not listed is unknown.")]
    public IReadOnlyDictionary<string, DeductibleBody> Deductible { get; init; } = new Dictionary<string, DeductibleBody>();

    [Description("The settings that came from an upload (WS-05). The web app always sends it.")]
    public IReadOnlyList<string> UploadMarked { get; init; } = [];

    [Description("Who provided the services, where the payment system pays practitioners differently (ADJ-01): physician (the default), physicianAssistant, nursePractitioner, clinicalNurseSpecialist, certifiedNurseMidwife, clinicalSocialWorker, clinicalPsychologist, marriageAndFamilyTherapist or mentalHealthCounselor.")]
    public string? ProviderType { get; init; }

    [Description("participating (the default), nonParticipating, or nonAssigned for a nonparticipating provider's claim that is not assigned (ADJ-02).")]
    public string? Participation { get; init; }

    [Description("Whether the clinician is a qualifying Alternative Payment Model (APM) participant, from 2026 (ADJ-10): unknown (the default, which shows both estimates), qp or notQp. A line can override it.")]
    public string? QpStatus { get; init; }

    [Description("The clinician's Merit-based Incentive Payment System (MIPS) payment adjustment in percent, from -9 to 27, such as \"-2.5\", as a decimal string (ADJ-04). It changes what Medicare pays, not the allowed amount. Not verified.")]
    public string? MipsPercent { get; init; }

    [Description("For an ambulatory surgical center, whether it met Medicare's quality reporting requirements (PS-ASC): unknown (the default, priced as met, with the assumption listed), met, or notMet, which takes the lower rates.")]
    public string? AscQualityReporting { get; init; }
}

public sealed record DeductibleBody
{
    [Description("unknown, met, notMet or partlyMet.")]
    public string Status { get; init; } = "unknown";

    [Description("What is left of it, as a decimal string, when partly met.")]
    public string? Remaining { get; init; }
}

public sealed record LineBody
{
    public string Id { get; init; } = string.Empty;

    [Description("An HCPCS code.")]
    public string Code { get; init; } = string.Empty;

    [Description("In the order entered.")]
    public IReadOnlyList<string> Modifiers { get; init; } = [];

    public DateOnly? DateOfService { get; init; }

    [Description("1 when none is given. Miles for ambulance mileage.")]
    public decimal? Units { get; init; }

    public LocationBody? Location { get; init; }

    [Description("The submitted charge for the whole line, as a decimal string.")]
    public string? Charge { get; init; }

    public int? RentalMonth { get; init; }

    [Description("How many patients shared the trip: in the ambulance, or Medicare patients with a specimen collection fee on a laboratory's trip.")]
    public int? Patients { get; init; }

    [Description("A label; lines that share one were in the same session.")]
    public string? Session { get; init; }

    [Description("facility or nonFacility: the physician fee schedule rate (PS-04); asc for an ambulatory surgical center, or outpatientHospital for a hospital outpatient department, which take the facility rate and add the facility's own payment, shown apart; criticalAccessHospital for a critical access hospital that bills for its clinicians (Method II), which takes the facility rate and pays the hospital 115 percent of Medicare's share. Omitted, the facility and non-facility estimates are shown.")]
    public string? Setting { get; init; }

    [Description("unknown, qp or notQp: overrides settings.qpStatus for this line (ADJ-10).")]
    public string? QpStatus { get; init; }

    [Description("A rate to use where Breaking B has none (ENG-13).")]
    public SuppliedRateBody? SuppliedRate { get; init; }

    [Description("The fields that came from an upload (WS-05).")]
    public IReadOnlyList<string> UploadMarked { get; init; } = [];

    /// <summary>
    /// For a bulk job's 837P line, the provider type its rendering provider's taxonomy gives (EDI-01), in place of the
    /// request's. Never read from or written to a request: the API and MCP give the provider type in the settings.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ProviderType? ProviderType { get; init; }

    /// <summary>
    /// For a bulk job's 837P line, whether the file says its units are minutes (EDI-12). Never read from or written to a
    /// request, where an anesthesia code's units are its minutes and any other code's are not.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? CountsMinutes { get; init; }

    /// <summary>For a bulk job's 837P line, the days its dates cover (ENG-10). Never read from or written to a request.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? Days { get; init; }
}

public sealed record LocationBody
{
    [Description("Five digits, or nine.")]
    public string? Zip { get; init; }

    [Description("The postal abbreviation, for a place without a ZIP code.")]
    public string? State { get; init; }

    [Description("For an ambulatory surgical center, or a hospital outpatient department without its CCN: the core-based statistical area (CBSA), five digits, or the two-digit state code for a rural area, as CMS's ASC wage index lists them. Without it, the CBSA the ZIP code lies in is used where the Census Bureau's ZIP Code Tabulation Area of the same digits places it in one, labeled cbsa_from_zip. POST /api/v1/counties/search finds it by county.")]
    public string? Cbsa { get; init; }

    [Description("For a hospital outpatient department: the hospital's CMS Certification Number (CCN), six characters, as CMS's OPPS impact file lists it. POST /api/v1/hospitals/search finds it by name, CCN or NPI.")]
    public string? Ccn { get; init; }
}

public sealed record SuppliedRateBody
{
    [Description("A decimal string. Omitted for a web finding, whose amount the server reads.")]
    public string? Amount { get; init; }

    [Description("What the amount is. Only fee_schedule_amount_per_unit is accepted.")]
    public string Represents { get; init; } = SuppliedRate.PerUnit;

    [Description("user, or web_lookup with a findingId.")]
    public string Source { get; init; } = "user";

    public string? FindingId { get; init; }

    [Description("The payment system the rate belongs to, such as dmepos.")]
    public string PaymentSystem { get; init; } = string.Empty;

    public string? Setting { get; init; }

    [Description("The state it is for; omitted when it is for any.")]
    public string? State { get; init; }
}

public sealed record AcceptedDateBody
{
    public IReadOnlyList<string> Lines { get; init; } = [];

    public DateOnly Date { get; init; }
}

/// <summary>A field that is wrong, named as the caller sent it.</summary>
public sealed record FieldError(string Field, string Message)
{
    /// <summary>The most errors one response lists (A-5).</summary>
    public const int MaxListed = 20;

    /// <summary>The first errors, and how many more there are, so a large body never makes a large answer.</summary>
    public static IReadOnlyList<FieldError> Listed(IReadOnlyList<FieldError> errors) => errors.Count <= MaxListed
        ? errors
        : [.. errors.Take(MaxListed - 1), new FieldError("request", $"{errors.Count - MaxListed + 1} more errors are not listed. Correct these, then send again.")];
}

/// <summary>Turns a body into an engine request, or says what is wrong with it.</summary>
public static partial class RequestReader
{
    public const string Trace = "trace";

    private const int LongestText = 40;

    public static (PricingRequest? Request, IReadOnlyList<FieldError> Errors) Read(PriceRequestBody body)
    {
        var errors = new List<FieldError>();
        if (body.Lines.Count == 0)
        {
            errors.Add(new("lines", "Enter at least one line."));
        }
        else if (body.Lines.Count > PriceRequestBody.MostLines)
        {
            errors.Add(new("lines", $"A request has at most {PriceRequestBody.MostLines} lines; send more in several requests, or upload them as a batch job (POST /api/v1/jobs)."));
        }

        for (var i = 0; i < body.Include.Count; i++)
        {
            if (body.Include[i] != Trace)
            {
                errors.Add(new($"include[{i}]", "Unknown group; the only one is \"trace\"."));
            }
        }

        if (body.BundleId is { } bundle && (!long.TryParse(bundle, NumberStyles.None, CultureInfo.InvariantCulture, out _) || body.PublishedAsOf is not null))
        {
            errors.Add(new("bundleId", body.PublishedAsOf is null ? "Use a bundleId that a result returned." : "Replay a bundle, or price as published on a date, not both."));
        }

        var deductibles = Deductibles(body.Settings, errors);
        var clinician = Clinician(body.Settings, errors);
        var lines = body.Lines.Select((l, i) => Line(l, $"lines[{i}]", errors, body.Findings, clinician)).ToList();
        if (lines.OfType<LineRequest>().GroupBy(l => l.Id).Any(g => g.Count() > 1))
        {
            errors.Add(new("lines", "Give each line its own ID."));
        }

        var dates = body.Lines.GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First().DateOfService);
        for (var i = 0; i < body.ReferenceDates.Count; i++)
        {
            var set = body.ReferenceDates[i];
            if (set.Lines.Count == 0 || set.Lines.Any(l => !dates.ContainsKey(l)))
            {
                errors.Add(new($"referenceDates[{i}].lines", "Name the lines of the set, by their IDs in this request."));
            }
            else if (set.Lines.Any(l => dates[l] is { } service && set.Date >= service))
            {
                errors.Add(new($"referenceDates[{i}].date", "A reference date comes before the date of service of each line in its set."));
            }
        }

        if (body.ReferenceDates.SelectMany(r => r.Lines).GroupBy(l => l).Any(g => g.Count() > 1))
        {
            errors.Add(new("referenceDates", "Accept one reference date a line."));
        }

        if (body.CompareDates.Count is not (0 or 2))
        {
            errors.Add(new("compareDates", "Give two dates to compare."));
        }

        if (body.DateRange is { } range)
        {
            if (body.CompareDates.Count > 0)
            {
                errors.Add(new("dateRange", "Compare two dates, or a range, not both."));
            }
            else if (range.From > range.To || range.To.DayNumber - range.From.DayNumber >= History.LongestRange)
            {
                errors.Add(new("dateRange", "A range starts on or before its last day and spans at most ten years."));
            }
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        return (new PricingRequest
        {
            Lines = [.. lines.OfType<LineRequest>()],
            Deductibles = deductibles,
            ReferenceDates = [.. body.ReferenceDates.Select(r => new AcceptedDate(r.Lines, r.Date))],
        }, errors);
    }

    /// <summary>The bundle to replay, once the body has been read.</summary>
    public static long? Bundle(PriceRequestBody body) => body.BundleId is { } id ? long.Parse(id, CultureInfo.InvariantCulture) : null;

    private static Dictionary<int, Deductible> Deductibles(SettingsBody? settings, List<FieldError> errors)
    {
        var deductibles = new Dictionary<int, Deductible>();
        foreach (var (year, value) in settings?.Deductible ?? new Dictionary<string, DeductibleBody>())
        {
            // The year names the field only once it is known to be one, so the error never repeats other text.
            if (!int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var y) || y is < 1966 or > 2100)
            {
                errors.Add(new("settings.deductible", "Name each year with four digits."));
                continue;
            }

            var field = $"settings.deductible.{y.ToString(CultureInfo.InvariantCulture)}";

            DeductibleStatus? status = value.Status switch
            {
                "unknown" => DeductibleStatus.Unknown,
                "met" => DeductibleStatus.Met,
                "notMet" => DeductibleStatus.NotMet,
                "partlyMet" => DeductibleStatus.PartlyMet,
                _ => null,
            };
            var remaining = Money(value.Remaining, $"{field}.remaining", errors);
            if (status is null)
            {
                errors.Add(new($"{field}.status", "Use unknown, met, notMet or partlyMet."));
            }
            else if ((status == DeductibleStatus.PartlyMet) != (value.Remaining is not null))
            {
                errors.Add(new($"{field}.remaining", "Give what is left of the deductible when, and only when, it is partly met."));
            }
            else
            {
                deductibles[y] = new Deductible(status.Value, remaining);
            }
        }

        return deductibles;
    }

    /// <summary>The worksheet's settings about who provided the services (WS-03).</summary>
    private sealed record ClinicianSettings(ProviderType? ProviderType, Participation? Participation, bool? Qualifying, decimal? MipsPercent, bool? MetQualityReporting);

    /// <summary>How the API names each practitioner type.</summary>
    public static IReadOnlyDictionary<string, ProviderType> ProviderTypes { get; } =
        Enum.GetValues<ProviderType>().ToDictionary(PhysicianSystem.ProviderName);

    /// <summary>How the API names each participation.</summary>
    public static IReadOnlyDictionary<string, Participation> Participations { get; } = new Dictionary<string, Participation>
    {
        ["nonAssigned"] = Participation.NonAssigned,
        ["nonParticipating"] = Participation.NonParticipating,
        ["participating"] = Participation.Participating,
    };

    private static ClinicianSettings Clinician(SettingsBody? settings, List<FieldError> errors)
    {
        if (settings is null)
        {
            return new(null, null, null, null, null);
        }

        ProviderType? type = null;
        if (settings.ProviderType is { } typed)
        {
            if (ProviderTypes.TryGetValue(typed, out var found))
            {
                type = found;
            }
            else
            {
                errors.Add(new("settings.providerType", $"Use one of {string.Join(", ", ProviderTypes.Keys)}."));
            }
        }

        Participation? participation = null;
        if (settings.Participation is { } entered)
        {
            if (Participations.TryGetValue(entered, out var known))
            {
                participation = known;
            }
            else
            {
                errors.Add(new("settings.participation", "Use participating, nonParticipating or nonAssigned."));
            }
        }

        decimal? mips = null;
        if (settings.MipsPercent is { } text)
        {
            // The bounds only catch mistakes, such as a fraction entered as a percent; they are not a regulatory limit.
            if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent)
                || !InputShapes.MipsPercent.Holds(percent))
            {
                errors.Add(new("settings.mipsPercent", InputShapes.MipsPercent.Message));
            }
            else
            {
                mips = percent;
            }
        }

        bool? met = settings.AscQualityReporting switch { "met" => true, "notMet" => false, _ => null };
        if (met is null && settings.AscQualityReporting is not (null or "unknown"))
        {
            errors.Add(new("settings.ascQualityReporting", "Use unknown, met or notMet."));
        }

        return new(type, participation, QpStatus(settings.QpStatus, "settings.qpStatus", errors), mips, met);
    }

    // unknown, qp or notQp; null when absent or wrong.
    private static bool? QpStatus(string? status, string field, List<FieldError> errors)
    {
        switch (status)
        {
            case null or "unknown":
                return null;
            case "qp":
                return true;
            case "notQp":
                return false;
            default:
                errors.Add(new(field, "Use unknown, qp or notQp."));
                return null;
        }
    }

    private static LineRequest? Line(LineBody line, string at, List<FieldError> errors, IReadOnlyDictionary<string, WebFindingRate> findings, ClinicianSettings clinician)
    {
        var before = errors.Count;
        if (line.Id.Length is 0 or > LongestText)
        {
            errors.Add(new($"{at}.id", $"Give each line an ID of 1 to {LongestText} characters."));
        }

        if (!InputShapes.Code.Matches(line.Code))
        {
            errors.Add(new($"{at}.code", InputShapes.Code.Message));
        }

        if (line.Modifiers.Count > InputShapes.Modifier.Most || line.Modifiers.Any(m => !InputShapes.Modifier.Matches(m)))
        {
            errors.Add(new($"{at}.modifiers", InputShapes.Modifier.Message));
        }

        if (line.DateOfService is null)
        {
            errors.Add(new($"{at}.dateOfService", "Enter the date of service."));
        }

        if (line.Units is { } units && !InputShapes.Units.Holds(units))
        {
            errors.Add(new($"{at}.units", InputShapes.Units.Message));
        }

        if (line.Location?.Zip is { } zip && !InputShapes.Zip.Matches(zip))
        {
            errors.Add(new($"{at}.location.zip", InputShapes.Zip.Message));
        }

        if (line.Location?.State is { } state && !InputShapes.State.Matches(state))
        {
            errors.Add(new($"{at}.location.state", InputShapes.State.Message));
        }

        if (line.Location?.Cbsa is { } cbsa && !InputShapes.Cbsa.Matches(cbsa))
        {
            errors.Add(new($"{at}.location.cbsa", InputShapes.Cbsa.Message));
        }

        if (line.Location?.Ccn is { } ccn && !InputShapes.Ccn.Matches(ccn))
        {
            errors.Add(new($"{at}.location.ccn", InputShapes.Ccn.Message));
        }

        var charge = Money(line.Charge, $"{at}.charge", errors);
        if (line.RentalMonth is { } month && !InputShapes.RentalMonth.Holds(month))
        {
            errors.Add(new($"{at}.rentalMonth", InputShapes.RentalMonth.Message));
        }

        if (line.Patients is { } patients && !InputShapes.Patients.Holds(patients))
        {
            errors.Add(new($"{at}.patients", InputShapes.Patients.Message));
        }

        if (line.Session?.Length > LongestText)
        {
            errors.Add(new($"{at}.session", $"Keep labels to {LongestText} characters."));
        }

        if (line.Setting is not (null or "facility" or "nonFacility" or AscSystem.Setting or CriticalAccess.Setting or OppsSystem.Setting))
        {
            errors.Add(new($"{at}.setting", "Enter facility, nonFacility, asc, criticalAccessHospital or outpatientHospital, or leave the setting out."));
        }

        var rate = Supplied(line.SuppliedRate, $"{at}.suppliedRate", errors, findings.GetValueOrDefault(line.Id));
        var qualifying = line.QpStatus is null ? clinician.Qualifying : QpStatus(line.QpStatus, $"{at}.qpStatus", errors);
        if (errors.Count > before)
        {
            return null;
        }

        return new LineRequest
        {
            Id = line.Id,
            Code = InputShapes.Code.Normalize(line.Code),
            Modifiers = [.. line.Modifiers.Select(InputShapes.Modifier.Normalize)],
            DateOfService = line.DateOfService!.Value,
            Units = line.Units,
            CountsMinutes = line.CountsMinutes,
            Days = line.Days,
            Zip = line.Location?.Zip is { } typed ? InputShapes.Zip.Normalize(typed).Replace("-", string.Empty, StringComparison.Ordinal) : null,
            State = line.Location?.State is { } place ? InputShapes.State.Normalize(place) : null,
            Cbsa = line.Location?.Cbsa is { } area ? InputShapes.Cbsa.Normalize(area) : null,
            Ccn = line.Location?.Ccn is { } hospital ? InputShapes.Ccn.Normalize(hospital) : null,
            Charge = charge,
            RentalMonth = line.RentalMonth,
            Patients = line.Patients,
            Session = line.Session,
            Setting = line.Setting,
            SuppliedRate = rate,
            ProviderType = line.ProviderType ?? clinician.ProviderType,
            Participation = clinician.Participation,
            Qualifying = qualifying,
            MipsPercent = clinician.MipsPercent,
            MetQualityReporting = clinician.MetQualityReporting,
        };
    }

    // What a web finding's amount represents when it is not a Medicare rate, such as a self-pay price: the engine refuses it.
    private const string NotARate = "not_a_medicare_rate";

    private static SuppliedRate? Supplied(SuppliedRateBody? rate, string at, List<FieldError> errors, WebFindingRate? found)
    {
        if (rate is null)
        {
            return null;
        }

        // A web finding's amount and qualifiers come from its record, never from the request (ENG-13).
        if (rate.Source == "web_lookup")
        {
            if (rate.Amount is not null)
            {
                errors.Add(new($"{at}.amount", "Leave the amount out: Breaking B reads it from the finding."));
                return null;
            }

            if (rate.FindingId is not { } id || found is null || found.FindingId != id)
            {
                errors.Add(new($"{at}.findingId", "This web finding is no longer available. Run the lookup again."));
                return null;
            }

            return new SuppliedRate
            {
                Amount = found.Amount,
                System = found.PaymentSystem,
                Represents = found.PerUnit ? SuppliedRate.PerUnit : NotARate,
                Setting = found.Setting,
                State = found.State,
                Finding = id,
                Traceable = found.Traceable,
                Verified = found.Verified,
                Mismatch = found.Mismatch,
            };
        }

        if (rate.Source != "user")
        {
            errors.Add(new($"{at}.source", "Use user, or web_lookup with a findingId."));
        }

        if (rate.Represents != SuppliedRate.PerUnit)
        {
            errors.Add(new($"{at}.represents", $"Only {SuppliedRate.PerUnit} is accepted."));
        }

        if (rate.PaymentSystem.Length is 0 or > LongestText)
        {
            errors.Add(new($"{at}.paymentSystem", "Name the payment system the rate belongs to."));
        }

        if (rate.State is { } state && !InputShapes.State.Matches(state))
        {
            errors.Add(new($"{at}.state", InputShapes.State.Message));
        }

        var amount = Money(rate.Amount, $"{at}.amount", errors, positive: true);
        if (amount is null && rate.Amount is null)
        {
            errors.Add(new($"{at}.amount", "Enter the amount."));
        }

        return amount is null ? null : new SuppliedRate
        {
            Amount = amount.Value,
            System = rate.PaymentSystem,
            Represents = rate.Represents,
            Setting = rate.Setting,
            State = rate.State is { } place ? InputShapes.State.Normalize(place) : null,
        };
    }

    // The engine's bounds, checked here so each error names its own field.
    private static decimal? Money(string? text, string field, List<FieldError> errors, bool positive = false)
    {
        if (text is null)
        {
            return null;
        }

        if (!InputShapes.Money.Matches(text) || !decimal.TryParse(InputShapes.Money.Normalize(text), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            errors.Add(new(field, InputShapes.Money.Message));
            return null;
        }

        if (value > 999_999_999m || (positive && value == 0))
        {
            errors.Add(new(field, positive ? "Enter more than 0.00, and at most 999,999,999.00." : "Enter at most 999,999,999.00."));
            return null;
        }

        return value;
    }

}
