using System.Net;
using System.Text;
using BreakingB.Admin;
using BreakingB.Api.Hosting;
using BreakingB.Identity;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// Alerts firing in Prometheus become notices Admins see, and go to the webhooks once (OBS-05, ADR 0017). Prometheus is
/// a recorded answer in the shape its alerts endpoint documents; the alerts are synthetic.
/// </summary>
public sealed class AlertNoticesTests(AdminTests.Factory api) : IClassFixture<AdminTests.Factory>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "OBS-05")]
    public async Task Firing_alerts_open_notices_once_and_resolve_when_they_stop()
    {
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM ops.alert;
                DELETE FROM ops.webhook;
                INSERT INTO ops.webhook (address, created_by) VALUES ('https://hooks.example.com/alerts', 'admin');
                """);
        }

        var prometheus = new Prometheus();
        var hooks = new AdminTests.Recorder();
        using var sender = new WebhookSender(hooks);
        using var alerts = Alerts(prometheus, sender);

        prometheus.Answer = Answer(
            Alert("firing", "DataStale", "warning", "A dataset has had no successful check for 3 days.", dataset: "synthetic-alert"),
            Alert("firing", "NoAdmin", "critical", "No Admin assignment remains."),
            Alert("pending", "Latency", "warning", "Pricing one line has taken over twice its target for 15 minutes."),
            Alert("firing", "lowercase", "warning", "Not one of Breaking B's names."),
            Alert("firing", "ErrorRate", "page", "A severity Breaking B does not use."),
            Alert("firing", "JobBacklog", "warning", "A dataset label that is not an ID.", dataset: "Not An ID"));
        Assert.True(await alerts.RunAsync(Cancel));
        Assert.True(await alerts.RunAsync(Cancel));

        // Only the firing alerts in Breaking B's shape, each sent once however often it is read.
        Assert.Equal(
            ["A dataset has had no successful check for 3 days. (alert DataStale)", "No Admin assignment remains. (alert NoAdmin)"],
            hooks.Sent.Select(s => s.Body.GetProperty("text").GetString()).Order(StringComparer.Ordinal));
        var stale = hooks.Sent.Single(s => s.Body.GetProperty("text").GetString()!.Contains("DataStale", StringComparison.Ordinal)).Body;
        Assert.Equal("alert", stale.GetProperty("kind").GetString());
        Assert.Equal("synthetic-alert", stale.GetProperty("dataset").GetString());
        Assert.Equal("https://breaking-b.example.com/admin/status", stale.GetProperty("link").GetString());

        using var admin = api.As("admin-one", Roles.Admin);
        var warnings = await Warnings(admin);
        Assert.Contains("No Admin assignment remains. (alert NoAdmin)", warnings);
        Assert.Contains("A dataset has had no successful check for 3 days. (alert DataStale)", warnings);

        // NoAdmin stops; DataStale keeps firing and is not sent again.
        prometheus.Answer = Answer(Alert("firing", "DataStale", "warning", "A dataset has had no successful check for 3 days.", dataset: "synthetic-alert"));
        Assert.True(await alerts.RunAsync(Cancel));
        Assert.Equal(2, hooks.Sent.Count);
        warnings = await Warnings(admin);
        Assert.DoesNotContain("No Admin assignment remains. (alert NoAdmin)", warnings);
        Assert.Contains("A dataset has had no successful check for 3 days. (alert DataStale)", warnings);

        // It fires again: a new notice, sent again.
        prometheus.Answer = Answer(
            Alert("firing", "DataStale", "warning", "A dataset has had no successful check for 3 days.", dataset: "synthetic-alert"),
            Alert("firing", "NoAdmin", "critical", "No Admin assignment remains."));
        Assert.True(await alerts.RunAsync(Cancel));
        Assert.Equal(3, hooks.Sent.Count);
    }

    [Fact]
    [Trait("Req", "OBS-05")]
    public async Task A_failing_webhook_is_tried_again_without_sending_to_the_others_again()
    {
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM ops.alert;
                DELETE FROM ops.webhook;
                INSERT INTO ops.webhook (address, created_by) VALUES ('https://hooks.example.com/up', 'admin'), ('https://hooks.example.com/down', 'admin');
                """);
        }

        var prometheus = new Prometheus { Answer = Answer(Alert("firing", "NoAdmin", "critical", "No Admin assignment remains.")) };
        var hooks = new Flaky();
        using var sender = new WebhookSender(hooks);
        using var alerts = Alerts(prometheus, sender);

        Assert.True(await alerts.RunAsync(Cancel));
        Assert.True(await alerts.RunAsync(Cancel));
        Assert.Equal(["/down", "/down", "/up"], hooks.Sent.Order(StringComparer.Ordinal));

        // It recovers: it gets the alert once, and nothing is sent after.
        hooks.Down = false;
        Assert.True(await alerts.RunAsync(Cancel));
        Assert.True(await alerts.RunAsync(Cancel));
        Assert.Equal(["/down", "/down", "/down", "/up"], hooks.Sent.Order(StringComparer.Ordinal));
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.alert WHERE sent_at IS NOT NULL"));
            await connection.ExecuteAsync("DELETE FROM ops.webhook");
        }
    }

    [Theory]
    [Trait("Req", "OBS-05")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}")]
    [InlineData(HttpStatusCode.OK, "Not JSON")]
    [InlineData(HttpStatusCode.OK, "[]")]
    [InlineData(HttpStatusCode.OK, """{"status":"success","data":{}}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"success","data":{"alerts":{}}}""")]
    public async Task When_Prometheus_cannot_be_read_nothing_is_resolved(HttpStatusCode status, string body)
    {
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM ops.alert;
                INSERT INTO ops.alert (name, severity, summary, sent_at) VALUES ('Certificate', 'critical', 'The web app''s certificate expires within 14 days.', now());
                """);
        }

        var prometheus = new Prometheus { Status = status, Answer = body };
        using var sender = new WebhookSender(new AdminTests.Recorder());
        using var alerts = Alerts(prometheus, sender);

        // A failure the service logs and retries at its next interval.
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => alerts.RunAsync(Cancel));
        Assert.True(failure is HttpRequestException or System.Text.Json.JsonException, failure.GetType().FullName);
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.alert WHERE resolved_at IS NULL"));
        }
    }

    [Fact]
    [Trait("Req", "OBS-05")]
    public async Task A_Prometheus_that_does_not_answer_leaves_api_running_and_alerts_open()
    {
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync(
                """
                DELETE FROM ops.alert;
                INSERT INTO ops.alert (name, severity, summary, sent_at) VALUES ('Certificate', 'critical', 'The web app''s certificate expires within 14 days.', now());
                """);
        }

        // As HttpClient reports its own timeout: cancelled by a token that is not the service's.
        var prometheus = new Prometheus { Throw = () => new TaskCanceledException("Timed out.", new TimeoutException(), new CancellationToken(canceled: true)) };
        using var sender = new WebhookSender(new AdminTests.Recorder());
        using var alerts = Alerts(prometheus, sender);
        await alerts.StartAsync(Cancel);
        try
        {
            await prometheus.Asked.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
            await Task.Delay(TimeSpan.FromMilliseconds(200), Cancel);
            Assert.False(alerts.ExecuteTask!.IsCompleted);
        }
        finally
        {
            await alerts.StopAsync(CancellationToken.None);
        }

        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.alert WHERE resolved_at IS NULL"));
        }
    }

    [Fact]
    [Trait("Req", "OBS-05")]
    public async Task One_instance_at_a_time_does_the_work()
    {
        var prometheus = new Prometheus { Answer = Answer() };
        using var sender = new WebhookSender(new AdminTests.Recorder());
        using var alerts = Alerts(prometheus, sender);
        await using var other = await api.Database.Source.OpenConnectionAsync(Cancel);
        await other.ExecuteAsync("SELECT pg_advisory_lock(@Lock)", new { AlertNotices.Lock });
        try
        {
            Assert.False(await alerts.RunAsync(Cancel));
        }
        finally
        {
            await other.ExecuteAsync("SELECT pg_advisory_unlock(@Lock)", new { AlertNotices.Lock });
        }

        Assert.True(await alerts.RunAsync(Cancel));
    }

    private AlertNotices Alerts(Prometheus prometheus, WebhookSender sender) =>
        new(
            api.Database.Source,
            sender,
            TimeProvider.System,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Notifications:AppUrl"] = "https://breaking-b.example.com/",
                ["Prometheus:Url"] = "http://prometheus.test:9090/",
            }).Build(),
            NullLogger<AlertNotices>.Instance,
            prometheus);

    private static async Task<IReadOnlyList<string?>> Warnings(HttpClient admin) =>
        [.. (await (await admin.Get("/api/v1/admin/status")).JsonAsync()).GetProperty("warnings").EnumerateArray()
            .Where(w => w.GetProperty("kind").GetString() == "alert").Select(w => w.GetProperty("text").GetString())];

    private static string Alert(string state, string name, string severity, string summary, string? dataset = null) =>
        $$"""
        {"labels":{"alertname":"{{name}}","severity":"{{severity}}"{{(dataset is null ? "" : $",\"dataset\":\"{dataset}\"")}}},
         "annotations":{"summary":"{{summary}}","runbook":"docs/runbooks/x.md"},"state":"{{state}}","activeAt":"2026-12-11T00:00:00Z","value":"1e+00"}
        """;

    private static string Answer(params string[] alerts) => """{"status":"success","data":{"alerts":[""" + string.Join(",", alerts) + "]}}";

    /// <summary>Webhooks at /up and /down; the one at /down fails while <see cref="Down"/>.</summary>
    private sealed class Flaky : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];

        public bool Down { get; set; } = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Sent.Add(path);
            return Task.FromResult(new HttpResponseMessage(path == "/down" && Down ? HttpStatusCode.InternalServerError : HttpStatusCode.NoContent));
        }
    }

    /// <summary>Answers GET /api/v1/alerts as Prometheus documents it.</summary>
    private sealed class Prometheus : HttpMessageHandler
    {
        public string Answer { get; set; } = "{}";

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        /// <summary>What it throws instead of answering, if anything.</summary>
        public Func<Exception>? Throw { get; init; }

        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("http://prometheus.test:9090/api/v1/alerts", request.RequestUri!.ToString());
            Asked.TrySetResult();
            if (Throw is { } failure)
            {
                throw failure();
            }

            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Answer, Encoding.UTF8, "application/json") });
        }
    }
}
