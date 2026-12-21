using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;

namespace BreakingB.Admin;

/// <summary>
/// The settings an Admin edits, export and import (ADM-01). Each section is a record whose fields are its schema: an
/// unknown field or a value of the wrong type is refused, and each record states its own limits.
/// </summary>
public static class SettingsSections
{
    /// <summary>Settings read strictly, so a misspelled field is an error rather than a silent default.</summary>
    public static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>The sections, in the order the Settings screen shows them.</summary>
    public static readonly IReadOnlyList<string> Names = [IngestionSettings.Key, RetentionSettings.Key, AiSettings.Key, CptSettings.Key];

    /// <summary>The value of a section from JSON, or why it cannot be used.</summary>
    public static (object? Value, string? Problem) Parse(string section, JsonElement json)
    {
        try
        {
            return section switch
            {
                IngestionSettings.Key => Checked(json.Deserialize<IngestionSettings>(Strict)?.Normalized(), s => s.Problem()),
                RetentionSettings.Key => Checked(json.Deserialize<RetentionSettings>(Strict), s => s.Problem()),
                AiSettings.Key => Checked(json.Deserialize<AiSettings>(Strict)?.Normalized(), s => s.Problem()),
                CptSettings.Key => Checked(json.Deserialize<CptSettings>(Strict), s => s.Problem()),
                _ => (null, $"There is no settings section named {section}."),
            };
        }
        catch (JsonException e)
        {
            return (null, $"The {section} settings are not valid: {Plain(e)}");
        }
    }

    /// <summary>Every section, saved or default.</summary>
    public static async Task<IReadOnlyDictionary<string, object>> ReadAllAsync(NpgsqlConnection connection) => new Dictionary<string, object>
    {
        [IngestionSettings.Key] = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key),
        [RetentionSettings.Key] = await Settings.ReadAsync<RetentionSettings>(connection, RetentionSettings.Key),
        [AiSettings.Key] = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key),
        [CptSettings.Key] = await Settings.ReadAsync<CptSettings>(connection, CptSettings.Key),
    };

    private static (object?, string?) Checked<T>(T? value, Func<T, string?> problem)
        where T : class =>
        value is null ? (null, "The settings are empty.") : problem(value) is { } p ? (null, p) : (value, null);

    // The serializer's message without its internal path syntax beyond the field name.
    private static string Plain(JsonException e) => e.Path is { Length: > 2 } path
        ? $"check {path[2..]}."
        : "check the JSON.";
}
