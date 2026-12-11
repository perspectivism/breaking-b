using System.Text.Json;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using Dapper;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>An alert firing in Prometheus, as Breaking B keeps it: its name, dataset, severity and the rule's summary.</summary>
public sealed record FiringAlert(string Name, string? Dataset, string Severity, string Summary);

/// <summary>
/// Reads the alerts firing in Prometheus (OBS-05) and keeps them as notices Admins see on the Status page, sending each
/// to the registered webhooks when it opens (ADR 0017): at least once to each webhook that answers within a day while the
/// alert fires; never after it resolves. Several instances may run it; one at a time
/// does the work, under a database lock. Prometheus is in the same release and never exposed (OBS-04).
/// </summary>
public sealed partial class AlertNotices : BackgroundService
{
    /// <summary>How often Prometheus is asked (design value).</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    /// <summary>Resolved alerts are kept this long for the record (design value).</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(90);

    /// <summary>The session lock one instance holds while it reads and sends alerts.</summary>
    public const long Lock = 0x6272_6b62_616c_7274; // "brkbalrt"
    private const int MostBytes = 1 << 20;
    private static readonly HashSet<string> Severities = new(StringComparer.Ordinal) { "critical", "info", "warning" };

    private readonly NpgsqlDataSource _database;
    private readonly WebhookSender _webhooks;
    private readonly TimeProvider _clock;
    private readonly ILogger<AlertNotices> _logger;
    private readonly HttpClient _prometheus;
    private readonly Uri? _app;

    public AlertNotices(
        NpgsqlDataSource database, WebhookSender webhooks, TimeProvider clock, IConfiguration configuration, ILogger<AlertNotices> logger, HttpMessageHandler? handler = null)
    {
        (_database, _webhooks, _clock, _logger) = (database, webhooks, clock, logger);
        var url = new Uri(configuration["Prometheus:Url"] ?? throw new InvalidOperationException("Prometheus:Url is not set."), UriKind.Absolute);
        _prometheus = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = url,
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = MostBytes,
        };
        _app = Uri.TryCreate(configuration["Notifications:AppUrl"], UriKind.Absolute, out var app) && app.Scheme == Uri.UriSchemeHttps ? app : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // Any failure, a timeout included, waits for the next round: an exception leaving a background service
                // would stop api, and pricing never depends on Prometheus. Only the type is logged (OBS-07).
                Failed(_logger, e.GetType().Name);
            }

            await Task.Delay(Every, _clock, stoppingToken);
        }
    }

    /// <summary>One round: reads the firing alerts, opens and resolves notices, and sends new ones. False if another instance has the lock.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var firing = await FiringAsync(cancellationToken);
        await using var connection = await _database.OpenConnectionAsync(cancellationToken);
        if (!await connection.QuerySingleAsync<bool>("SELECT pg_try_advisory_lock(@Lock)", new { Lock }))
        {
            return false;
        }

        try
        {
            await RecordAsync(connection, firing);
            await SendAsync(connection, cancellationToken);
            await connection.ExecuteAsync(
                "DELETE FROM ops.alert WHERE resolved_at < @before", new { before = _clock.GetUtcNow() - Kept });
            return true;
        }
        finally
        {
            await connection.ExecuteAsync("SELECT pg_advisory_unlock(@Lock)", new { Lock });
        }
    }

    /// <summary>The firing alerts Prometheus reports; any that do not look like Breaking B's own are left out.</summary>
    public async Task<IReadOnlyList<FiringAlert>> FiringAsync(CancellationToken cancellationToken)
    {
        using var response = await _prometheus.GetAsync("api/v1/alerts", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        var alerts = new Dictionary<(string, string?), FiringAlert>();
        // A body of another shape is a failed read, like an error status: nothing is resolved on it.
        if (document.RootElement is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("alerts", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Prometheus answered without a list of alerts.");
        }

        foreach (var alert in list.EnumerateArray())
        {
            if (Read(alert) is { } one)
            {
                alerts.TryAdd((one.Name, one.Dataset), one);
            }
        }

        return [.. alerts.Values];
    }

    private static FiringAlert? Read(JsonElement alert)
    {
        if (Text(alert, "state") != "firing" || !alert.TryGetProperty("labels", out var labels) || !alert.TryGetProperty("annotations", out var annotations))
        {
            return null;
        }

        var name = Text(labels, "alertname");
        var dataset = Text(labels, "dataset");
        var severity = Text(labels, "severity");
        var summary = Text(annotations, "summary");
        return name is not null && AlertName().IsMatch(name) && (dataset is null || DatasetId().IsMatch(dataset))
            && severity is not null && Severities.Contains(severity) && summary is { Length: > 0 and <= 200 }
            ? new FiringAlert(name, dataset, severity, summary)
            : null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task RecordAsync(NpgsqlConnection connection, IReadOnlyList<FiringAlert> firing)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        var names = firing.Select(a => a.Name).ToArray();
        var datasets = firing.Select(a => a.Dataset ?? string.Empty).ToArray();
        await connection.ExecuteAsync(
            """
            UPDATE ops.alert SET resolved_at = now()
            WHERE resolved_at IS NULL AND (name, coalesce(dataset, '')) NOT IN (SELECT * FROM unnest(@names::text[], @datasets::text[]))
            """,
            new { names, datasets }, transaction);
        await connection.ExecuteAsync(
            """
            INSERT INTO ops.alert (name, dataset, severity, summary)
            SELECT n, nullif(d, ''), s, m FROM unnest(@names::text[], @datasets::text[], @severities::text[], @summaries::text[]) AS f(n, d, s, m)
            ON CONFLICT (name, coalesce(dataset, '')) WHERE resolved_at IS NULL DO NOTHING
            """,
            new { names, datasets, severities = firing.Select(a => a.Severity).ToArray(), summaries = firing.Select(a => a.Summary).ToArray() },
            transaction);
        await transaction.CommitAsync();
    }

    private async Task SendAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var webhooks = await Webhooks.TargetsAsync(connection);
        if (webhooks.Count == 0)
        {
            // As for other notices: none from before the first webhook is sent later.
            await connection.ExecuteAsync("UPDATE ops.alert SET sent_at = now() WHERE sent_at IS NULL");
            return;
        }

        var unsent = await connection.QueryAsync<(long Id, string Name, string? Dataset, string Summary, DateTime StartedAt)>(
            "SELECT id, name, dataset, summary, started_at FROM ops.alert WHERE sent_at IS NULL AND resolved_at IS NULL ORDER BY id LIMIT 100");
        var link = _app is null ? null : new Uri(_app, "admin/status");
        foreach (var (id, name, dataset, summary, startedAt) in unsent)
        {
            var at = new DateTimeOffset(DateTime.SpecifyKind(startedAt, DateTimeKind.Utc));
            var reached = (await connection.QueryAsync<Guid>("SELECT webhook_id FROM ops.alert_delivery WHERE alert_id = @id", new { id })).ToHashSet();
            foreach (var webhook in webhooks.Where(w => !reached.Contains(w.Id)))
            {
                var (delivered, _) = await _webhooks.SendAsync(webhook.Address, new WebhookEvent("notice", "alert", dataset, Message(name, summary), at, link), cancellationToken);
                if (delivered)
                {
                    // A webhook removed meanwhile has no row to point at, and needs none.
                    await connection.ExecuteAsync(
                        "INSERT INTO ops.alert_delivery (alert_id, webhook_id) SELECT @id, id FROM ops.webhook WHERE id = @webhook ON CONFLICT DO NOTHING",
                        new { id, webhook = webhook.Id });
                    reached.Add(webhook.Id);
                }
            }

            if (webhooks.All(w => reached.Contains(w.Id)) || _clock.GetUtcNow() - at > TimeSpan.FromDays(1))
            {
                await connection.ExecuteAsync("UPDATE ops.alert SET sent_at = now() WHERE id = @id", new { id });
            }
        }
    }

    /// <summary>The notice text, as the Status page shows it too: the rule's summary and the alert's name.</summary>
    public static string Message(string name, string summary) => $"{summary} (alert {name})";

    public override void Dispose()
    {
        _prometheus.Dispose();
        base.Dispose();
    }

    [GeneratedRegex("^[A-Z][A-Za-z]{1,63}$")]
    private static partial Regex AlertName();

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex DatasetId();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the alerts: {Error}.")]
    private static partial void Failed(ILogger logger, string error);
}
