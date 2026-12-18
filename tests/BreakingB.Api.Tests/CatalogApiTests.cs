using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BreakingB.Identity;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>The catalog, loads with their idempotency keys, sources, glossary and rule coverage (ING-23, API-03, TST-10).</summary>
public sealed class CatalogApiTests(CatalogApiTests.Factory api) : IClassFixture<CatalogApiTests.Factory>
{
    private static readonly string[] Evidence = ["verified", "unverified", "licensedTier"];
    private static readonly string[] RangeFields = ["from", "to"];
    private static readonly string[] StatusFields = ["status", "reason"];

    private static readonly Guid Artifact = Guid.Parse("00000000-0000-7000-8000-000000000003");

    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "API-01")]
    public async Task Catalog_lists_releases_with_their_status()
    {
        var listed = await api.ReleaseAsync("Listed", 2021);
        var catalog = await (await api.As("reader").Get("/api/v1/catalog?dataset=ambulance&year=2021")).JsonAsync();
        var item = Assert.Single(catalog.GetProperty("items").EnumerateArray());
        Assert.Equal(listed, item.GetProperty("releaseId").GetGuid());
        Assert.Equal("availableToLoad", item.GetProperty("status").GetString());
        Assert.Equal("Listed", item.GetProperty("name").GetString());
        Assert.Equal(1, item.GetProperty("revision").GetInt32());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("publishedOn").ValueKind);
        Assert.Equal([listed], item.GetProperty("load").EnumerateArray().Select(r => r.GetGuid()));
        Assert.Equal(JsonValueKind.Array, catalog.GetProperty("ready").ValueKind);

        // Load all of a year asks for every release of the year listed, in one request (ADR 0045).
        var year = Assert.Single(catalog.GetProperty("years").EnumerateArray());
        Assert.Equal(2021, year.GetProperty("year").GetInt32());
        Assert.Equal([listed], year.GetProperty("load").EnumerateArray().Select(r => r.GetGuid()));
    }

    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "API-03")]
    public async Task Load_is_accepted_and_followed()
    {
        var client = api.As("loader");
        var response = await client.Post("/api/v1/catalog/loads", new { releaseIds = new[] { await api.ReleaseAsync("Followed", 2025) } });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("5", Assert.Single(response.Headers.GetValues("Retry-After")));
        var location = response.Headers.Location!.ToString();
        Assert.StartsWith("/api/v1/catalog/loads/", location, StringComparison.Ordinal);
        var body = await response.JsonAsync();
        Assert.Equal("loading", body.GetProperty("status").GetString());

        var followed = await (await client.Get(location)).JsonAsync();
        Assert.Equal(body.GetProperty("id").GetGuid(), followed.GetProperty("id").GetGuid());

        // Someone else cannot see it; an Admin can.
        Assert.Equal(HttpStatusCode.NotFound, (await api.As("stranger").Get(location)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.As("admin", Roles.Admin).Get(location)).StatusCode);
    }

    // Load all of a year names the year, not its releases, so a year of more than the 50 a request may name loads in
    // one request (ADR 0045). Synthetic releases.
    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "API-03")]
    public async Task Load_all_of_a_year_asks_for_every_release_of_it_in_one_request()
    {
        var listed = new List<Guid>();
        for (var i = 1; i <= 55; i++)
        {
            listed.Add(await api.ReleaseAsync($"Whole year {i}", 2018));
        }

        var client = api.As("year-loader");
        var response = await client.Post("/api/v1/catalog/loads", new { year = 2018 });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var asked = (await response.JsonAsync()).GetProperty("releases").EnumerateArray().Select(r => r.GetProperty("releaseId").GetGuid());
        Assert.Equal(listed.Order(), asked.Order());

        // Someone else asking for the same year joins the releases already loading.
        var joined = await (await api.As("second-loader").Post("/api/v1/catalog/loads", new { year = 2018 })).JsonAsync();
        Assert.Equal(listed.Order(), joined.GetProperty("releases").EnumerateArray().Select(r => r.GetProperty("releaseId").GetGuid()).Order());

        // Releases or a year, not both nor neither; a year with nothing left to load, and more than 50 releases, are refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/v1/catalog/loads", new { releaseIds = listed.Take(1), year = 2018 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/v1/catalog/loads", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/v1/catalog/loads", new { year = 1990 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/v1/catalog/loads", new { releaseIds = listed.Take(51) })).StatusCode);
    }

    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "IAM-02")]
    public async Task Application_may_load_only_when_an_admin_enabled_it()
    {
        var load = await (await api.As("some-app", Roles.ApiClient).Post("/api/v1/catalog/loads", new { releaseIds = new[] { await api.ReleaseAsync("Refused", 2025) } })).JsonAsync();
        var release = Assert.Single(load.GetProperty("releases").EnumerateArray());
        Assert.Equal(["refused", "notPermitted"], StatusFields.Select(p => release.GetProperty(p).GetString()));
    }

    // Loading covers an Admin's retry and a load stalled mid-pipeline: a caller without the rights joins the first
    // and is refused the second, and never adds a load command to either.
    [Fact]
    [Trait("Req", "ING-23")]
    [Trait("Req", "IAM-02")]
    public async Task Caller_without_rights_joins_an_admins_work_and_adds_none()
    {
        var (retried, stalled) = (await api.ReleaseAsync("Admin retry", 2025), await api.ReleaseAsync("Stalled", 2025));
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync("INSERT INTO ops.release_command (release_id, action, requested_by) VALUES (@retried, 'retry', 'an-admin')", new { retried });
            await connection.ExecuteAsync("UPDATE release.release SET status = 'parsed' WHERE id = @stalled", new { stalled });
        }

        var load = await (await api.As("no-rights-app", Roles.ApiClient).Post("/api/v1/catalog/loads", new { releaseIds = new[] { retried, stalled } })).JsonAsync();

        var byRelease = load.GetProperty("releases").EnumerateArray().ToDictionary(r => r.GetProperty("releaseId").GetGuid(), r => (r.GetProperty("status").GetString(), r.GetProperty("reason").GetString()));
        Assert.Equal(("loading", null), byRelease[retried]);
        Assert.Equal(("refused", "notPermitted"), byRelease[stalled]);
        await using var check = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        Assert.Equal(0, await check.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.release_command WHERE action = 'load' AND release_id IN (@retried, @stalled)", new { retried, stalled }));

        // An Admin resumes the stalled one.
        var resumed = await (await api.As("resuming-admin", Roles.Admin).Post("/api/v1/catalog/loads", new { releaseIds = new[] { stalled } })).JsonAsync();
        Assert.Equal("loading", Assert.Single(resumed.GetProperty("releases").EnumerateArray()).GetProperty("status").GetString());
        Assert.Equal(1, await check.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.release_command WHERE action = 'load' AND release_id = @stalled", new { stalled }));
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task A_refused_request_frees_its_key()
    {
        var client = api.As("freed-key");
        var key = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await PostWithKeyAsync(client, key, new { year = 1951 })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await PostWithKeyAsync(client, key, await api.ReleaseAsync("After a refusal", 2025))).StatusCode);
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task Identical_retry_returns_the_same_load_and_a_changed_one_is_refused()
    {
        var client = api.As("retrier");
        var key = Guid.NewGuid().ToString();
        var (one, two) = (await api.ReleaseAsync("Retried", 2025), await api.ReleaseAsync("Changed", 2025));
        var first = await PostWithKeyAsync(client, key, one);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var retry = await PostWithKeyAsync(client, key, one);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(first.Headers.Location, retry.Headers.Location);
        Assert.Equal((await first.JsonAsync()).GetProperty("id").GetGuid(), (await retry.JsonAsync()).GetProperty("id").GetGuid());

        var changed = await PostWithKeyAsync(client, key, two);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, changed.StatusCode);
        Assert.Equal("/problems/key-reused", (await changed.JsonAsync()).GetProperty("type").GetString());

        // A key belongs to the identity that sent it.
        Assert.Equal(HttpStatusCode.Accepted, (await PostWithKeyAsync(api.As("another"), key, two)).StatusCode);
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task Retry_of_a_year_returns_the_same_load_once_nothing_is_left_to_load()
    {
        var client = api.As("year-retrier");
        var key = Guid.NewGuid().ToString();
        var release = await api.ReleaseAsync("Retried year", 2017);
        var first = await PostWithKeyAsync(client, key, new { year = 2017 });
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            // Loaded: the year has nothing left to load or join.
            await connection.ExecuteAsync("UPDATE release.release SET status = 'published', published_at = now(), service_dates = '[2017-01-01,2018-01-01)' WHERE id = @release", new { release });
        }

        var retry = await PostWithKeyAsync(client, key, new { year = 2017 });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(first.Headers.Location, retry.Headers.Location);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/v1/catalog/loads", new { year = 2017 })).StatusCode);
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task Key_whose_first_request_is_in_progress_gets_409()
    {
        var key = Guid.NewGuid().ToString();
        var waited = await api.ReleaseAsync("Waited", 2025);
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            // As the first request would have left it while still arriving.
            await connection.ExecuteAsync(
                "INSERT INTO ops.idempotency_key (identity, key, fingerprint, attempt, lease_until, expires_at) VALUES ('waiter', @key, @fingerprint, uuidv7(), now() + interval '5 minutes', now() + interval '1 day')",
                new { key, fingerprint = Hosting.IdempotencyKeys.Fingerprint("POST", "/api/v1/catalog/loads", JsonSerializer.SerializeToUtf8Bytes(new[] { waited })) });
        }

        var response = await PostWithKeyAsync(api.As("waiter"), key, waited);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.InRange(int.Parse(Assert.Single(response.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture), 1, 300);

        // Once its lease runs out, as after a dropped upload, the next attempt proceeds.
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync("UPDATE ops.idempotency_key SET lease_until = now() - interval '1 second' WHERE identity = 'waiter' AND key = @key", new { key });
        }

        Assert.Equal(HttpStatusCode.Accepted, (await PostWithKeyAsync(api.As("waiter"), key, waited)).StatusCode);
    }

    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "ING-23")]
    public async Task A_stalled_load_request_whose_key_a_retry_took_gets_409_and_the_retry_keeps_the_key()
    {
        var key = Guid.NewGuid().ToString();
        var release = await api.ReleaseAsync("Taken over", 2016);
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);

        // The first request stalls after claiming the key, until its reservation lapses and a retry takes the key.
        string? attempt;
        Task<HttpResponseMessage> first, retry;
        await using (var hold = await connection.BeginTransactionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync("LOCK TABLE ops.load_request IN ACCESS EXCLUSIVE MODE", transaction: hold);
            first = PostWithKeyAsync(api.As("staller"), key, release);
            attempt = await KeyAttemptAsync(key, null);
            await using (var other = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
            {
                await other.ExecuteAsync("UPDATE ops.idempotency_key SET lease_until = now() - interval '1 second' WHERE identity = 'staller' AND key = @key", new { key });
            }

            retry = PostWithKeyAsync(api.As("staller"), key, release);
            await KeyAttemptAsync(key, attempt);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await first).StatusCode);
        var kept = await retry;
        Assert.Equal(HttpStatusCode.Accepted, kept.StatusCode);
        var again = await PostWithKeyAsync(api.As("staller"), key, release);
        Assert.Equal((HttpStatusCode.OK, kept.Headers.Location), (again.StatusCode, again.Headers.Location));
    }

    [Fact]
    [Trait("Req", "API-03")]
    public async Task A_retry_whose_key_is_released_while_it_reads_it_proceeds()
    {
        var key = Guid.NewGuid().ToString();
        var release = await api.ReleaseAsync("Released meanwhile", 2015);
        await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
        await connection.ExecuteAsync(
            "INSERT INTO ops.idempotency_key (identity, key, fingerprint, attempt, lease_until, expires_at) VALUES ('releaser', @key, @fingerprint, uuidv7(), now() + interval '5 minutes', now() + interval '1 day')",
            new { key, fingerprint = Hosting.IdempotencyKeys.Fingerprint("POST", "/api/v1/catalog/loads", JsonSerializer.SerializeToUtf8Bytes(new[] { release })) });

        // The retry finds the first request's reservation, and the first request releases it before the retry reads it.
        Task<HttpResponseMessage> retry;
        await using (var first = await connection.BeginTransactionAsync(Http.Cancel))
        {
            await connection.ExecuteAsync("SELECT FROM ops.idempotency_key WHERE identity = 'releaser' AND key = @key FOR UPDATE", new { key }, first);
            retry = PostWithKeyAsync(api.As("releaser"), key, release);
            await using (var watcher = await api.Database.Source.OpenConnectionAsync(Http.Cancel))
            {
                for (var tries = 0; await watcher.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0; tries++)
                {
                    Assert.True(tries < 200, "The retry never waited for the key.");
                    await Task.Delay(50, Http.Cancel);
                }
            }

            await connection.ExecuteAsync("DELETE FROM ops.idempotency_key WHERE identity = 'releaser' AND key = @key", new { key }, first);
            await first.CommitAsync(Http.Cancel);
        }

        Assert.Equal(HttpStatusCode.Accepted, (await retry).StatusCode);
    }

    /// <summary>Waits until the key is held by an attempt other than <paramref name="other"/>, and returns it.</summary>
    private async Task<string> KeyAttemptAsync(string key, string? other)
    {
        for (var tries = 0; tries < 200; tries++)
        {
            await using var connection = await api.Database.Source.OpenConnectionAsync(Http.Cancel);
            if (await connection.ExecuteScalarAsync<string?>("SELECT attempt::text FROM ops.idempotency_key WHERE identity = 'staller' AND key = @key", new { key }) is { } attempt
                && attempt != other)
            {
                return attempt;
            }

            await Task.Delay(50, Http.Cancel);
        }

        throw new TimeoutException("The request never claimed the key.");
    }

    [Fact]
    [Trait("Req", "EXP-03")]
    public async Task Source_names_its_file_and_checksum()
    {
        var source = await (await api.As("reader").Get($"/api/v1/sources/{Artifact}")).JsonAsync();
        Assert.Equal("CMS", source.GetProperty("publisher").GetString());
        Assert.Equal("file.zip", source.GetProperty("file").GetString());
        Assert.Equal(new string('a', 64), source.GetProperty("sha256").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await api.As("reader").Get($"/api/v1/sources/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    [Trait("Req", "TST-10")]
    public async Task Rule_coverage_lists_every_rule_with_its_evidence()
    {
        var coverage = await (await api.As("reader").Get("/api/v1/rule-coverage")).JsonAsync();
        var rules = coverage.GetProperty("rules").EnumerateArray().ToList();
        Assert.Equal(Engine.RuleCatalog.All.Count, rules.Count);
        Assert.All(rules, r => Assert.Contains(r.GetProperty("evidence").GetString(), Evidence));
        var dmepos = await (await api.As("reader").Get("/api/v1/rule-coverage?paymentSystem=dmepos")).JsonAsync();
        Assert.All(dmepos.GetProperty("rules").EnumerateArray(), r => Assert.Equal("dmepos", r.GetProperty("system").GetString()));
    }

    [Fact]
    [Trait("Req", "GLOS-02")]
    public async Task Glossary_finds_a_term_by_its_abbreviation_or_name()
    {
        var all = await (await api.As("reader").Get("/api/v1/glossary")).JsonAsync();
        var first = all.GetProperty("items")[0];
        var term = first.GetProperty("term").GetString()!;
        var found = await (await api.As("reader").Get($"/api/v1/glossary?term={Uri.EscapeDataString(term.ToLowerInvariant())}")).JsonAsync();
        Assert.Equal(term, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("term").GetString());
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public async Task Datasets_list_the_releases_and_their_pricing_dates()
    {
        var datasets = await (await api.As("reader").Get("/api/v1/datasets")).JsonAsync();
        Assert.Equal("1", datasets.GetProperty("bundleId").GetString());
        var drugs = Assert.Single(datasets.GetProperty("items").EnumerateArray(), d => d.GetProperty("dataset").GetString() == "part-b-drugs");
        var dates = Assert.Single(Assert.Single(drugs.GetProperty("releases").EnumerateArray()).GetProperty("pricingDates").EnumerateArray());
        Assert.Equal(["2026-01-01", "2026-09-30"], RangeFields.Select(p => dates.GetProperty(p).GetString()));
    }

    [Fact]
    [Trait("Req", "CPT-01")]
    public async Task Cpt_content_is_off()
    {
        var status = await (await api.As("reader").Get("/api/v1/cpt-status")).JsonAsync();
        Assert.Equal("none", status.GetProperty("mode").GetString());
        Assert.Empty(status.GetProperty("channels").EnumerateArray());
    }

    [Fact]
    [Trait("Req", "WS-07")]
    public async Task Account_names_the_caller_and_its_roles()
    {
        var account = await (await api.As("account-reader", Roles.Admin, Roles.User).Get("/api/v1/account")).JsonAsync();
        Assert.Equal("account-reader", account.GetProperty("id").GetString());
        Assert.Equal([Roles.Admin, Roles.User], account.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    private static Task<HttpResponseMessage> PostWithKeyAsync(HttpClient client, string key, Guid release) =>
        PostWithKeyAsync(client, key, new { releaseIds = new[] { release } });

    private static Task<HttpResponseMessage> PostWithKeyAsync(HttpClient client, string key, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/catalog/loads", UriKind.Relative))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request, Http.Cancel);
    }

    public sealed class Factory : ApiFactory
    {
        /// <summary>A release the publisher lists and nobody has loaded.</summary>
        public async Task<Guid> ReleaseAsync(string name, int year)
        {
            await using var connection = await Database.Source.OpenConnectionAsync();
            return await connection.ExecuteScalarAsync<Guid>(
                "INSERT INTO release.release (dataset_id, name, year, landing_url, link) VALUES ('ambulance', @name, @year, 'https://www.cms.gov/a', @link) RETURNING id",
                new { name, year, link = $"https://www.cms.gov/{name}.zip" });
        }

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await using var connection = await Database.Source.OpenConnectionAsync();
            await connection.ExecuteAsync(
                """
                INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('ambulance', 'Ambulance fee schedule', true, true);
                INSERT INTO release.terms (source_url, verified_on, verified_by, may_retrieve, may_store, may_use, may_serve_file, needs_license)
                VALUES ('https://www.cms.gov/a', '2026-12-01', 'test', true, true, true, true, false);
                """);
            var release = await ReleaseAsync("Archived", 2020);
            await connection.ExecuteAsync(
                """
                INSERT INTO release.artifact (id, release_id, file_name, landing_url, download_url, sha256, byte_length, supplied_by, terms_id, retrieved_at)
                SELECT @Artifact, @release, 'file.zip', 'https://www.cms.gov/a', 'https://www.cms.gov/b.zip', repeat('a', 64), 10, 'download', id, now() FROM release.terms;
                """,
                new { Artifact, release });
        }
    }
}

/// <summary>Limits per identity, in the database every pod shares (API-03, SCL-11).</summary>
public sealed class RateLimitTests(RateLimitTests.Factory api) : IClassFixture<RateLimitTests.Factory>
{
    [Fact]
    [Trait("Req", "API-03")]
    [Trait("Req", "SCL-11")]
    public async Task Over_the_limit_is_429_with_a_time_to_retry()
    {
        var client = api.As("busy");
        Assert.Equal(HttpStatusCode.OK, (await client.Get("/api/v1/cpt-status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.Get("/api/v1/cpt-status")).StatusCode);
        var third = await client.Get("/api/v1/cpt-status");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.InRange(int.Parse(Assert.Single(third.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture), 1, 60);
        Assert.Equal("/problems/rate-limited", (await third.JsonAsync()).GetProperty("type").GetString());

        // Each identity has its own count; applications have a larger one.
        Assert.Equal(HttpStatusCode.OK, (await api.As("calm").Get("/api/v1/cpt-status")).StatusCode);
        var app = api.As("program", Roles.ApiClient);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await app.Get("/api/v1/cpt-status")).StatusCode);
        }
    }

    public sealed class Factory : ApiFactory
    {
        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
        {
            ["RateLimits:PersonPerMinute"] = "2",
            ["RateLimits:ApplicationPerMinute"] = "5",
        };

        // Within one minute, so the window cannot turn over during the test.
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(s => s.AddSingleton<TimeProvider>(new Fixed()));
        }

        private sealed class Fixed : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2026, 12, 9, 12, 0, 30, TimeSpan.Zero);
        }
    }
}
