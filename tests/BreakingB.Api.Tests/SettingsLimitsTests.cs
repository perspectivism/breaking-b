using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using BreakingB.Admin;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The bounds of the settings an Admin saves (ADM-03, ADM-09, ADM-11), from data/rules/settings-limits.json, which the web
/// app shares: each limit just inside is kept and just outside is refused with the file's message.
/// </summary>
[Trait("Req", "ADM-01")]
public sealed class SettingsLimitsTests
{
    [Theory]
    [InlineData("ingestion", """{"checkEvery": "01:00:00"}""")]
    [InlineData("ingestion", """{"checkEvery": "31.00:00:00"}""")]
    [InlineData("ingestion", """{"checkEvery": "01:30:00"}""")]
    [InlineData("ingestion", """{"yearsBack": 0}""")]
    [InlineData("ingestion", """{"yearsBack": 3, "datasets": {"ambulance": {"yearsBack": 3}}}""")]
    [InlineData("ingestion", """{"userLoadYearsBack": 0}""")]
    [InlineData("ingestion", """{"userLoadYearsBack": null}""")]
    [InlineData("ingestion", """{"bounds": {"rowChangePercent": 100, "extremeRatio": 1.01, "extremeShare": 0, "largeChangePercent": 0.5, "largeChangeShare": 100}}""")]
    [InlineData("retention", """{"bulkJobHours": 1}""")]
    [InlineData("retention", """{"bulkJobHours": 720}""")]
    [InlineData("ai", """{"maxOutputTokens": 100}""")]
    [InlineData("ai", """{"maxOutputTokens": 100000}""")]
    [InlineData("ai", """{"dailyAnswers": 1}""")]
    [InlineData("ai", """{"dailyAnswers": 100000}""")]
    [InlineData("ai", """{"batchRequests": 500, "dailyRequests": 500}""")]
    [InlineData("ai", """{"dailyRequests": 100000}""")]
    [InlineData("ai", """{"batchSearches": 1500, "dailySearches": 1500}""")]
    [InlineData("ai", """{"dailySearches": 300000}""")]
    [InlineData("ai", """{"codeFindingDays": 365, "rateFindingDays": 1}""")]
    public void A_value_just_inside_its_bounds_is_kept(string section, string json) =>
        Assert.Null(SettingsSections.Parse(section, JsonDocument.Parse(json).RootElement).Problem);

    // The Settings page shows two of the bounds and says they are for every new file. The datasets whose amounts are known
    // to move more keep only their own shares of amounts.
    [Theory]
    [Trait("Req", "ADM-03")]
    [InlineData("ambulance", 0, 5)]
    [InlineData("opps", 2, 5)]
    [InlineData("opps-rule", 5, 5)]
    [InlineData("part-b-drugs", 4, 15)]
    public void The_limits_on_the_Settings_page_apply_to_every_dataset(string dataset, int extremeShare, int largeChangeShare)
    {
        var settings = new IngestionSettings { Bounds = new() { RowChangePercent = 20, LargeChangePercent = 40 } };

        Assert.Equal(new PublicationBounds { RowChangePercent = 20, LargeChangePercent = 40, ExtremeShare = extremeShare, LargeChangeShare = largeChangeShare }, settings.For(dataset).Bounds);
    }

    [Theory]
    [InlineData("ingestion", """{"checkEvery": "00:59:00"}""", "checkEveryHours")]
    [InlineData("ingestion", """{"checkEvery": "31.01:00:00"}""", "checkEveryHours")]
    [InlineData("ingestion", """{"yearsBack": 4}""", "yearsBack")]
    [InlineData("ingestion", """{"yearsBack": -1}""", "yearsBack")]
    [InlineData("ingestion", """{"datasets": {"ambulance": {"yearsBack": 4}}}""", "yearsBack")]
    [InlineData("ingestion", """{"userLoadYearsBack": -1}""", "userLoadYearsBack")]
    [InlineData("ingestion", """{"bounds": {"rowChangePercent": 0}}""", "rowChangePercent")]
    [InlineData("ingestion", """{"bounds": {"rowChangePercent": 100.5}}""", "rowChangePercent")]
    [InlineData("ingestion", """{"bounds": {"extremeRatio": 1}}""", "extremeRatio")]
    [InlineData("ingestion", """{"bounds": {"extremeShare": 101}}""", "extremeShare")]
    [InlineData("ingestion", """{"bounds": {"largeChangePercent": 0}}""", "largeChangePercent")]
    [InlineData("ingestion", """{"datasets": {"part-b-drugs": {"bounds": {"largeChangeShare": 0}}}}""", "largeChangeShare")]
    [InlineData("retention", """{"bulkJobHours": 0}""", "bulkJobHours")]
    [InlineData("retention", """{"bulkJobHours": 721}""", "bulkJobHours")]
    [InlineData("ai", """{"maxOutputTokens": 99}""", "maxOutputTokens")]
    [InlineData("ai", """{"maxOutputTokens": 100001}""", "maxOutputTokens")]
    [InlineData("ai", """{"batchRequests": 501, "dailyRequests": 1000}""", "batchRequests")]
    [InlineData("ai", """{"dailyAnswers": 100001}""", "dailyAnswers")]
    [InlineData("ai", """{"dailyRequests": 100001}""", "dailyRequests")]
    [InlineData("ai", """{"batchSearches": 0}""", "batchSearches")]
    [InlineData("ai", """{"batchSearches": 1501, "dailySearches": 2000}""", "batchSearches")]
    [InlineData("ai", """{"dailySearches": 300001}""", "dailySearches")]
    [InlineData("ai", """{"priceFindingDays": 366}""", "findingDays")]
    [InlineData("ai", """{"descriptionFindingDays": 0}""", "findingDays")]
    public void A_value_just_outside_its_bounds_is_refused_with_the_shared_message(string section, string json, string limit) =>
        Assert.Equal(SettingsLimits.Of(limit).Message, SettingsSections.Parse(section, JsonDocument.Parse(json).RootElement).Problem);

    [Theory]
    [InlineData("ingestion", "loadingApplications")]
    [InlineData("ai", "lookupApplications")]
    public void Object_ids_are_kept_trimmed_in_lower_case_once_and_must_be_object_ids(string section, string field)
    {
        var mixed = $$"""{"{{field}}": [" 0000000A-0000-0000-0000-00000000000B ", "0000000a-0000-0000-0000-00000000000b", ""]}""";
        var (value, problem) = SettingsSections.Parse(section, JsonDocument.Parse(mixed).RootElement);
        Assert.Null(problem);
        var kept = JsonSerializer.SerializeToElement(value, SettingsSections.Strict).GetProperty(field);
        Assert.Equal(["0000000a-0000-0000-0000-00000000000b"], kept.EnumerateArray().Select(e => e.GetString()));

        Assert.Contains(
            "\"not-an-id\" is not an object ID",
            SettingsSections.Parse(section, JsonDocument.Parse($$"""{"{{field}}": ["not-an-id"]}""").RootElement).Problem,
            StringComparison.Ordinal);

        // A null in the list is refused as the others are, not failed on; the shape is the one the web app checks.
        Assert.Contains(
            "null is not an object ID",
            SettingsSections.Parse(section, JsonDocument.Parse($$"""{"{{field}}": [null]}""").RootElement).Problem,
            StringComparison.Ordinal);
        Assert.Contains(
            "is not an object ID",
            SettingsSections.Parse(section, JsonDocument.Parse($$"""{"{{field}}": ["{00000000-0000-0000-0000-000000000000}"]}""").RootElement).Problem,
            StringComparison.Ordinal);
    }

    /// <summary>The settings reference and the API description state the same bounds the file does.</summary>
    [Theory]
    [InlineData(typeof(IngestionSettings), nameof(IngestionSettings.CheckEvery), "checkEveryHours")]
    [InlineData(typeof(IngestionSettings), nameof(IngestionSettings.YearsBack), "yearsBack")]
    [InlineData(typeof(RetentionSettings), nameof(RetentionSettings.BulkJobHours), "bulkJobHours")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.MaxOutputTokens), "maxOutputTokens")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.DailyAnswers), "dailyAnswers")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.BatchRequests), "batchRequests")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.DailyRequests), "dailyRequests")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.BatchSearches), "batchSearches")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.DailySearches), "dailySearches")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.CodeFindingDays), "findingDays")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.DescriptionFindingDays), "findingDays")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.PriceFindingDays), "findingDays")]
    [InlineData(typeof(AiSettings), nameof(AiSettings.RateFindingDays), "findingDays")]
    public void Each_description_states_the_bounds_of_its_limit(Type record, string property, string limit)
    {
        var description = record.GetProperty(property)!.GetCustomAttribute<DescriptionAttribute>()!.Description;
        var bounds = SettingsLimits.Of(limit);
        var range = string.Create(CultureInfo.InvariantCulture, $"from {bounds.Min:#,0} to {bounds.Max:#,0}");
        Assert.Contains(range, description, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{bounds.Min:#,0} to {bounds.Max:#,0}"), bounds.Message, StringComparison.Ordinal);
    }
}
