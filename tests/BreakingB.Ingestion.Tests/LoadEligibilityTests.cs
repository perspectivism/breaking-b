using BreakingB.Catalog;
using Xunit;

namespace BreakingB.Ingestion.Tests;

[Trait("Req", "ING-23")]
public sealed class LoadEligibilityTests
{
    private const string Fees = "ambulance";
    private const string Places = "zip-locality";
    private static readonly DateOnly Today = new(2026, 12, 8);
    private static readonly LoadRights User = new(false, true, null);

    [Fact]
    public void Everything_loaded_prices() => Check(LoadOutcome.Price, false, Day(2026, 5), User, Loaded(Fees, 2026), Loaded(Places, 2026));

    [Fact]
    public void Missing_release_the_caller_may_load() => Check(LoadOutcome.Load, false, Day(2025, 5), User, Listed(Fees, 2025), Loaded(Places, 2025));

    [Fact]
    public void Missing_release_already_loading() =>
        Check(LoadOutcome.Loading, false, Day(2025, 5), User, Listed(Fees, 2025, CatalogStatus.Loading), Listed(Places, 2025));

    [Theory]
    [InlineData(CatalogStatus.NeedsAdminReview)]
    [InlineData(CatalogStatus.AwaitingLicense)]
    public void Held_release_needs_an_admin_and_is_named(CatalogStatus status)
    {
        var held = Listed(Places, 2025, status);
        var decision = Check(LoadOutcome.NeedsAdminReview, false, Day(2025, 5), User, Listed(Fees, 2025), held);
        Assert.Equal([LoadOutcome.Load, LoadOutcome.NeedsAdminReview], decision.Datasets.Select(d => d.Outcome));
        Assert.Equal([held], decision.Datasets[1].Releases);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, 0)]
    public void Blocked_only_by_permission_goes_to_an_admin(bool mayLoad, int? yearsBack) =>
        Check(LoadOutcome.AskAdmin, true, Day(2025, 5), new LoadRights(false, mayLoad, yearsBack), Listed(Fees, 2025), Loaded(Places, 2025));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unverified_terms_need_an_admins_review(bool admin) =>
        Check(
            LoadOutcome.NeedsAdminReview, false, Day(2025, 5), admin ? LoadRights.Admin : User, Listed(Fees, 2025) with { TermsVerified = false }, Loaded(Places, 2025));

    [Fact]
    public void Admin_may_load_any_release() =>
        Check(LoadOutcome.Load, false, Day(2015, 5), LoadRights.Admin, Listed(Fees, 2015), Loaded(Places, 2015));

    [Fact]
    public void What_a_release_is_checked_against_is_loaded_first()
    {
        CatalogRelease fees = Listed(Fees, 2025), places = Listed(Places, 2025);
        var catalog = new DataCatalog([fees, places], [], new Dictionary<string, string[]> { [Fees] = [Places] });
        Assert.Equal([places, fees], catalog.ToLoad(fees));
        Assert.Equal([places, fees], catalog.LoadYear(Fees, 2025));
    }

    [Fact]
    public void Past_date_nobody_lists_has_other_alternatives() =>
        Check(LoadOutcome.NotListed, true, Day(2001, 5), User, Loaded(Fees, 2026), Loaded(Places, 2026));

    [Fact]
    public void Date_after_everything_published_is_not_published_yet() =>
        Check(LoadOutcome.NotPublishedYet, false, Day(2027, 5), User, Loaded(Fees, 2026), Loaded(Places, 2026));

    [Fact]
    public void Paid_lookup_needs_every_missing_release_to_permit_it() =>
        Check(LoadOutcome.NotListed, false, Day(2001, 5), User, Listed(Fees, 2001), Loaded(Places, 2026));

    [Fact]
    public void Quarterly_release_is_chosen_by_the_month_its_link_names()
    {
        var april = Listed(Fees, 2025) with { Month = 4 };
        var decision = Check(LoadOutcome.Load, false, Day(2025, 5), User, Loaded(Places, 2025), Listed(Fees, 2025) with { Month = 1 }, april, Listed(Fees, 2025) with { Month = 7 });
        Assert.Equal([april], decision.Datasets[0].Releases);
    }

    private static DateOnly Day(int year, int month) => new(year, month, 15);

    private static CatalogRelease Listed(string dataset, int year, CatalogStatus status = CatalogStatus.AvailableToLoad) =>
        new() { Id = Guid.NewGuid(), Dataset = dataset, Title = dataset, Name = $"{dataset} {year}", Year = year, Status = status, TermsVerified = true };

    private static CatalogRelease Loaded(string dataset, int year) =>
        Listed(dataset, year, CatalogStatus.ReadyToPrice) with { From = new DateOnly(year, 1, 1), Until = new DateOnly(year + 1, 1, 1) };

    private static LoadDecision Check(LoadOutcome expected, bool paidLookup, DateOnly date, LoadRights permission, params CatalogRelease[] releases)
    {
        var ready = releases.Where(r => r.Status == CatalogStatus.ReadyToPrice).Select(r => new ReadyDates(r.Dataset, r.From!.Value, r.Until!.Value)).ToList();
        var catalog = new DataCatalog(releases, ready, new Dictionary<string, string[]> { [Fees] = [Places] });
        var decision = LoadEligibility.Decide(catalog, catalog.Needed(Fees), date, Today, permission);
        Assert.Equal(expected, decision.Outcome);
        Assert.Equal(paidLookup, decision.PaidLookupPermitted);
        return decision;
    }
}
