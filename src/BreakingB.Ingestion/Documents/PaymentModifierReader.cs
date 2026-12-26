using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BreakingB.Admin;

namespace BreakingB.Ingestion.Documents;

/// <summary>What a manual says about one payment modifier role: the modifiers, the words that name them and where.</summary>
/// <param name="Modifiers">Empty when the words were not found.</param>
public sealed record PaymentModifierReading(string Role, IReadOnlyList<string> Modifiers, string? Words, string? Section, int? Page);

/// <summary>
/// Reads the payment modifiers from CMS's manuals (ADR 0021): each role's words, in its section. The patterns hold the
/// words around the modifiers, never a modifier. An Admin confirms what is read, so words CMS rewords are reported as
/// not found rather than guessed.
/// </summary>
public static partial class PaymentModifierReader
{
    // In chapter 23's record layout, a field's name carries its modifiers in parentheses, which may continue past the
    // table's header on the next page (section 50.6).
    private static readonly Dictionary<string, Regex> Patterns = new()
    {
        ["anesthesia-without-time"] = new(@"(?<words>does not recognize time units for CPT code (?<named>[0-9]{4}[0-9A-Z])(?![0-9A-Za-z]))", RegexOptions.CultureInvariant),
        ["assistant-at-surgery"] = Field("Assistant at Surgery"),
        ["bilateral"] = Field("Bilateral Surgery Indicator"),
        ["co-surgeons"] = Field("Co-Surgeons"),
        // Booklet MLN1783722 quotes the definition, and lists the others that are not anatomic.
        ["distinct-service"] = new(@"(?<words>defines modifier (?<modifier>[0-9A-Z]{2}) as: Distinct Procedural Service)", RegexOptions.CultureInvariant),
        ["edit-associated"] = new(@"(?<words>more specific NCCI PTP-associated modifiers ?[-–—] ?in other words, (?<list>[^.]{1,120})\.)", RegexOptions.CultureInvariant),
        ["multiple-procedures"] = Field("Multiple Procedure"),
        ["no-adjustment"] = new(@"(?<words>CPT modifiers (?<list>(?:-[0-9A-Z]{2} \([^)]{1,60}\)[,;]? ?(?:and )?)+))", RegexOptions.CultureInvariant),
        ["postoperative-only"] = Field("Postoperative Percentage"),
        ["preoperative-only"] = Field("Preoperative Percentage"),
        ["preventive-aortic-aneurysm"] = CodesWithoutCostSharing(),
        ["preventive-bone-mass"] = CodesWithoutCostSharing(),
        // Transmittal R13910OTN, requirement 2.1 for NCD 150.3, names the codes as a range.
        ["preventive-bone-strength"] = new(@"(?<words>Contractors shall waive co- ?insurance and deductible for bone \(mineral\) density studies for CPT codes (?<ranges>[0-9]{4}[0-9A-Z] ?[-–] ?[0-9]{4}[0-9A-Z])(?![0-9A-Za-z]))", RegexOptions.CultureInvariant),
        ["preventive-colorectal"] = CodesWithoutCostSharing(),
        ["preventive-lung-cancer"] = CodesWithoutCostSharing(),
        ["preventive-mammography"] = CodesWithoutCostSharing(),
        ["preventive-nutrition-therapy"] = CodesWithoutCostSharing(),
        ["preventive-tobacco"] = CodesWithoutCostSharing(),
        ["reduced-services"] = Quoted("significantly less than usually required may be billed with the {0} modifier"),
        // Chapter 4 heads each repeat modifier's definition the same way (section 20.6.5).
        ["repeat-by-other-practitioner"] = Defined("Repeat procedure by another physician or other qualified health care professional"),
        ["repeat-by-same-practitioner"] = Defined("Repeat procedure or service by same physician or other qualified health care professional"),
        ["return-to-operating-room"] = Quoted("physicians use CPT modifier {0} for these return trips"),

        // Transmittal R14071OTN's summary names the visits as ranges of codes, and the modifier.
        ["same-day-visit-codes"] = new(@"(?<words>office/outpatient Evaluation and Management \(E/M\) services, Current Procedural Technology \(CPT\) codes (?<ranges>[0-9]{5} ?[-–] ?[0-9]{5}(?:, ?[0-9]{5} ?[-–] ?[0-9]{5})*))", RegexOptions.CultureInvariant),
        ["same-day-visit-modifier"] = new(@"(?<words>in conjunction with an E/M visit on the same day when billed with modifier (?<modifier>[0-9A-Z]{2})(?![0-9A-Za-z]))", RegexOptions.CultureInvariant),
        // Transmittal R11772OTN lists surgery as a range and G0500, which the engine knows, and these two by their codes.
        ["screening-support"] = new(@"(?<words>submitted on the line item with HCPCS codes [0-9]{5} ?[-–] ?[0-9]{5}, G0500, (?<named>[0-9]{5}), or CPT code (?<named>[0-9]{5}) for diagnostic colonoscopy)", RegexOptions.CultureInvariant),
        ["separate-payment"] = new(@"(?<words>Separate payment is allowed for visits and procedures billed with modifier (?<list>[^.]{1,120})\.)", RegexOptions.CultureInvariant),
        ["surgical-care-only"] = Field("Intraoperative Percentage"),
        ["team-surgeons"] = Field("Team Surgeons"),

        // Chapter 4 heads each discontinued procedure modifier's definition with the modifier and a colon (section 20.6.4).
        ["terminated-after-anesthesia"] = Defined("Discontinued outpatient hospital/ambulatory surgery center (ASC) procedure after administration of anesthesia"),
        ["terminated-before-anesthesia"] = Defined("Discontinued outpatient hospital/ambulatory surgery center (ASC) procedure prior to the administration of anesthesia"),
        ["unusual-services"] = Quoted("significantly greater than usually required may be billed with the {0} modifier"),

        // Transmittal R13753CP names the visits as codes and ranges, and lists the services in a table to its end.
        ["visit-complexity-codes"] = new(@"(?<words>may be reported with any O/O E/M visit level \(CPT codes (?<mixed>[0-9A-Z ,–-]{5,120})\) and home or residence E/M visit level \(CPT codes (?<mixed>[0-9A-Z ,–-]{5,120})\))", RegexOptions.CultureInvariant),
        ["visit-complexity-services"] = new(@"(?<words>Short or Long Descriptor)(?<table>.*)", RegexOptions.CultureInvariant),
    };

    /// <summary>The roles the reader has words for, so a test can hold it to the list of roles.</summary>
    public static IReadOnlyCollection<string> Roles => Patterns.Keys;

    /// <summary>Whether a document names payment modifiers.</summary>
    public static bool Reads(string document) => PaymentModifiers.Roles.Any(r => r.Document == document);

    /// <summary>Reads each role of the document from its section.</summary>
    public static IReadOnlyList<PaymentModifierReading> Read(string document, IReadOnlyList<Chunk> chunks) =>
        [.. PaymentModifiers.Roles.Where(r => r.Document == document).Select(role => ReadRole(role, chunks.Where(c => c.Section == role.Section).ToList()))];

    private static PaymentModifierReading ReadRole(PaymentModifierRole role, IReadOnlyList<Chunk> section)
    {
        // One text for the section, with each chunk's start, so a match can say which page it is on.
        var text = new StringBuilder();
        var starts = new List<(int At, int Page)>();
        foreach (var chunk in section)
        {
            starts.Add((text.Length, chunk.FirstPage));
            text.Append(Clean(chunk.Text)).Append(' ');
        }

        var match = Patterns[role.Role].Match(text.ToString());
        var modifiers = match.Success ? Modifiers(match) : [];
        if (modifiers.Count == 0)
        {
            return new PaymentModifierReading(role.Role, [], null, role.Section, null);
        }

        var page = starts.Last(s => s.At <= match.Index).Page;
        var words = match.Groups["words"].Value;
        return new PaymentModifierReading(role.Role, modifiers, words.Length > 2000 ? words[..2000] : words, role.Section, page);
    }

    private static List<string> Modifiers(Match match) =>
        match.Groups["ranges"].Success ? Expand(match.Groups["ranges"].Value)
        : match.Groups["mixed"].Success ? [.. Mixed(string.Join(',', match.Groups["mixed"].Captures.Select(c => c.Value))).Distinct()]
        : match.Groups["table"].Success ? [.. TableCode().Matches(match.Groups["table"].Value).Select(m => m.Groups["code"].Value).Distinct()]
        : match.Groups["codes"].Success ? [.. ListedCode().Matches(match.Groups["codes"].Value).Select(m => m.Groups["code"].Value).Distinct()]
        : match.Groups["named"].Success ? [.. match.Groups["named"].Captures.Select(c => c.Value).Distinct()]
        : match.Groups["modifier"].Success ? [match.Groups["modifier"].Value]
        : [.. Token().Matches(match.Groups["list"].Value).Select(m => m.Groups["modifier"].Value).Distinct()];

    // Codes and ranges of codes, separated by commas; nothing when a range is a misread.
    private static List<string> Mixed(string list)
    {
        var parts = list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(part => Range().IsMatch(part) ? Expand(part) : SingleCode().IsMatch(part) ? [part] : []).ToList();
        return parts.Any(p => p.Count == 0) ? [] : [.. parts.SelectMany(p => p)];
    }

    // Every code of each range, in order; nothing when a range runs backwards, mixes endings or passes 100 codes, which no list of visits
    // does, so a misread is reported as not found.
    private static List<string> Expand(string ranges)
    {
        var codes = new List<string>();
        foreach (Match range in Range().Matches(ranges))
        {
            // Some codes end in a letter, which both ends of a range share.
            var (from, to) = (range.Groups["first"].Value, range.Groups["last"].Value);
            var letter = char.IsAsciiLetter(from[^1]) ? from[^1..] : string.Empty;
            if (char.IsAsciiLetter(to[^1]) ? !to.EndsWith(letter, StringComparison.Ordinal) || letter.Length == 0 : letter.Length > 0)
            {
                return [];
            }

            var (first, last) = (int.Parse(from[..^letter.Length], CultureInfo.InvariantCulture), int.Parse(to[..^letter.Length], CultureInfo.InvariantCulture));
            if (last < first || last - first >= 100)
            {
                return [];
            }

            codes.AddRange(Enumerable.Range(first, last - first + 1).Select(c => c.ToString(letter.Length > 0 ? "D4" : "D5", CultureInfo.InvariantCulture) + letter));
        }

        return [.. codes.Distinct()];
    }

    // The table's header and its length and position columns are layout, not words.
    private static string Clean(string text) =>
        Spaces().Replace(Layout().Replace(text, " "), " ").Trim();

    private static Regex Field(string name) =>
        new($@"(?<words>{Regex.Escape(name)} \(Modifiers? (?<list>[^)]{{1,60}})\))", RegexOptions.CultureInvariant);

    private static Regex Defined(string words) =>
        new($@"(?<words>(?<![0-9A-Za-z])(?<modifier>[0-9A-Z]{{2}}): {Regex.Escape(words)})", RegexOptions.CultureInvariant);

    private static Regex Quoted(string words) =>
        new($"(?<words>{Regex.Escape(words).Replace(@"\{0}", @"[“""]-?(?<modifier>[0-9A-Z]{2})[”""]", StringComparison.Ordinal)})", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"FIELD NAME & DESCRIPTION LENGTH &|\bPIC\b|\bPosition\b|\b[0-9]+ Pic \([xX9]\)[0-9]+ [0-9]+(-[0-9]+)?|\b[0-9]+ Pic 9v9\([0-9]+\) [0-9]+(-[0-9]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Layout();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex("(?<first>[0-9]{4}[0-9A-Z]) ?[-–] ?(?<last>[0-9]{4}[0-9A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex Range();

    // A preventive services page lists its CPT codes under a heading of their own, before the diagnosis codes, and counts
    // only where the patient pays nothing (ADR 0052).
    [GeneratedRegex("(?<words>CPT Codes? (?<codes>.*?)) ICD-10 Codes? .*?Patient Pays No copayment, coinsurance, or deductible", RegexOptions.CultureInvariant)]
    private static partial Regex CodesWithoutCostSharing();

    // A Level I code and the dash before its description; a code mentioned in a note has none.
    [GeneratedRegex("(?<![0-9A-Za-z])(?<code>[0-9]{4}[0-9A-Z]) ?—", RegexOptions.CultureInvariant)]
    private static partial Regex ListedCode();

    // A Level I code that heads a row of a table, before its descriptor.
    [GeneratedRegex("(?<![0-9A-Za-z.])(?<code>[0-9]{4}[0-9A-Z]) (?=[A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex TableCode();

    [GeneratedRegex("^[0-9]{4}[0-9A-Z]$", RegexOptions.CultureInvariant)]
    private static partial Regex SingleCode();

    // A modifier in a list: on its own, after a hyphen, or in quotes, never inside a longer word.
    [GeneratedRegex(@"(?<![0-9A-Za-z])-?(?<modifier>[0-9A-Z]{2})(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
