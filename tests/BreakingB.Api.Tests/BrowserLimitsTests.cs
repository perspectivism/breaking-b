using System.Globalization;
using System.Text.RegularExpressions;
using BreakingB.Admin;
using BreakingB.Bulk.Data;
using BreakingB.Bulk.Reading;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// The limits the browser checks before sending (src/web/src/app/shared/field-checks.ts) are the server's, so a field
/// it accepts is not refused after the upload (DSN-09). The others come from data/rules/settings-limits.json.
/// </summary>
[Trait("Req", "DSN-09")]
public sealed partial class BrowserLimitsTests
{
    [Fact]
    public void The_browser_checks_the_server_s_upload_limits_and_first_edition_year()
    {
        var checks = File.ReadAllText(Path.Combine(Root(), "src", "web", "src", "app", "shared", "field-checks.ts"));

        Assert.Equal(CptActions.FirstEditionYear, Constant(checks, "firstEditionYear"));
        Assert.Equal(UploadLimits.Standard.MostBytes, Constant(checks, "jobMostBytes"));
        Assert.Equal(ReconciliationStore.MostFiles, Constant(checks, "mostPayments"));
        Assert.Equal(UploadFormat.MostBytes, Constant(checks, "descriptionsMostBytes"));
    }

    private static long Constant(string source, string name)
    {
        var match = ExportedNumber().Matches(source).SingleOrDefault(m => m.Groups["name"].Value == name);
        Assert.True(match is not null, $"field-checks.ts exports no number {name}.");
        return long.Parse(match.Groups["value"].Value.Replace("_", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BreakingB.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex(@"^export const (?<name>\w+) = (?<value>[0-9_]+);$", RegexOptions.Multiline)]
    private static partial Regex ExportedNumber();
}
