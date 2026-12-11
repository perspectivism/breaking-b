using System.Text.Json;
using BreakingB.Admin;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Writes each log line as JSON with its time, level, category, event and message, and an exception as its types and
/// stack frames only (OBS-07, CPT-07). Framework logs of unhandled exceptions carry the exception, whose message may
/// quote an input; a log line's own message is a template Breaking B or the framework wrote.
/// </summary>
public sealed class SafeJsonFormatter() : ConsoleFormatter(Name)
{
    public new const string Name = "breakingb";

    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = logEntry.Formatter(logEntry.State, null);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("Timestamp", DateTimeOffset.UtcNow);
            json.WriteNumber("EventId", logEntry.EventId.Id);
            json.WriteString("LogLevel", logEntry.LogLevel.ToString());
            json.WriteString("Category", logEntry.Category);
            json.WriteString("Message", message);
            if (logEntry.Exception is { } exception)
            {
                json.WriteString("Exception", Telemetry.Describe(exception));
            }

            json.WriteEndObject();
        }

        textWriter.WriteLine(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
    }
}
