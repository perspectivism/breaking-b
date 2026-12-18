using System.Globalization;
using System.Text.RegularExpressions;

namespace BreakingB.Ai;

/// <summary>The dates a part of a page writes, compared with an amount's effective dates (AI-04).</summary>
internal static partial class PageDates
{
    private const string Month = @"(?<n>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\.?";

    /// <summary>Anything that says when: a day, a month, a year, a range of years, a quarter or a fiscal year.</summary>
    public static Regex Mention => When();

    /// <summary>
    /// Whether the text gives the amount these dates and no others: every day and month it writes is the first or the last
    /// one, and every year it names is one they cover. The year alone stands for a whole calendar year only where
    /// nothing narrows it, such as a quarter.
    /// </summary>
    public static Says Say(string text, DateOnly? from, DateOnly? to, DateOnly asked)
    {
        var (starts, ends, year, loose, any) = (false, false, false, false, false);
        var first = (from ?? to)!.Value.Year;
        var last = (to ?? (from > asked ? from : asked))!.Value.Year;
        foreach (Match match in When().Matches(text))
        {
            any = true;
            if (match.Groups["loose"].Success)
            {
                loose = true;
                continue;
            }

            var y = int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture);
            y = y < 100 ? 2000 + y : y;
            var named = match.Groups["n"];
            if (!named.Success && !match.Groups["m"].Success)
            {
                if (y < first || y > last)
                {
                    return Says.Other;
                }

                year = true;
                continue;
            }

            var m = named.Success
                ? Array.FindIndex(CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames, n => named.Value.StartsWith(n, StringComparison.OrdinalIgnoreCase)) + 1
                : int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
            if (m is < 1 or > 12 || y < 1900)
            {
                loose = true;
                continue;
            }

            var (opens, closes) = (new DateOnly(y, m, 1), new DateOnly(y, m, DateTime.DaysInMonth(y, m)));
            if (match.Groups["d"].Success)
            {
                var d = int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture);
                if (d < 1 || d > closes.Day)
                {
                    loose = true;
                    continue;
                }

                opens = closes = new DateOnly(y, m, d);
            }

            if (opens != from && closes != to)
            {
                return Says.Other;
            }

            (starts, ends) = (starts || opens == from, ends || closes == to);
        }

        if (!any)
        {
            return Says.Nothing;
        }

        var written = !loose && (from is null || starts) && (to is null || ends);
        var wholeYear = year && !loose && !starts && !ends && from is { Month: 1, Day: 1 } && to is { Month: 12, Day: 31 } && from.Value.Year == to.Value.Year;
        return written || wholeYear ? Says.Same : Says.Unclear;
    }

    [GeneratedRegex(
        @"(?<![0-9A-Za-z$/-])(?<![0-9]\.)(?:"
        + @"(?<y>(?:19|20)[0-9]{2})-(?<m>[0-9]{1,2})-(?<d>[0-9]{1,2})"
        + @"|(?<m>[0-9]{1,2})[/-](?<d>[0-9]{1,2})[/-](?<y>(?:19|20)?[0-9]{2})"
        + @"|" + Month + @"\s+(?<d>[0-9]{1,2})(?:st|nd|rd|th)?,?\s+(?<y>(?:19|20)[0-9]{2})"
        + @"|(?<d>[0-9]{1,2})\s+" + Month + @",?\s+(?<y>(?:19|20)[0-9]{2})"
        + @"|" + Month + @",?\s+(?<y>(?:19|20)[0-9]{2})"
        + @"|(?<loose>(?:19|20)[0-9]{2}\s?[-–/]\s?(?:19|20)?[0-9]{2}|(?:19|20)[0-9]{2}\s?Q[1-4]|Q[1-4]|[1-4]Q|quarter(?:ly)?|fiscal|FY\s?[0-9]{2,4}"
        + @"|(?:jan(?:uary)?|feb(?:ruary)?|apr(?:il)?|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?|(?:march|may)(?=\s+(?:[0-9]|to\b|through\b|[-–])))\.?)"
        + @"|(?:CY\s?)?(?<y>(?:19|20)[0-9]{2})"
        + @")(?![0-9A-Za-z]|\.[0-9]|[/-][0-9])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex When();
}
