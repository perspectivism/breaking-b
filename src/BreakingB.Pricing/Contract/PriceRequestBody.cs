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
}

public sealed record SettingsBody
{
    [Description("By calendar year, such as \"2026\". A year that is not listed is unknown.")]
    public IReadOnlyDictionary<string, DeductibleBody> Deductible { get; init; } = new Dictionary<string, DeductibleBody>();

    [Description("The settings that came from an upload (WS-05). The web app always sends it.")]
    public IReadOnlyList<string> UploadMarked { get; init; } = [];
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

    [Description("How many patients were in the ambulance.")]
    public int? Patients { get; init; }

    [Description("A label; lines that share one were in the same session.")]
    public string? Session { get; init; }

    public string? Setting { get; init; }

    [Description("A rate to use where Breaking B has none (ENG-13).")]
    public SuppliedRateBody? SuppliedRate { get; init; }

    [Description("The fields that came from an upload (WS-05).")]
    public IReadOnlyList<string> UploadMarked { get; init; } = [];
}

public sealed record LocationBody
{
    [Description("Five digits, or nine.")]
    public string? Zip { get; init; }

    [Description("The postal abbreviation, for a place without a ZIP code.")]
    public string? State { get; init; }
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
            errors.Add(new("lines", $"A request has at most {PriceRequestBody.MostLines} lines; send more in several requests. Batch jobs for larger sets are not built yet."));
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
        var lines = body.Lines.Select((l, i) => Line(l, $"lines[{i}]", errors)).ToList();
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

    private static LineRequest? Line(LineBody line, string at, List<FieldError> errors)
    {
        var before = errors.Count;
        if (line.Id.Length is 0 or > LongestText)
        {
            errors.Add(new($"{at}.id", $"Give each line an ID of 1 to {LongestText} characters."));
        }

        if (!CodeShape().IsMatch(line.Code))
        {
            errors.Add(new($"{at}.code", "Enter a code of 1 to 10 letters and digits."));
        }

        if (line.Modifiers.Count > 4 || line.Modifiers.Any(m => !ModifierShape().IsMatch(m)))
        {
            errors.Add(new($"{at}.modifiers", "Enter up to four modifiers, each two letters or digits."));
        }

        if (line.DateOfService is null)
        {
            errors.Add(new($"{at}.dateOfService", "Enter the date of service."));
        }

        if (line.Units is <= 0 or > 1_000_000)
        {
            errors.Add(new($"{at}.units", "Enter more than 0 units, and at most 1,000,000."));
        }
        else if (line.Units is { } units && decimal.Round(units, 3) != units)
        {
            errors.Add(new($"{at}.units", "Enter units with at most three decimal places."));
        }

        if (line.Location?.Zip is { } zip && !ZipShape().IsMatch(zip))
        {
            errors.Add(new($"{at}.location.zip", "Enter five digits, or nine."));
        }

        if (line.Location?.State is { } state && !StateShape().IsMatch(state))
        {
            errors.Add(new($"{at}.location.state", "Enter the state's two-letter postal abbreviation."));
        }

        var charge = Money(line.Charge, $"{at}.charge", errors);
        if (line.RentalMonth is < 1 or > 99)
        {
            errors.Add(new($"{at}.rentalMonth", "Enter a month from 1 to 99."));
        }

        if (line.Patients is < 1 or > 99)
        {
            errors.Add(new($"{at}.patients", "Enter from 1 to 99 patients."));
        }

        if (line.Session?.Length > LongestText)
        {
            errors.Add(new($"{at}.session", $"Keep labels to {LongestText} characters."));
        }

        if (line.Setting?.Length > LongestText)
        {
            errors.Add(new($"{at}.setting", $"Keep the setting to {LongestText} characters."));
        }

        var rate = Supplied(line.SuppliedRate, $"{at}.suppliedRate", errors);
        if (errors.Count > before)
        {
            return null;
        }

        return new LineRequest
        {
            Id = line.Id,
            Code = line.Code.ToUpperInvariant(),
            Modifiers = [.. line.Modifiers.Select(m => m.ToUpperInvariant())],
            DateOfService = line.DateOfService!.Value,
            Units = line.Units,
            Zip = line.Location?.Zip?.Replace("-", string.Empty, StringComparison.Ordinal),
            State = line.Location?.State?.ToUpperInvariant(),
            Charge = charge,
            RentalMonth = line.RentalMonth,
            Patients = line.Patients,
            Session = line.Session,
            Setting = line.Setting,
            SuppliedRate = rate,
        };
    }

    private static SuppliedRate? Supplied(SuppliedRateBody? rate, string at, List<FieldError> errors)
    {
        if (rate is null)
        {
            return null;
        }

        if (rate.Source == "web_lookup")
        {
            errors.Add(new($"{at}.source", "Web lookup is not available in this version, so a rate can only be typed."));
            return null;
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

        if (rate.State is { } state && !StateShape().IsMatch(state))
        {
            errors.Add(new($"{at}.state", "Enter the state's two-letter postal abbreviation."));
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
            State = rate.State?.ToUpperInvariant(),
        };
    }

    // The engine's bounds, checked here so each error names its own field.
    private static decimal? Money(string? text, string field, List<FieldError> errors, bool positive = false)
    {
        if (text is null)
        {
            return null;
        }

        if (!MoneyShape().IsMatch(text) || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            errors.Add(new(field, "Enter dollars and cents as a string, such as \"125.50\"."));
            return null;
        }

        if (value > 999_999_999m || (positive && value == 0))
        {
            errors.Add(new(field, positive ? "Enter more than 0.00, and at most 999,999,999.00." : "Enter at most 999,999,999.00."));
            return null;
        }

        return value;
    }

    [GeneratedRegex("^[A-Za-z0-9]{1,10}$")]
    private static partial Regex CodeShape();

    [GeneratedRegex("^[A-Za-z0-9]{2}$")]
    private static partial Regex ModifierShape();

    [GeneratedRegex(@"^\d{5}(-?\d{4})?$")]
    internal static partial Regex ZipShape();

    [GeneratedRegex("^[A-Za-z]{2}$")]
    private static partial Regex StateShape();

    [GeneratedRegex(@"^\d{1,9}(\.\d{1,2})?$")]
    private static partial Regex MoneyShape();
}
