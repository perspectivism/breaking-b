using System.Globalization;
using System.Text.RegularExpressions;
using BreakingB.Ingestion.Download;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.Converters;
using YamlDotNet.Serialization.NamingConventions;

namespace BreakingB.Ingestion.Sources;

/// <summary>Where a dataset's releases are listed and how to recognize them (ING-11).</summary>
public sealed partial class SourceDefinition
{
    public required string Dataset { get; init; }

    public required string Title { get; init; }

    /// <summary>
    /// The pages, each an address. <c>{year}</c> in one stands for this year and the year before, for a publisher that lists
    /// what it issues each year on a page of its own: the new year's page may be missing or empty until something is on it.
    /// </summary>
    public required List<string> LandingPages { get; init; }

    /// <summary>Set when the landing page links a page for each release, which links the file.</summary>
    public string? ReleasePage { get; init; }

    /// <summary>
    /// What the landing pages are: web pages (the default), a data catalog in the federal Data Catalog Vocabulary (DCAT)
    /// format, such as data.cms.gov's, for a dataset whose own page lists no file links (ADR 0043), or a search of the
    /// Federal Register (ADR 0078).
    /// </summary>
    public CatalogFormat Catalog { get; init; }

    public required LinkRule Links { get; init; }

    /// <summary>Such as <c>/license/ama?file=&lt;path&gt;</c> (ING-21).</summary>
    public List<string> LicensePages { get; init; } = [];

    /// <summary>Raised with every change, so the newest of the built-in and the approved definitions wins.</summary>
    public required int Version { get; init; }

    /// <summary>
    /// A release in use that was read with an earlier version than this is read again at the next check, because the
    /// definition now reads more of the same file.
    /// </summary>
    public int? ReadAgainBelow { get; init; }

    /// <summary>
    /// For the amounts a document sets for a year (ADR 0078): the month and day, as in 01-01, by which a year's document is
    /// out. From then on an Admin is told when none was found and nothing else gives the year's amount, since a publisher
    /// that changes a document's title would otherwise look like one that has not published it.
    /// </summary>
    public string? ExpectedBy { get; init; }

    /// <summary>Whether that day is in the year before the one the document is for.</summary>
    public bool ExpectedYearBefore { get; init; }

    /// <summary>Other datasets needed to price with this one.</summary>
    public List<string> DependsOn { get; init; } = [];

    /// <summary>
    /// A license on the checklist the whole dataset needs (ADR 0047): <c>nucc</c> for the provider taxonomy codes. Until an
    /// Admin accepts it, nothing of the dataset is downloaded or loaded; withdrawing it removes what was.
    /// </summary>
    public string? RequiresLicense { get; init; }

    public required DownloadRule Download { get; init; }

    public required TermsRule Terms { get; init; }

    /// <summary>How to read the files. Empty: listed in the catalog, not loaded yet.</summary>
    public List<Reading.FileMapping> Files { get; init; } = [];

    /// <summary>The text it was read from, as it is exported and edited (ING-17).</summary>
    [YamlIgnore]
    public string Yaml { get; private set; } = string.Empty;

    // The parser's own words name classes of this program; an Admin needs the line and the field (ADM-05).
    private static string Explain(Exception e, string yaml)
    {
        var inner = e;
        while (inner.InnerException is { } next)
        {
            inner = next;
        }

        // A missing field is at no line.
        if (MissingFields().Match(inner.Message) is { Success: true } missing)
        {
            return $"The source definition is not valid: it needs {missing.Groups[1].Value.Replace("'", string.Empty, StringComparison.Ordinal).Replace(",", ", ", StringComparison.Ordinal)}.";
        }

        // The parser gives the line its block starts, not the tab's.
        if (inner is SyntaxErrorException && inner.Message.Contains(" tab ", StringComparison.Ordinal) && TabLine(yaml) is { } tab)
        {
            return $"The source definition is not valid at line {tab}: it is indented with a tab. Use spaces.";
        }

        // The parser puts a name set nowhere at the line its block starts.
        if (inner is AnchorNotFoundException)
        {
            return "The source definition is not valid: a value starts with *, which stands for a name set elsewhere in the text, and that name is not set.";
        }

        var line = e is YamlException { Start.Line: > 0 } at ? $" at line {at.Start.Line}" : string.Empty;
        var said = UnknownField().Match(inner.Message) is { Success: true } unknown ? $"a definition has no field named {unknown.Groups[1].Value}."
            : DuplicateField().Match(inner.Message) is { Success: true } twice ? $"the field {twice.Groups[1].Value} is there twice."
            : inner is NullReferenceException ? "the field there is empty."
            : UnknownWord().Match(inner.Message) is { Success: true } word ? $"the field there does not take the word {word.Groups[1].Value}."
            : NotTrueOrFalse().IsMatch(inner.Message) ? "the field there takes true or false."
            : inner is OverflowException || NotANumber().IsMatch(inner.Message) ? "the value there is not a number the field takes."
            : inner is FormatException && inner.Message.Contains(nameof(DateOnly), StringComparison.Ordinal) ? "a date there is not written as in 2026-12-01."
            : inner.Message.Contains("maximum depth", StringComparison.OrdinalIgnoreCase) || inner is MaximumRecursionLevelReachedException ? "it has lists or fields nested too deep."
            : inner is InvalidOperationException ? "a bracket, a brace or a quotation mark is not closed."
            : inner is SyntaxErrorException or SemanticErrorException ? "the text there is not a field and its value. Check the indentation, the colon after the field's name, and that every bracket, brace and quotation mark is closed."
            : inner.Message.Contains("BreakingB.", StringComparison.Ordinal) || inner.Message.Contains("System.", StringComparison.Ordinal) ? "the value there is not the kind its field takes."
            : inner.Message;
        return $"The source definition is not valid{line}: {said}";
    }

    // The first line indented with a tab. One in the text of a value written over several lines belongs to that text.
    private static int? TabLine(string yaml)
    {
        int? text = null;
        foreach (var (index, line) in yaml.Split('\n').Index())
        {
            var indent = line.Length - line.TrimStart(' ').Length;
            if (string.IsNullOrWhiteSpace(line) || indent > text)
            {
                continue;
            }

            if (line[indent] == '\t')
            {
                return index + 1;
            }

            text = TextFollows().IsMatch(line) ? indent : null;
        }

        return null;
    }

    [GeneratedRegex(@"[:-] +[|>][-+0-9]*\s*(#.*)?$")]
    private static partial Regex TextFollows();

    [GeneratedRegex("^The value \".*\" is not a valid YAML Boolean")]
    private static partial Regex NotTrueOrFalse();

    [GeneratedRegex("^Duplicate key (.+)$")]
    private static partial Regex DuplicateField();

    [GeneratedRegex("^Requested value '(.+)' was not found")]
    private static partial Regex UnknownWord();

    [GeneratedRegex("^The input string '.*' was not in a correct format")]
    private static partial Regex NotANumber();

    [GeneratedRegex("^Property '(.+)' not found on type ")]
    private static partial Regex UnknownField();

    [GeneratedRegex("^Missing properties, (.+) in source yaml")]
    private static partial Regex MissingFields();

    /// <summary>
    /// Reads a definition; an unknown, missing or malformed field throws <see cref="InvalidDataException"/>. Never name it
    /// Parse: the YAML library calls a type's own Parse for a text that is one word, which would call the library again
    /// without end and stop the process.
    /// </summary>
    public static SourceDefinition Read(string yaml)
    {
        SourceDefinition definition;
        try
        {
            var text = new YamlDotNet.RepresentationModel.YamlStream();
            text.Load(new StringReader(yaml));
            if (text.Documents is [{ RootNode: not YamlDotNet.RepresentationModel.YamlMappingNode }, ..])
            {
                throw new InvalidDataException("A source definition is fields and their values, a line each, such as \"dataset: ambulance\".");
            }

            if (text.Documents.Count > 1)
            {
                throw new InvalidDataException("The text holds more than one source definition, with --- between them. Save each on its own.");
            }

            definition = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .WithTypeConverter(new DateOnlyConverter(CultureInfo.InvariantCulture, false, "yyyy-MM-dd"))
                .WithEnforceRequiredMembers()
                .WithEnforceNullability()
                .Build()
                .Deserialize<SourceDefinition>(yaml) ?? throw new InvalidDataException("The source definition is empty.");
            definition.Check();
        }
        catch (Exception e) when (e is YamlException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new InvalidDataException(Explain(e, yaml), e);
        }

        definition.Yaml = yaml;
        return definition;
    }

    /// <summary>The definition's text with other landing pages and the next version; every other field as it was (ING-17).</summary>
    public string WithLandingPages(IReadOnlyList<string> pages)
    {
        var stream = new YamlDotNet.RepresentationModel.YamlStream();
        stream.Load(new StringReader(Yaml));
        var root = (YamlDotNet.RepresentationModel.YamlMappingNode)stream.Documents[0].RootNode;
        root.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("landingPages")] =
            new YamlDotNet.RepresentationModel.YamlSequenceNode(pages.Select(p => new YamlDotNet.RepresentationModel.YamlScalarNode(p)));
        root.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("version")] =
            new YamlDotNet.RepresentationModel.YamlScalarNode((Version + 1).ToString(CultureInfo.InvariantCulture));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);
        return writer.ToString().Replace("\n...\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>
    /// The definition's text with another <c>files</c> list, given as YAML, and the next version; every other field as it
    /// was, so a proposal can change how files are read but never where they come from or their terms (AI-05).
    /// </summary>
    public string WithFiles(string filesYaml)
    {
        var files = new YamlDotNet.RepresentationModel.YamlStream();
        try
        {
            files.Load(new StringReader(filesYaml));
        }
        catch (YamlException e)
        {
            throw new InvalidDataException($"The files list is not YAML: {e.Message}", e);
        }

        if (files.Documents is not [{ RootNode: YamlDotNet.RepresentationModel.YamlSequenceNode list }])
        {
            throw new InvalidDataException("The files list must be one YAML list.");
        }

        var stream = new YamlDotNet.RepresentationModel.YamlStream();
        stream.Load(new StringReader(Yaml));
        var root = (YamlDotNet.RepresentationModel.YamlMappingNode)stream.Documents[0].RootNode;
        root.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("files")] = list;
        root.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("version")] =
            new YamlDotNet.RepresentationModel.YamlScalarNode((Version + 1).ToString(CultureInfo.InvariantCulture));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);
        return writer.ToString().Replace("\n...\n", "\n", StringComparison.Ordinal);
    }

    private const string YearMark = "{year}";

    /// <summary>The landing pages to read in a year, each year's own page newest first, and whether each may still be missing or empty.</summary>
    internal IReadOnlyList<(Uri Address, bool MayBeEmpty)> PagesIn(int year) =>
    [
        .. LandingPages.SelectMany(p => p.Contains(YearMark, StringComparison.Ordinal)
            ? new[] { (InYear(p, year), true), (InYear(p, year - 1), false) }
            : [(new Uri(p), false)]),
    ];

    /// <summary>The day of a year by which its document is out; none where the definition does not say.</summary>
    internal DateOnly? ExpectedFor(int year) => ExpectedBy is { } day ? DayOf(day, ExpectedYearBefore ? year - 1 : year) : null;

    private static DateOnly? DayOf(string monthAndDay, int year) =>
        DateOnly.TryParseExact($"{year:0000}-{monthAndDay}", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>The amount its document sets, as data/rules/policy.json names it; none for any other dataset.</summary>
    internal string? YearlyValue => Files.FirstOrDefault(f => f.Table == "yearly_value")?.Fields.GetValueOrDefault("name")?.Value;

    private static Uri InYear(string page, int year) => new(page.Replace(YearMark, year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

    /// <summary>Definitions can come from outside the build (ING-15), so a pattern must never run away.</summary>
    internal static Regex Pattern(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>The dataset the NUCC notice covers (EDI-01).</summary>
    internal const string TaxonomyDataset = "provider-taxonomy";

    /// <summary>The code editor's files, which CMS serves under a license of their own (ADR 0047, ADR 0049).</summary>
    internal const string CodeEditorDataset = "ioce";

    private void Check()
    {
        // An empty quote would be found on any page, whatever its terms.
        if (new[] { Dataset, Title, Terms.Quote }.Any(t => PageText.Clean(t).Length == 0))
        {
            throw new InvalidDataException("dataset, title and terms.quote cannot be blank.");
        }

        if (!Uri.IsWellFormedUriString(Terms.Source, UriKind.Absolute))
        {
            throw new InvalidDataException("terms.source must be an address.");
        }

        // The parser lets a list have empty entries.
        if (new[] { DependsOn, LicensePages }.Any(l => l.Any(string.IsNullOrWhiteSpace)) || Files.Any(f => f is null)
            || new[] { Links.Exclude, Links.Published, Links.Effective, Links.Address, Links.Name, Links.PartOf, Links.FileText, Links.Row, ReleasePage }.Any(p => p is not null && string.IsNullOrWhiteSpace(p)))
        {
            throw new InvalidDataException("The source definition has a blank entry.");
        }

        // The withdrawal removes the crosswalk by dataset (EDI-01), so the license goes with the dataset, not with the edit.
        if ((Dataset == TaxonomyDataset) != (RequiresLicense == BreakingB.Admin.LicenseIds.Nucc) || RequiresLicense is not (null or BreakingB.Admin.LicenseIds.Nucc))
        {
            throw new InvalidDataException($"{TaxonomyDataset} needs requiresLicense: nucc, and no other dataset can have requiresLicense.");
        }

        // Without it, the license CMS shows for the code editor's files would be taken for the AMA's.
        if (Dataset == CodeEditorDataset && !Terms.OwnLicense)
        {
            throw new InvalidDataException($"{CodeEditorDataset} needs terms.ownLicense: true, as CMS shows a license of its files' own.");
        }

        if (LandingPages.Count == 0 || !LandingPages.All(p => Uri.IsWellFormedUriString(p?.Replace(YearMark, "2000", StringComparison.Ordinal), UriKind.Absolute)))
        {
            throw new InvalidDataException("landingPages must list at least one address, and only addresses.");
        }

        var groups = Pattern(Links.Text).GetGroupNames();
        var effective = Links.Effective is { } e ? Pattern(e).GetGroupNames() : [];
        var heading = Links.Heading is { } h ? Pattern(h).GetGroupNames() : [];
        var inAddress = Links.Address is { } addressPattern ? Pattern(addressPattern).GetGroupNames() : [];
        if (!groups.Contains("year") && !effective.Contains("year") && !heading.Contains("year") && !inAddress.Contains("year"))
        {
            throw new InvalidDataException("links.text has no (?<year>) group, and neither links.effective, links.heading nor links.address gives one.");
        }

        if (Links.FileText is not null && ReleasePage is null)
        {
            throw new InvalidDataException("links.fileText is for a release page, so it needs releasePage.");
        }

        if (Links.StartsOn is { } startsOn && (ReleasePage is null || !Pattern(startsOn).GetGroupNames().Contains("date")))
        {
            throw new InvalidDataException("links.startsOn is read on a release page, so it needs releasePage and a (?<date>) group.");
        }

        foreach (var pattern in new[] { Links.Exclude, Links.Published, Links.Address, Links.FileText, Links.Row, ReleasePage }.OfType<string>())
        {
            _ = Pattern(pattern);
        }

        // A template may name only groups a pattern has.
        var known = groups.Concat(effective).Concat(heading).Concat(Links.Address is { } a ? Pattern(a).GetGroupNames() : []).Append("quarter").ToHashSet();
        foreach (var template in new[] { Links.Name, Links.PartOf }.OfType<string>())
        {
            if (LinkRule.Placeholder.Matches(template).Select(m => m.Groups["group"].Value).FirstOrDefault(g => !known.Contains(g)) is { } unknown)
            {
                throw new InvalidDataException($"links has no ({unknown}) group for {{{unknown}}}.");
            }
        }

        if (Links.PartOf is not null && Links.Name is null)
        {
            throw new InvalidDataException("links.partOf needs links.name, so each part has a name of its own.");
        }

        if (Download.MinimumBytes <= 0 || Download.MaximumBytes <= Download.MinimumBytes)
        {
            throw new InvalidDataException("download needs a minimum and a larger maximum size.");
        }

        Files.ForEach(f => f.Check());
        // A table may change files over the years: each file then states the dates it is for, and they do not overlap.
        foreach (var table in Files.GroupBy(f => f.Table).Where(g => g.Count() > 1))
        {
            var spans = table.Select(f => (From: f.AbsentBefore ?? DateOnly.MinValue, To: f.AbsentFrom ?? DateOnly.MaxValue)).OrderBy(s => s.From).ToList();
            if (table.Any(f => f.AbsentBefore is null && f.AbsentFrom is null) || spans.Zip(spans.Skip(1)).Any(p => p.Second.From < p.First.To))
            {
                throw new InvalidDataException($"Each table is filled from one file for any date: {table.Key}.");
            }
        }

        if (Files.Count > 0 && Files.All(f => f.Dates.OtherFiles))
        {
            throw new InvalidDataException("No file states the dates.");
        }

        // The filtered copy (CPT-09) is text, so a workbook is read only where nothing of it is kept without a license.
        if (Terms.LevelOne != LevelOneContent.Absent && !Terms.LicenseRequired && Files.Any(f => !f.LicensedOnly && f.Format is (Reading.MappedFormat.Excel or Reading.MappedFormat.Parquet)))
        {
            throw new InvalidDataException("A workbook or Parquet file cannot be read from a release that may hold Level I content.");
        }

        // Terms that are a license cover Level I rows, which a filtered copy leaves out (CPT-12).
        if (Terms.License && (Terms.LevelOne == LevelOneContent.Absent || LicensePages.Count > 0 || Terms.LicenseRequired))
        {
            throw new InvalidDataException("terms.license is for a file with Level I content and no license page: not with levelOne absent, licensePages or licenseRequired.");
        }

        if (Terms.AmaLicense && (Terms.LevelOne == LevelOneContent.Absent || LicensePages.Count > 0 || Terms.LicenseRequired || Terms.License))
        {
            throw new InvalidDataException("terms.amaLicense is for a file with Level I content and no license page or terms that are a license: not with levelOne absent, licensePages, licenseRequired or terms.license.");
        }

        // A license of the dataset's own is the one its license page shows, for files that need it (ING-21).
        if (Terms.OwnLicense && (!Terms.LicenseRequired || LicensePages.Count == 0))
        {
            throw new InvalidDataException("terms.ownLicense is for files that need a license page's license: it needs licensePages and licenseRequired.");
        }

        // A catalog lists one plain file for each release, under the release's title.
        if (Catalog == CatalogFormat.Dcat && (ReleasePage is not null || LicensePages.Count > 0 || Download.Format != DownloadFormat.Text || Terms.LicenseRequired))
        {
            throw new InvalidDataException("A dcat catalog lists plain files: it takes no releasePage, licensePages or terms.licenseRequired, and download.format text.");
        }

        if (Catalog == CatalogFormat.FederalRegister && (ReleasePage is not null || LicensePages.Count > 0 || Download.Format != DownloadFormat.Page || Terms.LicenseRequired))
        {
            throw new InvalidDataException("A federalRegister catalog lists notices as web pages: it takes no releasePage, licensePages or terms.licenseRequired, and download.format page.");
        }

        // Checked in a year that is no leap year, so the day exists in every year.
        if (ExpectedBy is { } expected && (YearlyValue is null || DayOf(expected, 2001) is null))
        {
            throw new InvalidDataException("expectedBy is for an amount a document sets for a year, and is a month and day such as \"01-31\".");
        }

        if (ExpectedYearBefore && ExpectedBy is null)
        {
            throw new InvalidDataException("expectedYearBefore goes with expectedBy.");
        }

        if (Links.Row is not null && Catalog != CatalogFormat.Html)
        {
            throw new InvalidDataException("links.row is for web pages whose links are in a table.");
        }

        if (LicensePages.Any(p => !p.StartsWith('/') || !p.EndsWith("=<path>", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("A license page must look like /page?name=<path>.");
        }

        if (Terms.LicenseRequired && LicensePages.Count == 0)
        {
            throw new InvalidDataException("terms.licenseRequired needs a license page.");
        }
    }
}

/// <summary>Case-insensitive patterns for a release's link.</summary>
public sealed class LinkRule
{
    /// <summary>
    /// The whole link text. The <c>year</c> group is required; <c>month</c> and <c>quarter</c> (A to D or
    /// 1 to 4) are optional, and a <c>stated</c> group is the year the data is for, where the link says so. A link that
    /// matches a <c>replaces</c> group, such as CMS's RVU24AR, is a release that replaces the one for the same period: it is
    /// listed after it, so it is used where both apply, whatever their order on the page. A number in the group ranks
    /// replacements of the same period: RVU18AR1 after RVU18AR.
    /// </summary>
    public required string Text { get; init; }

    /// <summary>Found in the link's address or the text around it: not a release, such as a preliminary file.</summary>
    public string? Exclude { get; init; }

    /// <summary>
    /// For links in a table: found in the text of the link's row, which is then the text around the link. A page whose table
    /// lists links as <see cref="Text"/> describes, and no row this matches, has nothing new, for a list of everything a
    /// publisher issues, such as CMS's transmittals (ADR 0078).
    /// </summary>
    public string? Row { get; init; }

    /// <summary>The publication date in the text around the link, as a <c>date</c> group (month/day/year, "Month d, yyyy" or yyyy-mm-dd).</summary>
    public string? Published { get; init; }

    /// <summary>
    /// In the text around the link, the date the release takes effect, as <c>year</c> and <c>month</c> groups (a name, an
    /// abbreviation or a number), for links whose text has no year.
    /// </summary>
    public string? Effective { get; init; }

    /// <summary>
    /// In the nearest heading above the link, the date the release takes effect, as <c>year</c> and <c>month</c> groups, for
    /// pages that list each period's files under a heading such as "October 2026" and whose link text has no year. Bold
    /// words the pattern matches count as a heading, as some pages label their older periods.
    /// </summary>
    public string? Heading { get; init; }

    /// <summary>
    /// In the link's address, more groups for <see cref="Name"/> and <see cref="PartOf"/>, such as a part number, and the
    /// <c>year</c> where neither the link text nor the text around it gives one.
    /// </summary>
    public string? Address { get; init; }

    /// <summary>
    /// The release's name, from <c>{group}</c> placeholders of the patterns and <c>{quarter}</c>, where the link text is not a
    /// name to show, for example because it quotes codes. Without it, the link text is the name.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// For a release published as several files, each a part of one whole: the whole's name, from the same placeholders. A
    /// part serves only when every part listed under the same whole is published (ING-20: no part stands in for the whole).
    /// </summary>
    public string? PartOf { get; init; }

    /// <summary>
    /// The whole text of the file's link on a release's own page, where it is not the release's name, such as "Addendum B -
    /// Updated 10/15/2026" on a page for one quarter.
    /// </summary>
    public string? FileText { get; init; }

    /// <summary>
    /// On a replacing release's own page, the day it takes effect, as a <c>date</c> group ("Month d, yyyy" or
    /// month/day/year). The release covers its period from that day, such as "rates effective March 9, 2024" within the
    /// first quarter; a replacing release whose page states no such day is held, since the days it replaces are unknown.
    /// </summary>
    public string? StartsOn { get; init; }

    internal static readonly Regex Placeholder = new(@"\{(?<group>[a-z]+)\}", RegexOptions.CultureInvariant);
}

/// <summary>What a download must look like (ING-21).</summary>
public sealed class DownloadRule
{
    public required long MinimumBytes { get; init; }

    public required long MaximumBytes { get; init; }

    /// <summary>
    /// A ZIP file, as CMS publishes; one plain text file, as the Census Bureau publishes its relationship files; or one
    /// document, a web page or a PDF, whose sentences are read (<see cref="Reading.MappedFormat.Words"/>).
    /// </summary>
    public DownloadFormat Format { get; init; }
}

/// <summary>What a source's landing pages are.</summary>
public enum CatalogFormat
{
    /// <summary>Web pages whose links are the releases.</summary>
    Html,

    /// <summary>A DCAT catalog in JSON: each dataset whose title the link text matches is a release, its CSV distribution the file.</summary>
    Dcat,

    /// <summary>
    /// A search of the Federal Register through its public interface, in JSON: each document whose title the link text matches
    /// is a release, its text on govinfo.gov, the Government Publishing Office's site, the file.
    /// </summary>
    FederalRegister,
}

public enum DownloadFormat
{
    Zip,
    Text,

    /// <summary>A web page.</summary>
    Page,
    Pdf,
}

/// <summary>What the source's terms allow (ING-20). Without a verification date, nothing is retrieved.</summary>
public sealed class TermsRule
{
    /// <summary>Where the terms are stated.</summary>
    public required string Source { get; init; }

    /// <summary>Words on that page the permission rests on. Without them there, the terms have changed.</summary>
    public required string Quote { get; init; }

    /// <summary>
    /// A CSS selector for the part of the page that states the terms, for a site whose pages have no <c>main</c> element.
    /// </summary>
    public string Part { get; init; } = "main";

    public DateOnly? VerifiedOn { get; init; }

    public bool MayRetrieve { get; init; }

    public bool MayStore { get; init; }

    public bool MayUse { get; init; }

    public bool MayServeFile { get; init; }

    /// <summary>
    /// Whether retrieval needs an accepted license whatever the link's route (ING-20): for a file linked directly, the
    /// license page of the first <see cref="SourceDefinition.LicensePages"/> form for its path is the one accepted.
    /// </summary>
    public bool LicenseRequired { get; init; }

    /// <summary>
    /// Whether these terms are the license for the files' Level I rows (CPT-12): a Medicare contractor whose files link
    /// directly, with no license page. Breaking B keeps the page's text for an Admin to accept on the license checklist,
    /// and keeps the Level I rows only while that text is accepted beside the AMA license.
    /// </summary>
    public bool License { get; init; }

    /// <summary>
    /// Whether the files' Level I rows are used under the AMA license accepted for CMS's other files (CPT-02, ADR 0073): the
    /// publisher links the file directly and shows no license page for its path. The rows are kept only while that license holds.
    /// </summary>
    public bool AmaLicense { get; init; }

    /// <summary>
    /// Whether the license page shows a license of the dataset's own rather than the AMA's, such as CMS's joint license
    /// for CPT and the AHA's UB-04 data (ING-21): its text is kept under the dataset's id, for an Admin to accept on the
    /// license checklist, and only that acceptance lets the files in.
    /// </summary>
    public bool OwnLicense { get; init; }

    internal bool Permits => VerifiedOn is not null && MayRetrieve && MayStore && MayUse;

    /// <summary>Whether the files hold Level I content. Unknown counts as present (CPT-09).</summary>
    public LevelOneContent LevelOne { get; init; }
}

public enum LevelOneContent
{
    Unknown,
    Absent,
    Present,
}
