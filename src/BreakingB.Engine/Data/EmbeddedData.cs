using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BreakingB.Engine;

internal static class EmbeddedData
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static T Read<T>(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<T>(stream, Options)!;
    }
}

/// <summary>An official document.</summary>
/// <param name="Retrieved">The day it was read.</param>
public sealed record OfficialSource(string Title, Uri Url, DateOnly Retrieved);
