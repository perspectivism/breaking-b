using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BreakingB.Admin;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Writes docs/reference/settings.md from the settings records (ADM-01, DOCS-03): each section's fields, their types,
/// defaults and descriptions, so the reference cannot drift from what the API accepts.
/// </summary>
internal static class SettingsReference
{
    private static readonly (string Key, Type Type)[] Sections =
    [
        (IngestionSettings.Key, typeof(IngestionSettings)),
        (RetentionSettings.Key, typeof(RetentionSettings)),
        (AiSettings.Key, typeof(AiSettings)),
        (CptSettings.Key, typeof(CptSettings)),
    ];

    public static string Render()
    {
        Assert.Equal(SettingsSections.Names, Sections.Select(s => s.Key));
        var text = new StringBuilder();
        text.Append(
            """
            # Settings

            <!-- Generated from the settings records in src/BreakingB.Admin by make docs. Do not edit. -->

            The settings an Admin changes in administration, each section saved whole with `PUT /api/v1/admin/settings/{section}` and checked against the fields below: an unknown field or a value out of range is refused, and nothing changes. Every change is audited with the old and new values. Export and import carry every section; an import never changes `cpt` ([REST API](../api.md#administration)).

            Abbreviations: Centers for Medicare & Medicaid Services (CMS), Model Context Protocol (MCP), Representational State Transfer (REST).

            ## Contents


            """);
        foreach (var (key, _) in Sections)
        {
            text.Append(CultureInfo.InvariantCulture, $"- [{key}](#{key})\n");
        }

        text.Append("- [Related](#related)\n");
        foreach (var (key, type) in Sections)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {key}\n\n{Describe(type)}\n\n| Field | Type | Default | Meaning |\n| --- | --- | --- | --- |\n");
            Rows(text, type, New(type), string.Empty);
        }

        text.Append(
            """

            ## Related

            - [REST API: administration](../api.md#administration)
            - [Data pipeline: settings](../data-pipeline.md#settings)
            - [Data licensing: CPT content](../data-licensing.md#cpt-content)

            """);
        return text.ToString();
    }

    private static void Rows(StringBuilder text, Type type, JsonNode? defaults, string prefix)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            var name = prefix + JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            var value = defaults?[JsonNamingPolicy.CamelCase.ConvertName(property.Name)];
            var nested = Nested(property.PropertyType);
            var map = Map(property.PropertyType);
            var optional = Nullable.GetUnderlyingType(property.PropertyType) is not null
                || Nullability.Create(property).WriteState == NullabilityState.Nullable;
            text.Append(CultureInfo.InvariantCulture, $"| `{name}` | {TypeName(property.PropertyType)}{(optional ? ", optional" : string.Empty)} | {Default(value, nested is not null)} | {Describe(property)} |\n");

            // A missing object's fields, once it is given, take their own defaults.
            if (nested is not null)
            {
                Rows(text, nested, value ?? New(nested), name + ".");
            }
            else if (map is not null)
            {
                Rows(text, map, New(map), name + ".<id>.");
            }
        }
    }

    private static readonly NullabilityInfoContext Nullability = new();

    private static JsonNode? New(Type type) => JsonSerializer.SerializeToNode(Activator.CreateInstance(type), SettingsSections.Strict);

    private static string Describe(MemberInfo member) =>
        member.GetCustomAttribute<DescriptionAttribute>()?.Description
        ?? throw new InvalidOperationException($"Describe {member.DeclaringType?.Name}.{member.Name} with [Description].");

    private static Type? Nested(Type type) =>
        (Nullable.GetUnderlyingType(type) ?? type) is { IsClass: true } t && t != typeof(string) && t.Namespace == typeof(IngestionSettings).Namespace ? t : null;

    private static Type? Map(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>) ? type.GetGenericArguments()[1] : null;

    private static string TypeName(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return (type switch
        {
            _ when type == typeof(bool) => "true or false",
            _ when type == typeof(int) => "whole number",
            _ when type == typeof(decimal) => "number",
            _ when type == typeof(string) => "text",
            _ when type == typeof(TimeSpan) => "duration",
            _ when type == typeof(IReadOnlyList<string>) => "list of text",
            _ when Map(type) is not null => "dataset ID to fields",
            _ when Nested(type) is not null => "fields",
            _ => throw new InvalidOperationException($"Name the type {type.Name}."),
        });
    }

    private static string Default(JsonNode? value, bool nested) => nested
        ? "see below"
        : value is null ? "empty" : $"`{value.ToJsonString()}`";
}
