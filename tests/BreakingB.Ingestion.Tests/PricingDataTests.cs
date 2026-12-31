using BreakingB.Engine;
using BreakingB.Pricing;
using Dapper;
using Npgsql;
using Xunit;
using static BreakingB.Ingestion.Tests.EquipmentRateTests;

namespace BreakingB.Ingestion.Tests;

/// <summary>Loaded files, priced. Every amount and place is made up.</summary>
public sealed class PricingDataTests : IAsyncLifetime
{
    private const string Codes = "October 2026 Alpha-Numeric HCPCS File (ZIP)";

    private static readonly DateOnly Day = new(2026, 11, 15);

    private Bench _bench = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _bench = await Bench.CreateAsync("dmepos", "hcpcs");
        await _bench.SetAsync(new() { Bounds = new() { RowChangePercent = 1000 } });
        _bench.Cms.File("/files/zip/codes.zip", HcpcsTests.Release(
            HcpcsTests.Line("A4216", '3', "Made up"), HcpcsTests.Line("A4253", '3', "Made up"), HcpcsTests.Line("E0100", '3', "Made up"),
            HcpcsTests.Line("   KL", '7', "Made up"), HcpcsTests.Line("   NU", '7', "Made up"), HcpcsTests.Line("   RR", '7', "Made up")));
        _bench.Cms.Links(HcpcsTests.Page, (Codes, "/files/zip/codes.zip"));
        await PublishAsync(Rate("A4216", fee: "000000.52"), Rate("A4216", fee: "000000.53", state: "YY"), Rate("E0100", "NU", fee: "000012.34", baseFee: "000013.00", rural: "R", category: "IN"), Rate("E0100", "RR", fee: "000001.00", gapFill: "1", category: "CR"));
    }

    public ValueTask DisposeAsync() => _bench.DisposeAsync();

    [Fact]
    [Trait("Req", "ENG-08")]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "EXP-09")]
    public async Task Loaded_amount_is_priced_and_found_in_its_file()
    {
        var snapshot = await CurrentAsync();
        var result = PricingEngine.Standard.Price(Request("A4216", units: 10), snapshot);
        var estimate = Assert.Single(Assert.Single(result.Requested!.Lines).Estimates);
        Assert.Equal(5.20m, estimate.Amounts[AmountKind.FeeSchedule].Value);
        Assert.Equal(snapshot.Bundle, result.Bundle);

        // The trace leads to the file, the row, and the field as published.
        var source = Assert.IsType<RowSource>(estimate.Trace[0].Inputs[0].Source);
        Assert.Equal(("dmepos", "DME26-D", "DMEPOS_OCT.txt", 1), (source.Dataset, source.ReleaseName, source.Row.File.Member, source.Row.Number));
        Assert.Equal("d.zip|Updated fee schedule amount|66", await _bench.QueryAsync<string>(
            "SELECT concat_ws('|', a.file_name, f.published_name, f.position) FROM release.source_field f JOIN release.artifact a ON a.id = f.artifact_id WHERE (f.artifact_id, f.table_name, f.field) = (@Artifact, @Table, @Field)",
            new { source.Row.File.Artifact, source.Row.File.Table, source.Field }));
        Assert.Equal(("hcpcs", Codes), (result.Requested.Lines[0].CodeSource!.Dataset, result.Requested.Lines[0].CodeSource!.ReleaseName));
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task Every_kind_of_amount_is_read()
    {
        var items = (await CurrentAsync()).Equipment.On(Day)!.Data.Rates.Items;
        Assert.Equal(["A4216 ", "A4253 KL NU", "E0100 NU", "E0100 RR"], items.SelectMany(i => i.Value.Keys.Select(k => $"{i.Key} {k}")).Order(StringComparer.Ordinal));
        var cane = items["E0100"]["NU"];
        Assert.Equal(("IN", 12.34m, 13.00m, false), (cane.Category, cane.States["XX"].Fee, cane.States["XX"].RuralFee, cane.States["XX"].GapFill));
        Assert.Equal((11.22m, "rate_dme_area"), (cane.Areas["Near, XX"].Fee, cane.Areas["Near, XX"].Row.File.Table));
        Assert.Equal(("CR", true), (items["E0100"]["RR"].Category, items["E0100"]["RR"].States["XX"].GapFill));
        Assert.Null(items["A4216"][string.Empty].States["XX"].RuralFee);
        Assert.Equal(1.50m, items["A4253"]["KL NU"].MailOrder!.Fee);
        Assert.NotNull((await CurrentAsync()).Equipment.On(Day)!.Data.Areas.Rural("ZIPCD"));
    }

    // CMS sets the fees for nutrition each January, in a file only some releases of the year have (42 CFR 414.102).
    [Fact]
    [Trait("Req", "EXP-03")]
    [Trait("Req", "PS-01")]
    [Trait("Rule", "dmepos.nutrition")]
    public async Task Fees_for_nutrition_serve_the_later_releases_of_their_year()
    {
        _bench.Cms.File("/files/zip/b.zip", LocationTests.EquipmentOf("APR2026", 2));
        _bench.Cms.File("/files/zip/c.zip", LocationTests.EquipmentOf("JUL2026", 3, "2026~B4150~  ~  ~000001.50~XX     ~000001.20     ~R~Made up", "2026~B4150~BO~  ~000000.00~YY     ~000001.10     ~ ~Made up"));
        _bench.Cms.File("/files/zip/a.zip", LocationTests.EquipmentOf("JAN2027", 1));
        _bench.Cms.Links(LocationTests.EquipmentPage, ("DME27", "/files/zip/a.zip"), ("DME26-D", "/files/zip/d.zip"), ("DME26-C", "/files/zip/c.zip"), ("DME26-B", "/files/zip/b.zip"));
        await _bench.CheckAsync();
        Assert.Equal(["published", "published", "published", "published"], new[] { await _bench.StatusAsync("DME26-B"), await _bench.StatusAsync("DME26-C"), await _bench.StatusAsync("DME26-D"), await _bench.StatusAsync("DME27") });

        var equipment = (await CurrentAsync()).Equipment;
        EquipmentPrice? On(int year, int month) => equipment.On(new DateOnly(year, month, 15))!.Data.Rates.Items.GetValueOrDefault("B4150")?[string.Empty].States["XX"];
        Assert.Equal((1.20m, 1.50m, null), (On(2026, 8)!.Fee, On(2026, 8)!.RuralFee, On(2026, 8)!.PublishedIn));
        Assert.Equal((1.20m, "DME26-C", "rate_dme_nutrition"), (On(2026, 11)!.Fee, On(2026, 11)!.PublishedIn!.Name, On(2026, 11)!.Row.File.Table));
        Assert.Equal((EquipmentPrices.Nutrition, null), (equipment.On(Day)!.Data.Rates.Items["B4150"]["BO"].Category, equipment.On(Day)!.Data.Rates.Items["B4150"]["BO"].States["YY"].RuralFee));

        // Never an earlier release of the year, nor another year.
        Assert.Null(On(2026, 5));
        Assert.Null(On(2027, 1));
        Assert.False(equipment.On(new DateOnly(2027, 1, 15))!.Data.Rates.HasNutrition);
    }

    [Fact]
    [Trait("Req", "CPT-10")]
    [Trait("Req", "ENG-08")]
    public async Task Confirmed_payment_modifiers_are_read_only_while_cpt_content_is_enabled()
    {
        // Synthetic modifiers in a letter-first shape (ADR 0021).
        await _bench.ExecuteAsync("INSERT INTO ops.payment_modifier (role, modifiers, cms_modifiers, confirmed_by) VALUES ('no-adjustment', '{QA,QB}', '{QA,QB}', 'admin')");
        Assert.Empty((await CurrentAsync()).PaymentModifiers);

        await _bench.ExecuteAsync("INSERT INTO ops.setting (key, value, updated_by) VALUES ('cpt', jsonb_build_object('mode', 'download'), 'admin')");
        var read = (await CurrentAsync()).PaymentModifiers;
        Assert.Equal(["no-adjustment"], read.Keys);
        Assert.Equal(["QA", "QB"], read["no-adjustment"]);
        Assert.Empty((await CurrentAsync()).PaymentModifiersChanged);

        // Confirmed otherwise than the manual: results say so.
        await _bench.ExecuteAsync("UPDATE ops.payment_modifier SET modifiers = '{QA}'");
        Assert.Equal(["no-adjustment"], (await CurrentAsync()).PaymentModifiersChanged);
    }

    [Fact]
    [Trait("Req", "ENG-11")]
    public async Task Held_update_is_known()
    {
        Assert.Empty((await CurrentAsync()).Held);
        _bench.Cms.File("/files/zip/e.zip", [1, 2, 3]);
        _bench.Cms.Links(LocationTests.EquipmentPage, ("DME27", "/files/zip/e.zip"), ("DME26-D", "/files/zip/d.zip"));
        await _bench.CheckAsync();
        Assert.StartsWith("held", await _bench.StatusAsync("DME27"), StringComparison.Ordinal);
        var snapshot = await CurrentAsync();
        Assert.Equal(["dmepos"], snapshot.Held.Keys);
        var line = new LineRequest { Id = "1", Code = "A4216", DateOfService = new DateOnly(2027, 1, 5), State = "XX" };
        var codes = snapshot.Codes with { Releases = [snapshot.Codes.Releases[0] with { Serves = [new(Day, new DateOnly(2028, 1, 1))] }] };
        var reason = PricingEngine.Standard.Price(new PricingRequest { Lines = [line] }, snapshot with { Codes = codes }).Requested!.Lines[0].Estimates[0].Amounts[AmountKind.FeeSchedule].Reason!;
        Assert.Equal(ReasonCodes.SourceHeld, reason.Code);
    }

    [Fact]
    [Trait("Req", "DB-07")]
    [Trait("Req", "ING-19")]
    public async Task Old_bundle_prices_the_same_after_a_correction()
    {
        var old = (await CurrentAsync()).Bundle!.Value;
        await CorrectAsync("monday");
        Assert.Equal(0.60m, Fee(PricingEngine.Standard.Price(Request("A4216"), await CurrentAsync())));
        var result = PricingEngine.Standard.Price(Request("A4216"), await ReadAsync(c => PricingData.ReadAsync(c, old)));
        Assert.Equal((0.52m, old), (Fee(result), result.Bundle));
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task Each_pod_swaps_in_the_newest_bundle_whole_and_prices_without_the_database()
    {
        // Its own connections, so they can all be closed below.
        await using var source = NpgsqlDataSource.Create(_bench.Database.ConnectionString);
        var snapshots = new Snapshots(source, TimeProvider.System);
        Assert.Null(snapshots.Current);
        Assert.True(await snapshots.RefreshAsync(Cancel));
        var first = snapshots.Current!;
        Assert.False(await snapshots.RefreshAsync(Cancel));
        Assert.Same(first, snapshots.Current);

        // A correction publishes a new bundle; the next refresh swaps it in, and the old one stays readable for replay.
        await CorrectAsync("monday");
        Assert.True(await snapshots.RefreshAsync(Cancel));
        Assert.Equal(0.60m, Fee(PricingEngine.Standard.Price(Request("A4216"), snapshots.Current!)));
        Assert.Equal(0.52m, Fee(PricingEngine.Standard.Price(Request("A4216"), await snapshots.ForAsync(first.Bundle, null))));

        // Pricing the held snapshot needs no database (ADR 0008): it still works once every connection is gone.
        await source.DisposeAsync();
        Assert.Equal(0.60m, Fee(PricingEngine.Standard.Price(Request("A4216"), snapshots.Current!)));
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    [Trait("Req", "ING-19")]
    public async Task Days_that_resolve_to_the_same_releases_share_one_read()
    {
        await using var source = NpgsqlDataSource.Create(_bench.Database.ConnectionString);
        using var snapshots = new Snapshots(source, _bench.Time);
        var (monday, _) = await CorrectAsync("monday");
        Assert.True(await snapshots.RefreshAsync(Cancel));
        var today = DateOnly.FromDateTime(_bench.Time.GetUtcNow().UtcDateTime);

        // What was published by today is what is published now: the newest bundle's data, labeled with the day.
        var now = await snapshots.ForAsync(null, today);
        Assert.Same(snapshots.Current!.Equipment, now.Equipment);
        Assert.Equal((null, today), (now.Bundle, now.Cutoff));

        // Two days before the correction resolve to the original release: one read serves both.
        var before = await snapshots.ForAsync(null, monday.AddDays(-1));
        var earlier = await snapshots.ForAsync(null, monday.AddDays(-2));
        Assert.Same(before.Equipment, earlier.Equipment);
        Assert.NotSame(now.Equipment, before.Equipment);
        Assert.Equal(0.52m, Fee(PricingEngine.Standard.Price(Request("A4216"), earlier)));

        await Assert.ThrowsAsync<FutureCutoffException>(() => snapshots.ForAsync(null, today.AddDays(1)));
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task Two_older_reads_run_at_once_with_nothing_kept_beside_them_and_a_third_is_refused()
    {
        await using var source = NpgsqlDataSource.Create(_bench.Database.ConnectionString);
        using var snapshots = new Snapshots(source, _bench.Time);
        var (monday, _) = await CorrectAsync("monday");
        Assert.True(await snapshots.RefreshAsync(Cancel));

        // Four bundles besides the newest: two copies of the first.
        for (var i = 0; i < 2; i++)
        {
            await _bench.ExecuteAsync("""
                WITH copy AS (INSERT INTO release.bundle (cause) VALUES ('test copy') RETURNING id)
                INSERT INTO release.bundle_release (bundle_id, release_id, serves)
                SELECT copy.id, b.release_id, b.serves FROM copy, release.bundle_release b WHERE b.bundle_id = (SELECT min(id) FROM release.bundle)
                """);
        }

        var older = (await _bench.QueryAsync<long[]>("SELECT array_agg(id ORDER BY id) FROM release.bundle")).Where(b => b != snapshots.Current!.Bundle).ToArray();
        Assert.True(older.Length >= 4, $"{older.Length} older bundles");
        await snapshots.ForAsync(older[0], null);
        await snapshots.ForAsync(older[3], null);

        // Reading a bundle's contents now waits on the lock, so two reads hold both places.
        await using var holder = await source.OpenConnectionAsync(Cancel);
        await using var transaction = await holder.BeginTransactionAsync(Cancel);
        await holder.ExecuteAsync("LOCK TABLE release.bundle_release IN ACCESS EXCLUSIVE MODE", transaction: transaction);
        var first = snapshots.ForAsync(older[1], null);
        var second = snapshots.ForAsync(older[2], null);
        await WaitersAsync(holder, 2);

        // A third read is refused at once, not queued.
        var refused = await Assert.ThrowsAsync<SnapshotUnavailableException>(() => snapshots.ForAsync(null, monday.AddDays(-1)).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        Assert.Contains("being read for other requests", refused.Message, StringComparison.Ordinal);

        // The two kept before made room for the two being read, so at most two older ones are ever in memory: one of them
        // would have to be read again, and there is no place.
        foreach (var before in new[] { older[0], older[3] })
        {
            await Assert.ThrowsAsync<SnapshotUnavailableException>(() => snapshots.ForAsync(before, null).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        }

        await transaction.RollbackAsync(Cancel);
        var read = await Task.WhenAll(first, second);
        Assert.Equal([older[1], older[2]], read.Select(s => s.Bundle!.Value));

        // The refusals pushed nothing out: both stay. A cached bundle needs no query, so it answers while its table is locked.
        await using var locked = await holder.BeginTransactionAsync(Cancel);
        await holder.ExecuteAsync("LOCK TABLE release.bundle IN ACCESS EXCLUSIVE MODE", transaction: locked);
        Assert.Same(read[0], await snapshots.ForAsync(older[1], null).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        Assert.Same(read[1], await snapshots.ForAsync(older[2], null).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task A_failed_read_leaves_the_cache_and_the_last_used_snapshot_stays()
    {
        // Commands give up after a second, so a read held up by a lock fails.
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { CommandTimeout = 1 }.ConnectionString);
        using var snapshots = new Snapshots(source, _bench.Time);
        var (monday, _) = await CorrectAsync("monday");
        Assert.True(await snapshots.RefreshAsync(Cancel));
        for (var i = 0; i < 2; i++)
        {
            await _bench.ExecuteAsync("""
                WITH copy AS (INSERT INTO release.bundle (cause) VALUES ('test copy') RETURNING id)
                INSERT INTO release.bundle_release (bundle_id, release_id, serves)
                SELECT copy.id, b.release_id, b.serves FROM copy, release.bundle_release b WHERE b.bundle_id = (SELECT min(id) FROM release.bundle)
                """);
        }

        // Two snapshots kept, the first one read now the oldest.
        var older = (await _bench.QueryAsync<long[]>("SELECT array_agg(id ORDER BY id) FROM release.bundle")).Where(b => b != snapshots.Current!.Bundle).ToArray();
        await snapshots.ForAsync(older[0], null);
        var cached = await snapshots.ForAsync(older[1], null);

        await using var holder = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        await using (var transaction = await holder.BeginTransactionAsync(Cancel))
        {
            await holder.ExecuteAsync("LOCK TABLE ref.hcpcs_code IN ACCESS EXCLUSIVE MODE", transaction: transaction);
            await Assert.ThrowsAnyAsync<Exception>(() => snapshots.ForAsync(null, monday.AddDays(-1)));
            await transaction.RollbackAsync(Cancel);
        }

        // The oldest made room for it; the other is still kept: served while its table is locked, so with no query.
        await using var again = await holder.BeginTransactionAsync(Cancel);
        await holder.ExecuteAsync("LOCK TABLE release.bundle IN ACCESS EXCLUSIVE MODE", transaction: again);
        Assert.Same(cached, await snapshots.ForAsync(older[1], null).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task A_third_older_snapshot_pushes_out_the_least_recently_used()
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { CommandTimeout = 1 }.ConnectionString);
        using var snapshots = new Snapshots(source, _bench.Time);
        var (monday, _) = await CorrectAsync("monday");
        Assert.True(await snapshots.RefreshAsync(Cancel));
        for (var i = 0; i < 2; i++)
        {
            await _bench.ExecuteAsync("""
                WITH copy AS (INSERT INTO release.bundle (cause) VALUES ('test copy') RETURNING id)
                INSERT INTO release.bundle_release (bundle_id, release_id, serves)
                SELECT copy.id, b.release_id, b.serves FROM copy, release.bundle_release b WHERE b.bundle_id = (SELECT min(id) FROM release.bundle)
                """);
        }

        var older = (await _bench.QueryAsync<long[]>("SELECT array_agg(id ORDER BY id) FROM release.bundle")).Where(b => b != snapshots.Current!.Bundle).ToArray();
        var first = await snapshots.ForAsync(older[0], null);
        await snapshots.ForAsync(older[1], null);
        Assert.Same(first, await snapshots.ForAsync(older[0], null));
        await snapshots.ForAsync(null, monday.AddDays(-1));

        // The second, least recently used, is gone: finding it again needs the locked table. The first, used since, stays.
        await using var holder = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        await using var transaction = await holder.BeginTransactionAsync(Cancel);
        await holder.ExecuteAsync("LOCK TABLE release.bundle IN ACCESS EXCLUSIVE MODE", transaction: transaction);
        Assert.Same(first, await snapshots.ForAsync(older[0], null).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        await Assert.ThrowsAnyAsync<NpgsqlException>(() => snapshots.ForAsync(older[1], null));
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task A_read_that_fails_beside_one_that_succeeds_leaves_that_one()
    {
        // Commands give up after a second, so a read held up by a lock fails.
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { CommandTimeout = 1 }.ConnectionString);
        using var snapshots = new Snapshots(source, _bench.Time);
        var (monday, _) = await CorrectAsync("monday");
        Assert.True(await snapshots.RefreshAsync(Cancel));
        for (var i = 0; i < 2; i++)
        {
            await _bench.ExecuteAsync("""
                WITH copy AS (INSERT INTO release.bundle (cause) VALUES ('test copy') RETURNING id)
                INSERT INTO release.bundle_release (bundle_id, release_id, serves)
                SELECT copy.id, b.release_id, b.serves FROM copy, release.bundle_release b WHERE b.bundle_id = (SELECT min(id) FROM release.bundle)
                """);
        }

        var older = (await _bench.QueryAsync<long[]>("SELECT array_agg(id ORDER BY id) FROM release.bundle")).Where(b => b != snapshots.Current!.Bundle).ToArray();

        // A bundle replay reads release.bundle_release and waits on the lock; a read by publication cutoff does not.
        await using var holder = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        await using var transaction = await holder.BeginTransactionAsync(Cancel);
        await holder.ExecuteAsync("LOCK TABLE release.bundle_release IN ACCESS EXCLUSIVE MODE", transaction: transaction);
        var failing = snapshots.ForAsync(older[2], null);
        await WaitersAsync(holder, 1);
        var kept = await snapshots.ForAsync(null, monday.AddDays(-1)).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        await Assert.ThrowsAnyAsync<Exception>(() => failing);

        // A day's releases are resolved with a query, then served from the cache, while the tables a read needs are locked.
        await transaction.RollbackAsync(Cancel);
        await using var again = await holder.BeginTransactionAsync(Cancel);
        await holder.ExecuteAsync("LOCK TABLE ref.hcpcs_code IN ACCESS EXCLUSIVE MODE", transaction: again);
        Assert.Same(kept.Codes, (await snapshots.ForAsync(null, monday.AddDays(-1)).WaitAsync(TimeSpan.FromSeconds(10), Cancel)).Codes);
    }

    [Fact]
    [Trait("Req", "ENG-08")]
    public async Task Requests_waiting_on_one_read_hold_no_connections()
    {
        // Two connections in all, and a short wait for one: a request that held its connection while waiting would fail.
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { MaxPoolSize = 2, Timeout = 1 }.ConnectionString);
        using var snapshots = new Snapshots(source, _bench.Time);
        var (monday, _) = await CorrectAsync("monday");
        Assert.True(await snapshots.RefreshAsync(Cancel));

        // The read of the code set waits on the lock, so the first request's read stays in progress.
        await using var holder = await _bench.Database.Source.OpenConnectionAsync(Cancel);
        await using var transaction = await holder.BeginTransactionAsync(Cancel);
        await holder.ExecuteAsync("LOCK TABLE ref.hcpcs_code IN ACCESS EXCLUSIVE MODE", transaction: transaction);
        var day = monday.AddDays(-1);
        var first = snapshots.ForAsync(null, day);
        await WaitersAsync(holder, 1);
        var others = Enumerable.Range(0, 5).Select(_ => snapshots.ForAsync(null, day)).ToList();
        await Task.Delay(TimeSpan.FromSeconds(2), Cancel);
        Assert.All(others, o => Assert.False(o.IsCompleted, o.Exception?.Message));

        await transaction.RollbackAsync(Cancel);
        var all = await Task.WhenAll([first, .. others]);
        Assert.All(all, s => Assert.Same(all[0].Equipment, s.Equipment));
    }

    // pg_locks, not pg_stat_activity, which a transaction sees as it was when first read.
    private static async Task WaitersAsync(NpgsqlConnection connection, int count)
    {
        for (var i = 0; await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM pg_locks WHERE NOT granted") < count; i++)
        {
            Assert.True(i < 100, "The reads never reached the lock.");
            await Task.Delay(100, Cancel);
        }
    }

    // CMS corrects a file on Monday. Breaking B loads it on Thursday.
    [Fact]
    [Trait("Req", "ING-19")]
    public async Task Correction_counts_from_the_day_it_was_published()
    {
        var (monday, tuesday) = await CorrectAsync("monday");
        Assert.Equal(0.60m, await PriceAsync(tuesday));
        Assert.Equal(0.60m, await PriceAsync(monday));
        Assert.Equal(0.52m, await PriceAsync(monday.AddDays(-1)));
        Assert.Equal(ReasonCodes.PublishedAsOf, Assert.Single((await PublishedByAsync(tuesday)).Notes).Code);
    }

    [Fact]
    [Trait("Req", "ING-19")]
    public async Task Correction_without_a_date_counts_from_the_day_it_was_seen()
    {
        var (_, tuesday) = await CorrectAsync(null);
        var result = await PublishedByAsync(tuesday);
        Assert.Equal(0.52m, Fee(result));
        Assert.Equal([ReasonCodes.PublishedAsOf, ReasonCodes.ObservedAfterCutoff], result.Notes.Select(n => n.Code));
        Assert.Contains("It cannot tell whether CMS had published it by", result.Notes[1].Text, StringComparison.Ordinal);
        Assert.Equal(0.60m, await PriceAsync(tuesday.AddDays(2)));
        Assert.Single((await PublishedByAsync(tuesday.AddDays(2))).Notes);

        Assert.Equal("dmepos", Assert.Single((await SnapshotAsync(tuesday)).LeftOut).Dataset);

        // It matters only on the dates it is for.
        Assert.Single(PricingEngine.Standard.Price(Request("A4216", on: new DateOnly(2026, 9, 1)), await SnapshotAsync(tuesday)).Notes);
    }

    [Fact]
    [Trait("Req", "ING-19")]
    public async Task Cutoff_before_anything_was_published_is_refused()
    {
        var first = await _bench.QueryAsync<DateOnly>("SELECT min(coalesce(publisher_date, first_observed_at::date)) FROM release.release");
        var refused = await PublishedByAsync(first.AddDays(-1));
        Assert.Null(refused.Requested);
        Assert.Equal((ReasonCodes.BeforeFirstRelease, $"{first:yyyy-MM-dd}"), (Assert.Single(refused.Problems).Code, refused.Problems[0].Details["first"]));
        Assert.Empty((await PublishedByAsync(first)).Problems);
    }

    [Fact]
    [Trait("Req", "ING-19")]
    public async Task Cutoff_and_date_of_service_are_both_shown()
    {
        var day = DateOnly.FromDateTime(_bench.Time.GetUtcNow().UtcDateTime);
        var result = await PublishedByAsync(day);
        Assert.Equal((day, Day, null), (result.Cutoff, result.Requested!.Lines[0].Line.DateOfService, result.Bundle));
        Assert.Equal("DME26-D", result.Requested.Lines[0].Estimates[0].Facts.RateSource!.Release);
    }

    private static PricingRequest Request(string code, decimal units = 1, DateOnly? on = null) =>
        new() { Lines = [new LineRequest { Id = "1", Code = code, DateOfService = on ?? Day, Units = units, State = "XX" }] };

    private static decimal? Fee(PricingResult result) => result.Requested!.Lines[0].Estimates[0].Amounts[AmountKind.FeeSchedule].Value;

    private async Task PublishAsync(params string[] rates)
    {
        _bench.Cms.File("/files/zip/d.zip", LocationTests.Equipment(rates));
        _bench.Cms.Links(LocationTests.EquipmentPage, ("DME26-D", "/files/zip/d.zip"));
        await _bench.CheckAsync();
    }

    private async Task<(DateOnly Monday, DateOnly Tuesday)> CorrectAsync(string? published)
    {
        // Whatever the day, call it Thursday; the originals are from long before.
        await _bench.ExecuteAsync("UPDATE release.release SET publisher_date = first_observed_at::date - 30");
        _bench.Time.Advance(TimeSpan.FromDays(10));
        await PublishAsync(Rate("A4216", fee: "000000.60"), Rate("A4216", fee: "000000.53", state: "YY"), Rate("E0100", "NU", fee: "000012.34", baseFee: "000013.00", rural: "R", category: "IN"), Rate("E0100", "RR", fee: "000001.00", gapFill: "1", category: "CR"));
        Assert.Equal("published", await _bench.StatusAsync("DME26-D", 2));
        var thursday = await _bench.QueryAsync<DateOnly>("SELECT first_observed_at::date FROM release.release WHERE revision = 2");
        await _bench.ExecuteAsync(published is null ? "UPDATE release.release SET publisher_date = NULL WHERE revision = 2" : "UPDATE release.release SET publisher_date = first_observed_at::date - 3 WHERE revision = 2");
        return (thursday.AddDays(-3), thursday.AddDays(-2));
    }

    private async Task<decimal?> PriceAsync(DateOnly cutoff) => Fee(await PublishedByAsync(cutoff));

    private async Task<PricingResult> PublishedByAsync(DateOnly cutoff) => PricingEngine.Standard.Price(Request("A4216"), await SnapshotAsync(cutoff));

    private Task<Snapshot> CurrentAsync() => ReadAsync(async c => await PricingData.ReadAsync(c, (await Catalog.ReferenceData.NewestAsync(c))!.Value));

    private Task<Snapshot> SnapshotAsync(DateOnly cutoff) => ReadAsync(c => PricingData.PublishedByAsync(c, cutoff));

    private async Task<Snapshot> ReadAsync(Func<NpgsqlConnection, Task<Snapshot>> read)
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_bench.Database.ConnectionString) { Options = "-c role=app_reader" });
        await using var connection = await source.OpenConnectionAsync(Cancel);
        return await read(connection);
    }
}
