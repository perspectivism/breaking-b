using System.Globalization;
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
    /// <summary>The first section of a local policy or article: a page names it in its menu, and again where the policy starts.</summary>
    private const string FirstSection = "Contractor Information";

    /// <summary>
    /// The sections that state no rule in force: the evidence and its sources, where what a society recommends is not what
    /// Medicare covers; what earlier versions said; and the license agreements. Nothing after them is read.
    /// </summary>
    private static readonly HashSet<string> Last = new(StringComparer.Ordinal)
    {
        "Associated Documents", "License Agreements", "Response to Comments", "Revision History Information", "Summary of Evidence",
    };

    /// <summary>The bill types and revenue codes, which are the National Uniform Billing Committee's, and where an article goes on after them.</summary>
    private static readonly HashSet<string> Uniform = new(StringComparer.Ordinal) { "Bill Type Codes", "Revenue Codes" };
    private static readonly HashSet<string> AfterUniform = new(StringComparer.Ordinal) { "CPT/HCPCS Codes", "Other Coding Information" };

    public static bool Holds(Uri page) =>
        Publishers.Of(page).Kind == Publisher.Cms && page.AbsolutePath.StartsWith("/medicare-coverage-database/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an address is a file kept with a policy, not a page that says from when to when it is in force. An attachment
    /// stays there after its policy ends: one from 2012 was cited as the rule of today.
    /// </summary>
    public static bool Attachment(Uri page) => Holds(page) && !page.AbsolutePath.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a page is one contractor's policy (LCD) or billing article, not a national determination.</summary>
    public static bool Local(Uri page) =>
        Holds(page) && (page.AbsolutePath.EndsWith("/lcd.aspx", StringComparison.OrdinalIgnoreCase) || page.AbsolutePath.EndsWith("/article.aspx", StringComparison.OrdinalIgnoreCase));

    public static async Task<bool> MayReadAsync(NpgsqlConnection connection, DateOnly today) =>
        (await CptState.ReadAsync(connection, today)).Licensed && await connection.ExecuteScalarAsync<bool>("SELECT enabled FROM release.dental_content");

    /// <summary>
    /// What a page says is the rule on a day: nothing where its policy or article is not in force then, or where the page
    /// is the database's search, which CMS shows for one it no longer has. Each heading stands on a line of its own.
    /// </summary>
    public static string Rules(Uri page, string text, DateOnly day)
    {
        var lines = text.Split('\n');
        var start = 0;
        if (Local(page))
        {
            // The menu names every section, and an article's names two of them twice, so what counts starts after it.
            start = Array.IndexOf(lines, FirstSection, Array.IndexOf(lines, FirstSection) + 1);
            if (start < 1 || !InForce(lines.AsSpan(start), day))
            {
                return string.Empty;
            }
        }

        var rules = new List<string>();
        var skipping = false;
        foreach (var line in lines.Skip(start).TakeWhile(line => !Last.Contains(line)))
        {
            skipping = Uniform.Contains(line) || (skipping && !AfterUniform.Contains(line));
            if (!skipping)
            {
                rules.Add(line);
            }
        }

        return string.Join('\n', rules);
    }

    // Each date is on the line after its name: "12/05/2019", "For services performed on or after 01/01/2024" or "N/A".
    private static bool InForce(ReadOnlySpan<string> lines, DateOnly day) =>
        !(After(lines, "Revision Effective Date") > day) && !(After(lines, "Revision Ending Date") < day) && !(After(lines, "Retirement Date") < day);

    private static DateOnly? After(ReadOnlySpan<string> lines, string name)
    {
        var at = lines.IndexOf(name);
        return at >= 0 && at + 1 < lines.Length && DateOnly.TryParseExact(lines[at + 1].Split(' ')[^1], "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }
}
