using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BreakingB.Admin;
using BreakingB.Identity;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

[CollectionDefinition(nameof(TelemetryTests), DisableParallelization = true)]
public sealed class TelemetryRunsAlone;

/// <summary>
/// What telemetry holds (OBS-01, OBS-07, CPT-07, ADR 0030): marked synthetic values go in through the entry points that
/// take input in api (pricing and search in the web app and REST API, EP-01 to EP-03 and EP-07; an EDI upload, EP-04; a
/// question for Foundry, EP-05; an Admin's webhook, EP-06; MCP search and pricing, EP-08; a web lookup and the page it
/// fetches, EP-11; a catalog load request, EP-17) and the bulk job that prices the uploads, and no log line, exported span
/// or metric may hold one. The telemetry the dashboards need is there all the same.
/// </summary>
/// <remarks>
/// Runs alone: hosts of other test classes in this process create meters with the same names, and this host's metric
/// provider listens to them too. One stopping while this class measures can end the stream this host records into.
/// </remarks>
[Collection(nameof(TelemetryTests))]
public sealed class TelemetryTests(TelemetryTests.Factory api) : IClassFixture<TelemetryTests.Factory>
{
    private const string LookupPage = "https://www.cgsmedicare.com/jc/synthetic-fees.html";

    private static readonly string[] NewEquipment = ["NU"];

    private static readonly string[] RateField = ["rate"];

    [Fact]
    [Trait("Req", "OBS-01")]
    [Trait("Req", "OBS-07")]
    [Trait("Req", "CPT-07")]
    public async Task Marked_inputs_reach_no_log_line_span_or_metric()
    {
        var cancel = TestContext.Current.CancellationToken;
        var mark = "obsmark" + Guid.NewGuid().ToString("N")[..12];

        // A ZIP code and a CPT-shaped string, built here so no file holds either (see scripts/guards/check-cpt.sh).
        var zip = 41.ToString("D5", CultureInfo.InvariantCulture);
        var levelOne = new string('9', 5);
        var release = Guid.NewGuid().ToString();
        string[] marks = [mark, zip, levelOne, release];

        var client = api.As("telemetry-person");
        var line = new { id = mark + "-line", code = Cane, dateOfService = "2026-05-01", location = new { zip } };
        await client.Post("/api/v1/price", new { lines = new[] { line } });
        await client.Post("/api/v1/price", new { lines = new[] { new { id = "2", code = levelOne, dateOfService = "2026-05-01" } } });
        await client.Post("/api/v1/required-inputs", new { lines = new[] { line } });
        await client.Post("/api/v1/codes/search", new { q = $"{mark} cane {levelOne}", date = "2026-05-01" });
        await client.GetAsync(new Uri($"/api/v1/glossary?term={mark}", UriKind.Relative), cancel);

        api.Foundry.Answer(new { answer = new[] { new { text = "Synthetic answer.", kind = "interpretation", citations = Array.Empty<string>() } }, noSource = true, priceAgain = (object?)null });
        await client.Post("/api/v1/questions", new { question = $"Why is {mark} priced so?", request = new { lines = new[] { line } } });

        // A question naming a CPT-shaped code.
        await client.Post("/api/v1/questions", new { question = $"What about {levelOne}?", request = new { lines = new[] { line } } });

        var mcp = api.As("telemetry-agent", Roles.User);
        await using (var agent = await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(mcp.BaseAddress!, "/mcp") }, mcp, ownsHttpClient: true), Http.Mcp, cancellationToken: cancel))
        {
            await agent.CallToolAsync("search_codes", new Dictionary<string, object?> { ["q"] = mark, ["date"] = "2026-05-01" }, cancellationToken: cancel);
            var priced = await agent.CallToolAsync("price", new Dictionary<string, object?> { ["lines"] = JsonSerializer.SerializeToElement(new[] { line }) }, cancellationToken: cancel);
            Assert.NotEqual(true, priced.IsError);
            await agent.CallToolAsync(
                "price", new Dictionary<string, object?> { ["lines"] = JsonSerializer.SerializeToElement(new[] { new { id = mark, code = levelOne, dateOfService = "2026-05-01" } }) }, cancellationToken: cancel);
        }

        var batch = api.As("telemetry-batch", Roles.BatchClient);
        using (var upload = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs?priceAll=true", UriKind.Relative))
        {
            Content = new StringContent($"claim,code,units,date,charge\n{mark},{Drug},3,2026-08-01,45\n{mark},{levelOne},1,2026-08-01,45\n", Encoding.UTF8, new MediaTypeHeaderValue("text/csv")),
        })
        {
            Assert.True((await batch.SendAsync(upload, cancel)).IsSuccessStatusCode);
        }

        // An EDI upload whose claim number is marked.
        using (var edi = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/jobs?priceAll=true", UriKind.Relative))
        {
            Content = new StringContent(Synthetic837.File([.. Synthetic837.Parties(), Synthetic837.Claim(mark), .. Synthetic837.Line(1, Drug), .. Synthetic837.Line(2, levelOne)]), Encoding.UTF8, new MediaTypeHeaderValue("text/csv")),
        })
        {
            Assert.True((await batch.SendAsync(edi, cancel)).IsSuccessStatusCode);
        }

        // A web lookup for a line priced after the test world's equipment data ends; the page it verifies against is marked.
        var late = new { id = mark + "-late", code = Cane, modifiers = NewEquipment, dateOfService = "2026-08-01", location = new { zip } };
        const string FeeQuote = "E0100 NU XX 2026-07-01 to 2026-12-31 $123.45 per unit";
        api.Web.Page(LookupPage, $"Synthetic fee schedule for state XX. {mark} {FeeQuote}. Other rows follow.");
        api.Foundry.Searched([LookupPage]).Answer(new
        {
            findings = new[]
            {
                new
                {
                    passage = "P1", code = Cane, description = (string?)null, amount = "123.45", amountType = "feeSchedule", unit = "per unit", effectiveFrom = "2026-07-01",
                    effectiveTo = "2026-12-31", state = State, locality = (string?)null, setting = "notApplicable", modifiers = NewEquipment, quote = FeeQuote,
                },
            },
        });
        var lookup = await client.Post("/api/v1/lookups", new
        {
            approved = true,
            request = new { lines = new[] { late } },
            items = new[] { new { line = late.id, fields = RateField, phrase = (string?)null, dateOfService = (string?)null } },
        });
        Assert.True(lookup.IsSuccessStatusCode);
        Assert.Contains(LookupPage, api.Web.Requests.Select(r => r.ToString()));

        // A catalog load of a release that does not exist, and an Admin's webhook whose address is marked.
        await client.Post("/api/v1/catalog/loads", new { releaseIds = new[] { release } });
        using (var admin = api.As("telemetry-admin", Roles.Admin))
        {
            Assert.True((await admin.Post("/api/v1/admin/webhooks", new { address = $"https://hooks.example.com/{mark}" })).IsSuccessStatusCode);
        }

        await api.RunJobsAsync();
        Assert.True(api.Services.GetRequiredService<MeterProvider>().ForceFlush());
        Assert.True(api.Services.GetRequiredService<TracerProvider>().ForceFlush());

        var logs = api.Logs.Lines();
        var spans = api.Spans.ToList();
        var metrics = api.Metrics.ToList();
        Assert.NotEmpty(logs);
        foreach (var value in marks)
        {
            Assert.DoesNotContain(logs, l => l.Contains(value, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(spans.SelectMany(Texts), t => t.Contains(value, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(metrics.SelectMany(Texts), t => t.Contains(value, StringComparison.OrdinalIgnoreCase));
        }

        // What the dashboards read is there: pricing by channel, search, AI attempts, and requests by route only.
        Assert.Contains(Labels(metrics, "breakingb.price"), l => l.Contains("channel=web") && l.Contains("outcome=unpriced"));
        Assert.Contains(Labels(metrics, "breakingb.price"), l => l.Contains("channel=bulk"));
        Assert.Contains(Labels(metrics, "breakingb.job.lines"), l => l.Contains("outcome="));

        // Rare counters start at zero in api, so the first event counts (Prometheus increases start at a series' first sample).
        Assert.Contains(Labels(metrics, "breakingb.ai.proposals"), l => l.Contains("decision=accepted") && l.Contains("kind=mapping"));
        Assert.Contains(metrics, m => m.Name == "breakingb.ai.embedding_mismatch");

        // The framework metrics the dashboards and alerts read, under the names and units check-observability.mjs expects.
        Assert.Contains(metrics, m => m.Name == "http.server.request.duration" && m.Unit == "s");
        Assert.Contains(metrics, m => m.Name == "db.client.operation.duration" && m.Unit == "s");
        Assert.Contains(metrics, m => m.Name == "db.client.connection.count");
        Assert.Contains(metrics, m => m.Name == "db.client.connection.max");

        // Of the .NET runtime's metrics, the process's memory and nothing else.
        Assert.Equal(["dotnet.process.memory.working_set"], metrics.Select(m => m.Name).Where(n => n.StartsWith("dotnet.", StringComparison.Ordinal)).Distinct());
        Assert.Contains(metrics, m => m.Name == "dotnet.process.memory.working_set" && m.Unit == "By");
        Assert.Contains(Labels(metrics, "http.server.request.duration"), l => l.Contains("http.route=") && l.Contains("http.response.status_code="));
        Assert.Contains(Labels(metrics, "breakingb.search.duration"), l => l.Contains("mode=code"));
        Assert.Contains(Labels(metrics, "breakingb.ai.requests"), l => l.Contains("role=explanations") && l.Contains("outcome=ok"));
        Assert.NotEmpty(Labels(metrics, "breakingb.ai.tokens"));
        Assert.All(Labels(metrics, "breakingb.ai.tokens"), l => Assert.Contains("model=", l));
        Assert.Contains(Labels(metrics, "gen_ai.client.inference.duration"), l => l.Contains("gen_ai.provider.name=azure.ai.openai"));
        Assert.Contains(spans, s => s.Kind == ActivityKind.Server && s.TagObjects.Any(t => t.Key == "http.route"));
        Assert.Contains(spans, s => s.Kind == ActivityKind.Client && s.TagObjects.Any(t => t.Key == "gen_ai.operation.name"));
        Assert.All(spans, s => Assert.All(s.TagObjects, t => Assert.Contains(t.Key, Telemetry.SpanAttributes)));
    }

    [Fact]
    [Trait("Req", "OBS-07")]
    [Trait("Req", "CPT-07")]
    public async Task Files_an_Admin_supplies_reach_no_log_line_span_or_metric()
    {
        var cancel = TestContext.Current.CancellationToken;
        var mark = "obsadmin" + Guid.NewGuid().ToString("N")[..12];

        // A CPT-shaped string, built here so no file holds one (see scripts/guards/check-cpt.sh), and a synthetic code in
        // the Level I shape with a letter no AMA format uses.
        var levelOne = new string('9', 5);
        var synthetic = 1.ToString("D4", CultureInfo.InvariantCulture) + "Z";
        const string LicenseSha = "2222222222222222222222222222222222222222222222222222222222222222";
        Guid held;
        await using (var connection = await api.Database.Source.OpenConnectionAsync(cancel))
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO release.license_text (sha256, source_url, body) VALUES (@LicenseSha, 'https://www.cms.gov/l', 'Synthetic license text.') ON CONFLICT DO NOTHING;
                INSERT INTO release.dataset (id, title, loadable, may_retrieve) VALUES ('ambulance', 'Ambulance', true, true) ON CONFLICT DO NOTHING;
                """,
                new { LicenseSha });
            held = await connection.QuerySingleAsync<Guid>(
                """
                INSERT INTO release.release (dataset_id, name, year, landing_url, link, status, held_stage, held_reason, held_detail)
                VALUES ('ambulance', 'Synthetic telemetry', 2025, 'https://www.cms.gov/a', 'https://www.cms.gov/t.zip', 'held', 'discovered', 'file', 'Forbidden.') RETURNING id
                """);
        }

        await api.Services.GetRequiredService<Hosting.InstanceGates>().RefreshAsync(cancel);
        using var admin = api.As("telemetry-admin", Roles.Admin);
        try
        {
            // Upload descriptions after accepting the license for uploads (CPT-03).
            var page = await (await admin.Get("/api/v1/admin/cpt")).JsonAsync();
            string[] statements = [.. page.GetProperty("statements").GetProperty("upload").EnumerateArray().Select(s => s.GetString()!)];
            Assert.True((await admin.Post("/api/v1/admin/cpt/acceptance", new { mode = "upload", textSha256 = LicenseSha, confirmed = statements, endsOn = (DateOnly?)null })).IsSuccessStatusCode);
            using (var form = new MultipartFormDataContent())
            {
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes($"code,type,description\n{synthetic},long,Synthetic {mark} {levelOne}\n{synthetic},short,Synthetic {mark}\n")), "file", $"{mark}.csv");
                form.Add(new StringContent("2026"), "editionYear");
                Assert.True((await admin.PostAsync(new Uri("/api/v1/admin/cpt/uploads", UriKind.Relative), form, cancel)).IsSuccessStatusCode);
            }

            // A file supplied for a held release, named and filled with the marks.
            using (var form = new MultipartFormDataContent())
            {
                form.Add(new ByteArrayContent([.. "PK\u0003\u0004"u8, .. Encoding.UTF8.GetBytes($"{mark} {levelOne}")]), "file", $"{mark}.zip");
                Assert.Equal(System.Net.HttpStatusCode.Accepted, (await admin.PostAsync(new Uri($"/api/v1/admin/releases/{held}/import", UriKind.Relative), form, cancel)).StatusCode);
            }

            Assert.True(api.Services.GetRequiredService<MeterProvider>().ForceFlush());
            Assert.True(api.Services.GetRequiredService<TracerProvider>().ForceFlush());
            var logs = api.Logs.Lines();
            var spans = api.Spans.ToList();
            var metrics = api.Metrics.ToList();
            foreach (var value in new[] { mark, levelOne, synthetic })
            {
                Assert.DoesNotContain(logs, l => l.Contains(value, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(spans.SelectMany(Texts), t => t.Contains(value, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(metrics.SelectMany(Texts), t => t.Contains(value, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            // The other tests here run without CPT content.
            await using (var connection = await api.Database.Source.OpenConnectionAsync(cancel))
            {
                await connection.ExecuteAsync(
                    """
                    DELETE FROM search.cpt_description; DELETE FROM ops.cpt_upload; DELETE FROM ops.license_acceptance; DELETE FROM ops.setting WHERE key = 'cpt';
                    DELETE FROM ops.release_import WHERE command_id IN (SELECT id FROM ops.release_command WHERE release_id = @held);
                    DELETE FROM ops.release_command WHERE release_id = @held;
                    """,
                    new { held });
            }

            await api.Services.GetRequiredService<Hosting.InstanceGates>().RefreshAsync(cancel);
        }
    }

    [Fact]
    [Trait("Req", "OBS-07")]
    [Trait("Req", "CPT-07")]
    public async Task Failures_are_logged_and_traced_by_type_without_their_message()
    {
        var cancel = TestContext.Current.CancellationToken;
        var mark = "obsfail" + Guid.NewGuid().ToString("N")[..12];

        // An unhandled exception whose message quotes the input: the framework logs it with the exception.
        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/price", UriKind.Relative))
        {
            Content = new StringContent("""{"lines":[]}""", Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        })
        {
            request.Headers.Add(Throwing.Header, mark);
            Assert.Equal(System.Net.HttpStatusCode.InternalServerError, (await api.As("telemetry-failure").SendAsync(request, cancel)).StatusCode);
        }

        // A failed database command: PostgreSQL quotes the value in its error, which Npgsql records as a span event.
        await using (var connection = await api.Services.GetRequiredService<Npgsql.NpgsqlDataSource>().OpenConnectionAsync(cancel))
        {
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT @value::int", new { value = mark }, cancellationToken: cancel)));
        }

        Assert.True(api.Services.GetRequiredService<TracerProvider>().ForceFlush());
        var logs = api.Logs.Lines();
        Assert.Contains(logs, l => l.Contains(typeof(InvalidOperationException).FullName!, StringComparison.Ordinal));
        Assert.DoesNotContain(logs, l => l.Contains(mark, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(api.Spans.ToList().SelectMany(Texts), t => t.Contains(mark, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "OBS-03")]
    public void A_jobs_process_exports_each_job_line_outcome_before_its_first_job()
    {
        // As worker's `jobs run` does before taking a job: what Prometheus first sees of each outcome is a sample, so
        // the first job's lines count as an increase.
        List<MetricSnapshot> exported = [];
        using var meters = OpenTelemetry.Sdk.CreateMeterProviderBuilder().Metrics(_ => null).AddInMemoryExporter(exported).Build();
        BreakingB.Bulk.BulkMetrics.StartAtZero();
        Assert.True(meters.ForceFlush());

        var outcomes = Labels(exported, "breakingb.job.lines").ToList();
        Assert.All(["outcome=priced", "outcome=provisional", "outcome=unavailable"], o => Assert.Contains(o, outcomes));
    }

    // Found on a running instance: the first tokens and searches after each start were missing from the estimated cost.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "OBS-03")]
    public void Api_exports_what_AI_costs_are_estimated_from_before_the_first_use(bool connected)
    {
        List<MetricSnapshot> exported = [];
        using var meters = OpenTelemetry.Sdk.CreateMeterProviderBuilder().Metrics(_ => null).AddInMemoryExporter(exported).Build();
        BreakingB.Ai.AiTelemetry.StartAtZero(connected ? BreakingB.Ai.ModelSet.From(key => key == "Foundry:Roles:proposals:Model" ? "test-zero-model" : null) : null);
        Assert.True(meters.ForceFlush());

        var tokens = Labels(exported, "breakingb.ai.tokens").Where(l => l.Contains("test-zero-model", StringComparison.Ordinal)).ToList();
        Assert.Equal(connected ? 2 : 0, tokens.Count);
        if (connected)
        {
            Assert.Contains("role=explanations", Labels(exported, "breakingb.ai.searches"));
            Assert.DoesNotContain(Labels(exported, "breakingb.ai.tokens"), l => l.Contains("role=embeddings", StringComparison.Ordinal) && l.Contains("output", StringComparison.Ordinal));
        }
    }

    [Fact]
    [Trait("Req", "OBS-03")]
    [Trait("Req", "OBS-05")]
    public async Task Gauges_report_jobs_releases_failed_checks_AI_use_and_evaluations_from_the_database()
    {
        var cancel = TestContext.Current.CancellationToken;
        await using (var connection = await api.Database.Source.OpenConnectionAsync(cancel))
        {
            // Synthetic: a dataset whose last three checks failed, checked successfully four days ago.
            await connection.ExecuteAsync(
                """
                INSERT INTO release.dataset (id, title, checked_at, failed_runs, may_retrieve) VALUES ('synthetic-gauge', 'Synthetic', now() - interval '4 days', 3, true)
                ON CONFLICT (id) DO UPDATE SET checked_at = excluded.checked_at, failed_runs = excluded.failed_runs, may_retrieve = true;
                INSERT INTO ops.ai_window (day, used) VALUES ((now() AT TIME ZONE 'UTC')::date, 7)
                ON CONFLICT (day) DO UPDATE SET used = 7;
                DELETE FROM ops.ai_evaluation WHERE set_name = 'synthetic-gauge';
                INSERT INTO ops.ai_evaluation (run_id, run_at, set_name, metric, role, deployment, model, passed, total) VALUES
                  (gen_random_uuid(), now() - interval '1 day', 'synthetic-gauge', 'grounded', 'explanations', 'synthetic', 'synthetic', 1, 4),
                  (gen_random_uuid(), now(), 'synthetic-gauge', 'grounded', 'explanations', 'synthetic', 'synthetic', 3, 4);
                """);
        }

        var gauges = api.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Hosting.OperationsGauges>().Single();
        var state = await gauges.ReadAsync(cancel);

        var age = Assert.Single(state.DatasetAge, m => Has(m, "dataset", "synthetic-gauge"));
        Assert.InRange(age.Value, TimeSpan.FromDays(4).TotalSeconds - 60, TimeSpan.FromDays(4).TotalSeconds + 60);
        Assert.Equal(3, Assert.Single(state.FailedRuns, m => Has(m, "dataset", "synthetic-gauge")).Value);

        Assert.Equal((long)new IngestionSettings().CheckEvery.TotalSeconds, Assert.Single(state.CheckEvery).Value);

        // A paused dataset is not checked, so it has no age to alert on.
        await using (var connection = await api.Database.Source.OpenConnectionAsync(cancel))
        {
            var ingestion = await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key);
            await Settings.SaveAsync(
                connection, IngestionSettings.Key, ingestion with { Datasets = new Dictionary<string, DatasetSettings>(ingestion.Datasets) { ["synthetic-gauge"] = new() { Paused = true } } }, "admin");
        }

        Assert.DoesNotContain((await gauges.ReadAsync(cancel)).DatasetAge, m => Has(m, "dataset", "synthetic-gauge"));
        Assert.Equal(7, Assert.Single(state.AiUsed, m => Has(m, "kind", "requests")).Value);
        Assert.Equal(new AiSettings().DailyAnswers, Assert.Single(state.AiLimit, m => Has(m, "kind", "answers")).Value);
        Assert.Equal(new AiSettings().DailyRequests, Assert.Single(state.AiLimit, m => Has(m, "kind", "requests")).Value);

        Assert.InRange(Assert.Single(state.DatabaseSize).Value, 1 << 20, 1L << 40);

        // Only the latest run of a set counts: 3 of 4 cases passed.
        Assert.Equal(0.75, Assert.Single(state.Evaluations, m => Has(m, "set", "synthetic-gauge")).Value);

        // Without Entra the Admin assignments cannot be read, so none is reported rather than zero.
        Assert.Empty(state.Admins);

        // When Entra lists no Admin, zero is reported, which the No Admin alert fires on.
        using var noAdmin = RoleDirectoryTests.Directory(
            new RoleDirectoryTests.Graph(r => r.RequestUri!.AbsolutePath.EndsWith("appRoleAssignedTo", StringComparison.Ordinal) ? """{"value":[]}""" : RoleDirectoryTests.Roles),
            new RoleDirectoryTests.Credential(),
            new RoleDirectoryTests.Clock());
        using var meters = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var withoutAdmins = new Hosting.OperationsGauges(
            api.Services.GetRequiredService<Npgsql.NpgsqlDataSource>(), api.Services.GetRequiredService<BreakingB.Pricing.Snapshots>(), noAdmin, TimeProvider.System,
            meters.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), api.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Hosting.OperationsGauges>.Instance);
        Assert.Equal(0, Assert.Single((await withoutAdmins.ReadAsync(cancel)).Admins).Value);
    }

    private static bool Has<T>(System.Diagnostics.Metrics.Measurement<T> measurement, string key, string value)
        where T : struct =>
        measurement.Tags.ToArray().Any(t => t.Key == key && Equals(t.Value, value));

    private static IEnumerable<string> Texts(Activity span) =>
        [span.DisplayName, span.StatusDescription ?? string.Empty,
            .. span.TagObjects.Select(t => $"{t.Key}={t.Value}"),
            .. span.Events.SelectMany(e => e.Tags.Select(t => $"{e.Name} {t.Key}={t.Value}").Append(e.Name))];

    private static IEnumerable<string> Texts(MetricSnapshot metric)
    {
        yield return metric.Name;
        foreach (var point in metric.MetricPoints)
        {
            foreach (var tag in point.Tags)
            {
                yield return $"{tag.Key}={tag.Value}";
            }
        }
    }

    private static IEnumerable<string> Labels(IEnumerable<MetricSnapshot> metrics, string name)
    {
        foreach (var metric in metrics.Where(m => m.Name == name))
        {
            foreach (var point in metric.MetricPoints)
            {
                var labels = new List<string>();
                foreach (var tag in point.Tags)
                {
                    labels.Add($"{tag.Key}={tag.Value}");
                }

                yield return string.Join(' ', labels);
            }
        }
    }

    /// <summary>The API with a synthetic Foundry, bulk jobs, and telemetry kept in memory: every log line, span and metric.</summary>
    public sealed class Factory : ApiFactory
    {
        public RecordedFoundry Foundry { get; } = new();

        public FakeWeb Web { get; } = new();

        public LogCapture Logs { get; } = new();

        public List<Activity> Spans { get; } = [];

        public List<MetricSnapshot> Metrics { get; } = [];

        protected override bool Jobs => true;

        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync();
            await TestCatalog.CodesAsync(Database.Source);
            await using var connection = await Database.Source.OpenConnectionAsync();
            await BreakingB.Admin.Settings.SaveAsync(
                connection, AiSettings.Key, new AiSettings { Enabled = true, WebLookup = true, WebLookupTerms = LookupTerms.Id }, "test-admin");
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(Foundry.Connect());
                services.AddSingleton(sp => new BreakingB.Ai.Gate(
                    sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetRequiredService<BreakingB.Ai.Foundry>(), sp.GetRequiredService<TimeProvider>())
                { Backoff = TimeSpan.Zero });
                services.AddSingleton(sp => new BreakingB.Ai.PageFetcher(new HttpClient(Web), sp.GetRequiredService<TimeProvider>()));
                services.AddSingleton<ILoggerProvider>(Logs);
                services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, Throwing>();
                services.ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(Metrics));
                services.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(Spans));
            });
        }
    }

    /// <summary>Throws, with the request's <see cref="Header"/> as its message, for a request that has one.</summary>
    public sealed class Throwing : Microsoft.AspNetCore.Authorization.IAuthorizationHandler
    {
        public const string Header = "X-Synthetic-Failure";

        public Task HandleAsync(Microsoft.AspNetCore.Authorization.AuthorizationHandlerContext context) =>
            context.Resource is Microsoft.AspNetCore.Http.HttpContext http && http.Request.Headers.TryGetValue(Header, out var message)
                ? throw new InvalidOperationException(message.ToString())
                : Task.CompletedTask;
    }

    /// <summary>Every log line as it would be written: its message, each value it carries and any exception, in full.</summary>
    public sealed class LogCapture : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        public IReadOnlyList<string> Lines() => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            // Each line as the console writes it.
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                using var line = new StringWriter();
                new Hosting.SafeJsonFormatter().Write(new Microsoft.Extensions.Logging.Abstractions.LogEntry<TState>(logLevel, category, eventId, state, exception, formatter), null, line);
                lines.Enqueue(line.ToString());
            }
        }
    }
}
