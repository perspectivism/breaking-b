using System.Collections.Frozen;
using System.Text.Json;

namespace BreakingB.Admin;

/// <summary>One setting's bounds, as data/rules/settings-limits.json states them for the server and the web app alike.</summary>
public sealed record Limit(decimal Min, string Message, decimal? Max = null, bool MinExclusive = false, bool Whole = false)
{
    public bool Allows(decimal value) => AllowsWithin(value) && (!Whole || decimal.Truncate(value) == value);

    /// <summary>Within the bounds, a fraction allowed: a duration the API reads need not be whole hours.</summary>
    public bool AllowsWithin(decimal value) => (MinExclusive ? value > Min : value >= Min) && (Max is not { } max || value <= max);
}

/// <summary>
/// The bounds of the settings an Admin edits (ADM-03, ADM-09, ADM-11). The web app reads the same file, through
/// src/web/src/app/admin/settings-limits.ts, which scripts/build/settings-limits.mjs writes, so both refuse the same values.
/// </summary>
public static class SettingsLimits
{
    public static readonly FrozenDictionary<string, Limit> All = Load();

    public static Limit Of(string name) => All[name];

    /// <summary>The setting's message when the value is out of bounds, or null.</summary>
    public static string? Problem(string name, decimal value) => All[name].Allows(value) ? null : All[name].Message;

    /// <summary>Object IDs as they are kept: trimmed, lower case and each once (Entra compares them without case).</summary>
    public static IReadOnlyList<string> ObjectIds(IReadOnlyList<string> ids) =>
        [.. ids.Select(i => i.Trim().ToLowerInvariant()).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>Why an object ID is not one, or null.</summary>
    public static string? ObjectIdProblem(IEnumerable<string> ids) =>
        ids.FirstOrDefault(i => !Guid.TryParseExact(i, "D", out _)) is { } wrong
            ? $"\"{wrong}\" is not an object ID, which looks like 00000000-0000-0000-0000-000000000000."
            : null;

    private static FrozenDictionary<string, Limit> Load()
    {
        using var stream = typeof(SettingsLimits).Assembly.GetManifestResourceStream("settings-limits.json")
            ?? throw new InvalidOperationException("settings-limits.json is not embedded.");
        return (JsonSerializer.Deserialize<Dictionary<string, Limit>>(stream, SettingsSections.Strict)
            ?? throw new InvalidOperationException("settings-limits.json is empty.")).ToFrozenDictionary(StringComparer.Ordinal);
    }
}
