using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace BreakingB.Api.Hosting;

/// <summary>
/// What a request may hold where its contract has no null (API-03). Many programs write null for a field with nothing in
/// it, so null for a field that has a default reads as leaving the field out. A null inside a list, or in a field without a
/// default, and the character NUL, which the database cannot store, are the caller's errors, named by field.
/// </summary>
internal static class RequestNulls
{
    /// <summary>The key a <see cref="JsonException"/> from here names its field under, below the object it was found in.</summary>
    public const string Field = "field";

    public static void Refuse(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object || type.Type.Namespace?.StartsWith("BreakingB.", StringComparison.Ordinal) != true)
        {
            return;
        }

        var nullability = new NullabilityInfoContext();
        var checks = new List<(string Name, Func<object, object?> Get, bool Nullable, bool NullableItems)>();
        foreach (var property in type.Properties)
        {
            if (property is not { Get: { } get, AttributeProvider: PropertyInfo member } || member.PropertyType.IsValueType)
            {
                continue;
            }

            var info = nullability.Create(member);
            var nullable = info.ReadState != NullabilityState.NotNull;
            checks.Add((property.Name, get, nullable, info.GenericTypeArguments is not [.., var item] || item.ReadState != NullabilityState.NotNull || item.Type.IsValueType));
            if (!nullable && property.Set is { } set)
            {
                property.Set = (body, value) =>
                {
                    if (value is not null)
                    {
                        set(body, value);
                    }
                };
            }
        }

        var read = type.OnDeserialized;
        type.OnDeserialized = body =>
        {
            read?.Invoke(body);
            foreach (var (name, get, nullable, nullableItems) in checks)
            {
                Check(name, get(body), nullable, nullableItems);
            }
        };
    }

    /// <summary>What a tool's argument holds that it may not, or null: the tools take their arguments one by one.</summary>
    public static string? Problem(string name, JsonElement argument) => argument.ValueKind switch
    {
        JsonValueKind.String when argument.GetString()!.Contains('\0', StringComparison.Ordinal) => name,
        JsonValueKind.Array => argument.EnumerateArray()
            .Select((item, i) => item.ValueKind == JsonValueKind.Null ? $"{name}[{i}]" : Problem($"{name}[{i}]", item)).FirstOrDefault(p => p is not null),
        _ => null,
    };

    private static void Check(string name, object? value, bool nullable, bool nullableItems)
    {
        if ((value is null && !nullable) || (value is string text && text.Contains('\0', StringComparison.Ordinal)))
        {
            throw Unreadable(name);
        }

        if (value is IDictionary or string or not IEnumerable)
        {
            return;
        }

        var i = 0;
        foreach (var item in (IEnumerable)value)
        {
            if ((item is null && !nullableItems) || (item is string word && word.Contains('\0', StringComparison.Ordinal)))
            {
                throw Unreadable($"{name}[{i}]");
            }

            i++;
        }
    }

    private static JsonException Unreadable(string field) => new("A value the contract does not take.") { Data = { [Field] = field } };
}
