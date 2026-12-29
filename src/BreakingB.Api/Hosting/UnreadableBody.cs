using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Pricing.Contract;

namespace BreakingB.Api.Hosting;

/// <summary>
/// What to say of a body whose JSON does not fit the contract (API-03, MCP-01): the field, and how such values are written.
/// Only where the value is, never the value itself, which may identify a patient.
/// </summary>
internal static partial class UnreadableBody
{
    private const string Form = "Its value has the wrong type or form. Amounts are text, such as \"400.00\"; dates are text as YYYY-MM-DD; lists are in brackets.";

    /// <summary>Of a null or a NUL character, which <see cref="RequestNulls"/> refuses.</summary>
    public const string NoValue = "It needs a value: null and the character NUL are not accepted.";

    public static FieldError Explain(JsonException exception)
    {
        var path = exception.Path is ['$', '.', .. var inside] ? inside : string.Empty;
        return exception.Data[RequestNulls.Field] is string field
            ? new(path.Length == 0 ? field : $"{path}.{field}", NoValue)
            : new(path.Length == 0 ? "request" : path, Form);
    }

    /// <summary>
    /// The same for a tool's arguments, which are read one by one: the exception's path starts inside the argument, so the
    /// argument is the only one that has something there.
    /// </summary>
    public static FieldError Explain(JsonException exception, IEnumerable<KeyValuePair<string, JsonElement>> arguments)
    {
        var path = exception.Path is ['$', .. var inside] ? inside : string.Empty;
        var holding = arguments.Where(a => Holds(a.Value, path)).Select(a => a.Key).ToList();
        if (exception.Data[RequestNulls.Field] is string field)
        {
            return new(holding is [var one] ? $"{one}{path}.{field}" : field, NoValue);
        }

        return new(holding is [var only] ? only + path : "request", Form);
    }

    private static bool Holds(JsonElement value, string path)
    {
        if (path.Length == 0)
        {
            return value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object);
        }

        foreach (Match part in PathPart().Matches(path))
        {
            var found = part.Groups["index"] is { Success: true } index
                ? value.ValueKind == JsonValueKind.Array && int.TryParse(index.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < value.GetArrayLength() ? value[i] : (JsonElement?)null
                : value.ValueKind == JsonValueKind.Object && value.TryGetProperty(part.Groups["name"].ValueSpan, out var member) ? member : null;
            if (found is not { } next)
            {
                return false;
            }

            value = next;
        }

        return true;
    }

    [GeneratedRegex(@"\[(?<index>\d+)\]|\.(?<name>\w+)")]
    private static partial Regex PathPart();

    /// <summary>Adds the field to the problem details of a body that could not be read.</summary>
    public static void Describe(ProblemDetailsContext context)
    {
        if (context.Exception is BadHttpRequestException { InnerException: JsonException unreadable })
        {
            var error = Explain(unreadable);
            context.ProblemDetails.Title = "The request is not valid";
            context.ProblemDetails.Type = "/problems/invalid-request";
            context.ProblemDetails.Detail = $"{error.Field}: {error.Message}";
            context.ProblemDetails.Extensions["errors"] = new[] { error };
        }
        else if (context.Exception is BadHttpRequestException && context.HttpContext.Request is { ContentLength: null or 0 } request && !HttpMethods.IsGet(request.Method))
        {
            context.ProblemDetails.Title = "The request is not valid";
            context.ProblemDetails.Type = "/problems/invalid-request";
            context.ProblemDetails.Detail = "The request has no body. Send it as JSON.";
        }
    }
}
