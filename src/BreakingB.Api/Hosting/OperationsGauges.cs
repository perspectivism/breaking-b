using System.Diagnostics.Metrics;
using BreakingB.Admin;
using BreakingB.Identity;
using BreakingB.Pricing;
using Dapper;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>
/// The state the dashboards and alerts read from the database (OBS-03, OBS-05), in gauges every <c>api</c> pod reports:
/// jobs, releases, data age, failed checks, rows loaded, the database's size, AI use against its daily limits, AI prices and Admin assignments. Read
/// every <see cref="Every"/> into memory, so a collection costs nothing; ingestion exits after each run and workers scale
/// to zero, so state they leave behind is read here. Labels are dataset IDs, states, reasons and table names only (OBS-07).
/// </summary>
public sealed partial class OperationsGauges : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly NpgsqlDataSource _database;
    private readonly Snapshots _snapshots;
    private readonly RoleDirectory _roles;
    private readonly TimeProvider _clock;
    private readonly ILogger<OperationsGauges> _logger;
    private readonly Uri? _app;
    private State _state = State.Empty;
    private CertificateRead _certificate = new(DateTimeOffset.MinValue, null);

    /// <summary>How often the web app's certificate is read; it is checked against a 14-day warning.</summary>
    public static readonly TimeSpan CertificateEvery = TimeSpan.FromHours(1);

    // The host's meter factory owns the meter, so the gauges end with the host.
    public OperationsGauges(
        NpgsqlDataSource database, Snapshots snapshots, RoleDirectory roles, TimeProvider clock, IMeterFactory meters, IConfiguration configuration, ILogger<OperationsGauges> logger)
    {
        (_database, _snapshots, _roles, _clock, _logger) = (database, snapshots, roles, clock, logger);
        _app = Uri.TryCreate(configuration["Notifications:AppUrl"], UriKind.Absolute, out var app) && app.Scheme == Uri.UriSchemeHttps ? app : null;
        var meter = meters.Create(RateLimits.MeterName);
        meter.CreateObservableGauge("breakingb.jobs", () => Read(s => s.Jobs), "{job}", "Bulk jobs, by state.");
        meter.CreateObservableGauge("breakingb.job.oldest", () => Read(s => s.OldestJobs), "s", "Age of the oldest job in each waiting state.");
        meter.CreateObservableGauge("breakingb.release.state", () => Read(s => s.Releases), "{release}", "Releases, by dataset and state.");
        meter.CreateObservableGauge("breakingb.release.held", () => Read(s => s.Held), "{release}", "Held releases, by dataset, reason and stage.");
        meter.CreateObservableGauge("breakingb.release.held_age", () => Read(s => s.HeldAge), "s", "How long the longest-held release of each dataset has been held.");
        meter.CreateObservableGauge("breakingb.dataset.age", () => Read(s => s.DatasetAge), "s", "Time since each dataset Breaking B may retrieve and checks was last checked successfully.");
        meter.CreateObservableGauge("breakingb.ingest.check_every", () => Read(s => s.CheckEvery), "s", "How often datasets are checked, as the ingestion settings say.");
        meter.CreateObservableGauge("breakingb.ingest.failed_runs", () => Read(s => s.FailedRuns), "{run}", "Checks of each dataset that failed since its last success.");
        meter.CreateObservableGauge("breakingb.ref.rows", () => Read(s => s.Rows), "{row}", "Rows in each reference table, as PostgreSQL estimates them.");
        meter.CreateObservableGauge("breakingb.database.size", () => Read(s => s.DatabaseSize), "By", "Size of Breaking B's database on disk.");
        meter.CreateObservableGauge("breakingb.bundle.published", () => Read(s => s.Published), "{bundle}", "The newest published bundle.");
        meter.CreateObservableGauge("breakingb.ai.daily_used", () => Read(s => s.AiUsed), "{request}", "Web lookup requests and billable searches used today (UTC).");
        meter.CreateObservableGauge("breakingb.ai.daily_limit", () => Read(s => s.AiLimit), "{request}", "Today's web lookup request and search limits.");
        meter.CreateObservableGauge("breakingb.ai.price", () => Read(s => s.AiPrices), "{USD}", "What a model costs: US dollars per million tokens, or per 1,000 web searches; none when the price list has no single price.");
        meter.CreateObservableGauge("breakingb.ai.price_read", () => Read(s => s.AiPricesRead), "s", "When each price was read, in seconds since 1970.");
        meter.CreateObservableGauge("breakingb.ai.evaluation", () => Read(s => s.Evaluations), "1", "Share of cases the latest evaluation run of each set, metric and role passed.");
        meter.CreateObservableGauge("breakingb.admin.assignments", () => Read(s => s.Admins), "{assignment}", "Admin role assignments in Entra; none when they cannot be read.");
        meter.CreateObservableGauge("breakingb.snapshot.bundle", Snapshot, "{bundle}", "The bundle this pod prices with.");
        meter.CreateObservableGauge("breakingb.certificate.expiry", Certificate, "s", "Time until the web app's certificate expires, as its address serves it.");
    }

    private IEnumerable<Measurement<T>> Read<T>(Func<State, IEnumerable<Measurement<T>>> select)
        where T : struct => select(Volatile.Read(ref _state));

    private IEnumerable<Measurement<long>> Snapshot()
    {
        if (_snapshots.Current is { Bundle: { } bundle })
        {
            yield return new Measurement<long>(bundle);
        }
    }

    private IEnumerable<Measurement<long>> Certificate()
    {
        if (Volatile.Read(ref _certificate) is { Seconds: { } seconds })
        {
            yield return new Measurement<long>(seconds);
        }
    }

    /// <summary>
    /// Reads the certificate the web app's public address serves, whoever issued it, and how long it has left. Nothing is
    /// sent over the connection; a certificate that fails validation is still read, so an expired one is reported.
    /// </summary>
    public static async Task<DateTimeOffset?> CertificateExpiresAsync(Uri address, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(address.Host, address.Port, timeout.Token);
        System.Security.Cryptography.X509Certificates.X509Certificate2? served = null;
        await using var tls = new System.Net.Security.SslStream(tcp.GetStream(), false, (_, certificate, _, errors) =>
        {
            served = certificate is null ? null : new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate);
            return errors == System.Net.Security.SslPolicyErrors.None;
        });
        try
        {
            await tls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions { TargetHost = address.Host }, timeout.Token);
        }
        catch (System.Security.Authentication.AuthenticationException)
        {
            // Reported by its expiry below, when it was read.
        }

        using (served)
        {
            return served is null ? null : new DateTimeOffset(served.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, _clock);
        do
        {
            try
            {
                Volatile.Write(ref _state, await ReadAsync(stoppingToken));
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // The last values keep being reported until the database answers again. An exception leaving a
                // background service would stop api; only the type is logged (OBS-07).
                Failed(_logger, e.GetType().Name);
            }

            if (_app is not null && _clock.GetUtcNow() - Volatile.Read(ref _certificate).ReadAt >= CertificateEvery)
            {
                await ReadCertificateAsync(_app, stoppingToken);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ReadCertificateAsync(Uri app, CancellationToken cancellationToken)
    {
        try
        {
            var expires = await CertificateExpiresAsync(app, cancellationToken);
            Volatile.Write(ref _certificate, new CertificateRead(_clock.GetUtcNow(), expires is { } at ? (long)(at - _clock.GetUtcNow()).TotalSeconds : null));
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // Unreachable: no value, so nothing is reported and the alert stays quiet; the error rate shows an outage.
            Volatile.Write(ref _certificate, new CertificateRead(_clock.GetUtcNow(), null));
            Failed(_logger, e.GetType().Name);
        }
    }

    /// <summary>Reads every gauge's values once.</summary>
    public async Task<State> ReadAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        await using var connection = await _database.OpenConnectionAsync(cancellationToken);
        var jobs = (await connection.QueryAsync<(string State, int Count, double? Oldest)>(
            """
            SELECT state, count(*)::int,
              CASE WHEN state IN ('validating', 'review', 'queued', 'running')
                THEN extract(epoch FROM @now - min(coalesce(queued_at, created_at)))::float8 END
            FROM job.job WHERE expires_at > @now GROUP BY state
            """,
            new { now })).ToList();
        var releases = (await connection.QueryAsync<(string Dataset, string State, int Count)>(
            "SELECT dataset_id, status, count(*)::int FROM release.release GROUP BY dataset_id, status")).ToList();
        var held = (await connection.QueryAsync<(string Dataset, string Reason, string Stage, int Count, double Age)>(
            """
            SELECT r.dataset_id, r.held_reason, r.held_stage, count(*)::int,
              extract(epoch FROM @now - min(coalesce(
                (SELECT max(e.at) FROM release.release_event e WHERE e.release_id = r.id AND e.to_status = 'held'), r.created_at)))::float8
            FROM release.release r WHERE r.status = 'held' GROUP BY r.dataset_id, r.held_reason, r.held_stage
            """,
            new { now })).ToList();
        var datasets = (await connection.QueryAsync<(string Dataset, DateTime? CheckedAt, int FailedRuns)>(
            "SELECT id, CASE WHEN may_retrieve THEN checked_at END, failed_runs FROM release.dataset")).ToList();
        var rows = (await connection.QueryAsync<(string Table, double Rows)>(
            """
            SELECT c.relname, greatest(c.reltuples, 0)::float8 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'ref' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
            """)).ToList();
        var size = await connection.QuerySingleAsync<long>("SELECT pg_database_size(current_database())");
        var published = await connection.QuerySingleOrDefaultAsync<long?>("SELECT max(id) FROM release.bundle");
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var (requests, searches) = await connection.QuerySingleAsync<(int, int)>(
            """
            SELECT coalesce((SELECT used FROM ops.ai_window WHERE day = @day), 0),
              coalesce((SELECT sum(coalesce(billable_searches, reserved_searches)) FROM ops.ai_usage
                WHERE window_day = @day AND reserved_searches IS NOT NULL), 0)::int
            """,
            new { day });
        var answers = await connection.ExecuteScalarAsync<int>(BreakingB.Ai.Gate.AnswersToday, new { day });
        var evaluations = (await connection.QueryAsync<(string Set, string Metric, string Role, string Model, int Passed, int Total)>(
            """
            SELECT DISTINCT ON (set_name, metric, role) set_name, metric, role, model, passed, total
            FROM ops.ai_evaluation WHERE total > 0 ORDER BY set_name, metric, role, run_at DESC
            """)).ToList();
        var prices = (await connection.QueryAsync<(string Model, string Kind, double Usd, double ReadAt)>(
            "SELECT model, kind, usd::float8, extract(epoch FROM read_at)::float8 FROM ops.model_price WHERE usd IS NOT NULL")).ToList();
        var ai = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
        var ingestion = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
        var roles = await _roles.ListAsync(cancellationToken);

        return new State(
            [.. jobs.Select(j => Gauge(j.Count, ("state", j.State)))],
            [.. jobs.Where(j => j.Oldest is not null).Select(j => Gauge((long)j.Oldest!.Value, ("state", j.State)))],
            [.. releases.Select(r => Gauge(r.Count, ("dataset", r.Dataset), ("state", r.State)))],
            [.. held.Select(h => Gauge(h.Count, ("dataset", h.Dataset), ("reason", h.Reason), ("stage", h.Stage)))],
            [.. held.GroupBy(h => h.Dataset).Select(g => Gauge((long)g.Max(h => h.Age), ("dataset", g.Key)))],
            [.. datasets.Where(d => d.CheckedAt is not null && !ingestion.For(d.Dataset).Paused)
                .Select(d => Gauge((long)(now - new DateTimeOffset(DateTime.SpecifyKind(d.CheckedAt!.Value, DateTimeKind.Utc))).TotalSeconds, ("dataset", d.Dataset)))],
            [.. datasets.Select(d => Gauge(d.FailedRuns, ("dataset", d.Dataset)))],
            [.. rows.Select(r => Gauge((long)r.Rows, ("table", r.Table)))],
            published is { } bundle ? [new Measurement<long>(bundle)] : [],
            [Gauge(answers, ("kind", "answers")), Gauge(requests, ("kind", "requests")), Gauge(searches, ("kind", "searches"))],
            [Gauge(ai.DailyAnswers, ("kind", "answers")), Gauge(ai.DailyRequests, ("kind", "requests")), Gauge(ai.DailySearches, ("kind", "searches"))],
            roles.Unavailable is null ? [new Measurement<long>(roles.Holders.Count(h => h.Role == Roles.Admin))] : [],
            [new Measurement<long>((long)ingestion.CheckEvery.TotalSeconds)],
            [.. evaluations.Select(e => new Measurement<double>((double)e.Passed / e.Total,
                [new("set", e.Set), new("metric", e.Metric), new("role", e.Role), new("model", e.Model)]))],
            [.. prices.Select(p => new Measurement<double>(p.Usd, [new("model", p.Model), new("type", p.Kind)]))],
            [.. prices.Select(p => Gauge((long)p.ReadAt, ("model", p.Model), ("type", p.Kind)))],
            [new Measurement<long>(size)]);
    }

    private static Measurement<long> Gauge(long value, params (string Key, string Value)[] labels) =>
        new(value, [.. labels.Select(l => new KeyValuePair<string, object?>(l.Key, l.Value))]);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the operations gauges: {Error}.")]
    private static partial void Failed(ILogger logger, string error);

    private sealed record CertificateRead(DateTimeOffset ReadAt, long? Seconds);

    public sealed record State(
        IReadOnlyList<Measurement<long>> Jobs,
        IReadOnlyList<Measurement<long>> OldestJobs,
        IReadOnlyList<Measurement<long>> Releases,
        IReadOnlyList<Measurement<long>> Held,
        IReadOnlyList<Measurement<long>> HeldAge,
        IReadOnlyList<Measurement<long>> DatasetAge,
        IReadOnlyList<Measurement<long>> FailedRuns,
        IReadOnlyList<Measurement<long>> Rows,
        IReadOnlyList<Measurement<long>> Published,
        IReadOnlyList<Measurement<long>> AiUsed,
        IReadOnlyList<Measurement<long>> AiLimit,
        IReadOnlyList<Measurement<long>> Admins,
        IReadOnlyList<Measurement<long>> CheckEvery,
        IReadOnlyList<Measurement<double>> Evaluations,
        IReadOnlyList<Measurement<double>> AiPrices,
        IReadOnlyList<Measurement<long>> AiPricesRead,
        IReadOnlyList<Measurement<long>> DatabaseSize)
    {
        public static readonly State Empty = new([], [], [], [], [], [], [], [], [], [], [], [], [], [], [], [], []);
    }
}
