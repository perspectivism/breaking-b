using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BreakingB.Pricing.Contract;

/// <summary>
/// What each typed field accepts, defined once in data/rules/input-shapes.json for the server and the browser
/// (DSN-09). The web app's copy is generated from the same file.
/// </summary>
public static class InputShapes
{
    // Static fields start in the order written: these two first.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly FrozenDictionary<string, Shape> All = Load();

    public static Shape Cbsa { get; } = Get("cbsa");

    public static Shape Ccn { get; } = Get("ccn");

    public static Shape Code { get; } = Get("code");

    public static Shape MipsPercent { get; } = Get("mipsPercent");

    public static Shape Modifier { get; } = Get("modifier");

    public static Shape Money { get; } = Get("money");

    public static Shape Patients { get; } = Get("patients");

    public static Shape RentalMonth { get; } = Get("rentalMonth");

    public static Shape State { get; } = Get("state");

    public static Shape Units { get; } = Get("units");

    public static Shape Zip { get; } = Get("zip");

    private static Shape Get(string name) => All[name];

    private static FrozenDictionary<string, Shape> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("input-shapes.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, Shape>>(stream, Options)!.ToFrozenDictionary();
    }
}

/// <summary>One field's rule: a pattern for text, or bounds for a number.</summary>
/// <param name="Upper">Stored in uppercase, so either case is accepted.</param>
/// <param name="Most">How many a list of them may have.</param>
/// <param name="TooLong">What a paste or drop longer than <paramref name="MaxLength"/> is told.</param>
public sealed record Shape(
    string? Pattern, int? MaxLength, bool Upper, int? Most, decimal? Min, bool MinExclusive, decimal? Max, int? Decimals, string Message, string? TooLong)
{
    private Regex? _regex;

    /// <summary>The value as stored: trimmed, and in uppercase where the field is.</summary>
    public string Normalize(string text) => Upper ? text.Trim().ToUpperInvariant() : text.Trim();

    /// <summary>Whether text, once normalized, has the field's shape.</summary>
    public bool Matches(string text)
    {
        _regex ??= new Regex(Pattern!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return _regex.IsMatch(Normalize(text));
    }

    /// <summary>Whether a number is within the field's bounds and precision.</summary>
    public bool Holds(decimal value) =>
        (Min is not { } min || (MinExclusive ? value > min : value >= min))
        && (Max is not { } max || value <= max)
        && (Decimals is not { } places || decimal.Round(value, places) == value);
}
