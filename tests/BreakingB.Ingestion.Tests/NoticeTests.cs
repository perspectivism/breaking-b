using System.Net;
using System.Text.Json;
using BreakingB.Admin;
using Xunit;

namespace BreakingB.Ingestion.Tests;

/// <summary>Notices reach the webhooks an Admin registered (ADR 0017, ING-07, ING-14): at least once, for a day at most.</summary>
public sealed class NoticeTests : IAsyncLifetime
{
    private static readonly Uri App = new("https://breaking-b.example.com/");

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _bench = await Bench.CreateAsync();

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task A_notice_goes_to_every_webhook_once_they_all_take_it()
    {
        var at = _bench.Time.GetUtcNow();
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.webhook (address, created_by) VALUES ('https://hooks.example.com/one', 'admin'), ('https://hooks.example.net/two', 'admin');
            INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('ambulance', 'Ambulance fee schedule', true, true) ON CONFLICT DO NOTHING;
            INSERT INTO release.notice (at, kind, dataset_id, message) VALUES (@at, 'held', 'ambulance', 'Synthetic release is held: a column changed.');
            """,
            new { at });

        // The second webhook fails, so the notice is sent again until it takes it.
        using var failing = new Hooks(to => to.Host == "hooks.example.net" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
        using (var sender = new WebhookSender(failing))
        {
            Assert.Equal(["https://hooks.example.net/…: Answered 503."], await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        }

        using var working = new Hooks(_ => HttpStatusCode.OK);
        using (var sender = new WebhookSender(working))
        {
            Assert.Empty(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
            Assert.Empty(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        }

        Assert.Equal(2, working.Sent.Count);
        var body = working.Sent[0].Body;
        Assert.Equal("notice", body.GetProperty("type").GetString());
        Assert.Equal("held", body.GetProperty("kind").GetString());
        Assert.Equal("ambulance", body.GetProperty("dataset").GetString());
        Assert.Equal("https://breaking-b.example.com/admin/releases", body.GetProperty("link").GetString());
    }

    /// <summary>Each kind links to the screen where an Admin acts on it: findings to the releases that have them (ADR 0060).</summary>
    [Theory]
    [InlineData("held", "https://breaking-b.example.com/admin/releases")]
    [InlineData("findings", "https://breaking-b.example.com/admin/releases?show=findings")]
    [InlineData("landing_page", "https://breaking-b.example.com/admin/status")]
    [Trait("Req", "ING-14")]
    public async Task A_notice_links_to_the_screen_that_acts_on_its_kind(string kind, string link)
    {
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.webhook (address, created_by) VALUES ('https://hooks.example.com/one', 'admin');
            INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('ambulance', 'Ambulance fee schedule', true, true) ON CONFLICT DO NOTHING;
            INSERT INTO release.notice (at, kind, dataset_id, message) VALUES (@at, @kind, 'ambulance', 'Synthetic notice.');
            """,
            new { at = _bench.Time.GetUtcNow(), kind });

        using var working = new Hooks(_ => HttpStatusCode.OK);
        using (var sender = new WebhookSender(working))
        {
            Assert.Empty(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        }

        Assert.Equal(link, working.Sent.Single().Body.GetProperty("link").GetString());
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task A_notice_no_webhook_takes_is_given_up_after_a_day()
    {
        await _bench.ExecuteAsync(
            """
            INSERT INTO ops.webhook (address, created_by) VALUES ('https://hooks.example.com/one', 'admin');
            INSERT INTO release.notice (at, kind, message) VALUES (@at, 'landing_page', 'The page moved.');
            """,
            new { at = _bench.Time.GetUtcNow() });
        using var failing = new Hooks(_ => HttpStatusCode.InternalServerError);
        using var sender = new WebhookSender(failing);

        Assert.Single(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        _bench.Time.Advance(TimeSpan.FromDays(2));
        Assert.Single(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        Assert.Empty(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        Assert.Equal(2, failing.Sent.Count);
    }

    [Fact]
    [Trait("Req", "ING-14")]
    public async Task Notices_from_before_any_webhook_are_not_sent()
    {
        await _bench.ExecuteAsync("INSERT INTO release.notice (kind, message) VALUES ('landing_page', 'The page moved.')");
        using var hooks = new Hooks(_ => HttpStatusCode.OK);
        using var sender = new WebhookSender(hooks);

        Assert.Empty(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        await _bench.ExecuteAsync("INSERT INTO ops.webhook (address, created_by) VALUES ('https://hooks.example.com/one', 'admin')");
        Assert.Empty(await _bench.Ingestor.SendNoticesAsync(sender, App, Cancel));
        Assert.Empty(hooks.Sent);
    }

    /// <summary>Records what each webhook would have received, and answers as told.</summary>
    private sealed class Hooks(Func<Uri, HttpStatusCode> answer) : HttpMessageHandler
    {
        public List<(Uri To, JsonElement Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add((request.RequestUri!, JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone()));
            return new HttpResponseMessage(answer(request.RequestUri!));
        }
    }
}
