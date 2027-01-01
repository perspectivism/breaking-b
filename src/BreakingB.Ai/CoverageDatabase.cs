using BreakingB.Admin;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>
/// CMS's Medicare Coverage Database: national and local coverage determinations, and articles on billing. Its pages hold
/// Level I and dental codes, so they are read only while the AMA's and the ADA's licenses are accepted here (ADR 0088).
/// </summary>
internal static class CoverageDatabase
{
    public static bool Holds(Uri page) =>
        Publishers.Of(page).Kind == Publisher.Cms && page.AbsolutePath.StartsWith("/medicare-coverage-database/", StringComparison.OrdinalIgnoreCase);

    public static async Task<bool> MayReadAsync(NpgsqlConnection connection, DateOnly today) =>
        (await CptState.ReadAsync(connection, today)).Licensed && await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content");

    /// <summary>
    /// What a page says before the sections that state no rule: its evidence, where what a society recommends is not what
    /// Medicare covers; the bill types and revenue codes, which are the National Uniform Billing Committee's; and the
    /// license agreements. Each heading stands on a line of its own, first in the page's menu and then over its section;
    /// the agreements are not in the menu.
    /// </summary>
    public static string Rules(string text)
    {
        var end = text.Length;
        foreach (var (heading, menu) in AfterTheRule)
        {
            var at = text.IndexOf($"\n{heading}\n", StringComparison.Ordinal);
            if (at >= 0 && menu)
            {
                at = text.IndexOf($"\n{heading}\n", at + 1, StringComparison.Ordinal);
            }

            end = at < 0 ? end : Math.Min(end, at);
        }

        return text[..end];
    }

    private static readonly (string Heading, bool Menu)[] AfterTheRule =
        [("Bill Type Codes", true), ("License Agreements", false), ("Revenue Codes", true), ("Summary of Evidence", true)];
}
