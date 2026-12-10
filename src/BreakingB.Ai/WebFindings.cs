using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BreakingB.Engine;

namespace BreakingB.Ai;

/// <summary>What one web lookup field asks for (AI-04).</summary>
public static class LookupFields
{
    public const string Code = "code";
    public const string Description = "description";
    public const string Rate = "rate";

    public static readonly IReadOnlyList<string> All = [Code, Description, Rate];
}

/// <summary>
/// What is looked up, already resolved locally: a phrase for a code, or a code with its date, and for a rate the state,
/// contractor and locality from the ZIP code (never the ZIP code itself), the setting and the modifiers.
/// </summary>
public sealed record Wanted(string Field, string? Code, string? Phrase, DateOnly DateOfService)
{
    public string? State { get; init; }

    public string? Contractor { get; init; }

    public string? Locality { get; init; }

    /// <summary>facility, nonFacility or notApplicable.</summary>
    public string Setting { get; init; } = Settings.NotApplicable;

    public IReadOnlyList<string> Modifiers { get; init; } = [];

    /// <summary>The payment system a supplied rate for the line belongs to, when the engine names one.</summary>
    public string? PaymentSystem { get; init; }

    /// <summary>Whether a rate found would be offered as <b>Use this rate</b>: the code is in the catalog for the date (ENG-13).</summary>
    public bool RateUsable { get; init; }

    /// <summary>The key identical lookups share (AI-04 merging): everything but the line.</summary>
    public string Key => string.Join('|', Field, Code, Phrase, DateOfService.ToString("O", CultureInfo.InvariantCulture), State, Contractor, Locality, Setting, string.Join(',', Modifiers.Order(StringComparer.Ordinal)));

    /// <summary>Exactly the fields sent to Foundry, as the approval preview lists them (AI-04).</summary>
    public IReadOnlyDictionary<string, string> Sent()
    {
        var sent = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (Phrase is not null)
        {
            sent["phrase"] = Phrase;
        }

        if (Code is not null)
        {
            sent["code"] = Code;
        }

        sent["year"] = DateOfService.Year.ToString(CultureInfo.InvariantCulture);
        if (Field == LookupFields.Rate)
        {
            Add(sent, "state", State);
            Add(sent, "contractor", Contractor);
            Add(sent, "locality", Locality);
            sent["setting"] = Setting;
            if (Modifiers.Count > 0)
            {
                sent["modifiers"] = string.Join(' ', Modifiers);
            }
        }

        return sent;
    }

    private static void Add(SortedDictionary<string, string> sent, string name, string? value)
    {
        if (value is not null)
        {
            sent[name] = value;
        }
    }

    public static class Settings
    {
        public const string Facility = "facility";
        public const string NonFacility = "nonFacility";
        public const string NotApplicable = "notApplicable";
    }
}

/// <summary>What the model read from a passage, in the strict extraction schema (ai.md, Extraction schema).</summary>
public sealed record Extracted
{
    public string Passage { get; init; } = "";

    public string Code { get; init; } = "";

    public string? Description { get; init; }

    public string? Amount { get; init; }

    public string? AmountType { get; init; }

    public string? Unit { get; init; }

    public string? EffectiveFrom { get; init; }

    public string? EffectiveTo { get; init; }

    public string? State { get; init; }

    public string? Locality { get; init; }

    public string? Setting { get; init; }

    public IReadOnlyList<string> Modifiers { get; init; } = [];

    public string Quote { get; init; } = "";
}

/// <summary>A finding Breaking B checked against the page it fetched: verified only when every check passes on a CMS or contractor page.</summary>
public sealed record Checked(Extracted Found, decimal? Amount, DateOnly? From, DateOnly? To, string Quote, IReadOnlyList<string> Failed)
{
    public bool Verified => Failed.Count == 0;
}

/// <summary>
/// Passage selection, the extraction schema and the deterministic checks of web lookup (AI-04). Model output is a
/// candidate only: a finding stands only when its quote is on the fetched page, and is verified only when the code,
/// amount, dates, place, setting and modifiers on that page all match the request.
/// </summary>
public static partial class WebFindings
{
    public const int LongestQuote = 200;
    public const int MostPassages = 8;
    public const int PassageReach = 600;
    public const int MostCandidates = 5;

    public static readonly BinaryData Schema = BinaryData.FromString(
        """
        {
          "type": "object",
          "properties": {
            "findings": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "passage": { "type": "string" },
                  "code": { "type": "string" },
                  "description": { "type": ["string", "null"] },
                  "amount": { "type": ["string", "null"] },
                  "amountType": { "type": ["string", "null"], "enum": ["feeSchedule", "paymentLimit", "contractorFee", null] },
                  "unit": { "type": ["string", "null"] },
                  "effectiveFrom": { "type": ["string", "null"] },
                  "effectiveTo": { "type": ["string", "null"] },
                  "state": { "type": ["string", "null"] },
                  "locality": { "type": ["string", "null"] },
                  "setting": { "type": ["string", "null"], "enum": ["facility", "nonFacility", "notApplicable", null] },
                  "modifiers": { "type": "array", "items": { "type": "string" } },
                  "quote": { "type": "string" }
                },
                "required": ["passage", "code", "description", "amount", "amountType", "unit", "effectiveFrom", "effectiveTo", "state", "locality", "setting", "modifiers", "quote"],
                "additionalProperties": false
              }
            }
          },
          "required": ["findings"],
          "additionalProperties": false
        }
        """);

    /// <summary>Whether text may hold Level I content: a Level I-shaped word or a mention of CPT (DOC-02).</summary>
    public static bool MayHoldLevelOne(string text) => CodeShape.MayQuoteLevelOne(text) || Mention().IsMatch(text);

    /// <summary>
    /// The parts of a page worth sending: around each place the code appears, or, for a phrase, the parts sharing the
    /// most of its words. A part that may hold Level I content is left out unless the instance may send it.
    /// </summary>
    public static IReadOnlyList<string> Passages(string text, Wanted wanted, bool levelOneAllowed)
    {
        var passages = new List<string>();
        if (wanted.Code is { } code)
        {
            var spans = new List<(int Start, int End)>();
            foreach (Match match in Regex.Matches(text, $@"(?<![0-9A-Za-z]){Regex.Escape(code)}(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                var start = Math.Max(0, match.Index - PassageReach);
                var end = Math.Min(text.Length, match.Index + match.Length + PassageReach);
                if (spans.Count > 0 && start <= spans[^1].End)
                {
                    spans[^1] = (spans[^1].Start, end);
                }
                else
                {
                    spans.Add((start, end));
                }
            }

            passages.AddRange(spans.Select(s => text[s.Start..s.End]));
        }
        else if (wanted.Phrase is { } phrase)
        {
            var words = Words(phrase);
            passages.AddRange(Enumerable.Range(0, (text.Length + (2 * PassageReach) - 1) / (2 * PassageReach))
                .Select(i => text.Substring(i * 2 * PassageReach, Math.Min(2 * PassageReach, text.Length - (i * 2 * PassageReach))))
                .Select(part => (Part: part, Score: words.Count(w => part.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Where(p => p.Score > 0)
                .OrderByDescending(p => p.Score)
                .Take(3)
                .Select(p => p.Part));
        }

        return [.. passages.Where(p => levelOneAllowed || !MayHoldLevelOne(p)).Take(MostPassages)];
    }

    /// <summary>
    /// Checks one extraction against the page it cites. Null when it does not stand at all: its quote is not on the
    /// page, it is about another code, or for a rate its amount is not in the quote. Otherwise every failed check is
    /// listed; none failing on a CMS or contractor page makes it verified.
    /// </summary>
    public static Checked? Check(Extracted found, Wanted wanted, string pageText, Publisher publisher)
    {
        var quote = Clean(found.Quote);
        var page = Clean(pageText);
        if (quote.Length is 0 or > LongestQuote || !page.Contains(quote, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var code = found.Code.Trim().ToUpperInvariant();
        if (!(CodeShape.IsLevelTwo(code) || CodeShape.IsLevelOne(code)) || (wanted.Code is { } asked && code != asked))
        {
            return null;
        }

        var failed = new List<string>();
        if (!publisher.MayVerify)
        {
            failed.Add("The page is not published by CMS or a Medicare contractor.");
        }

        if (!HasWord(quote, code))
        {
            failed.Add("The quoted text does not name the code.");
        }

        if (wanted.Field is LookupFields.Code or LookupFields.Description)
        {
            var description = Clean(found.Description ?? "");
            if (description.Length == 0)
            {
                return null;
            }

            if (!page.Contains(description, StringComparison.OrdinalIgnoreCase))
            {
                failed.Add("The description is not on the page as given.");
            }

            return new Checked(found with { Code = code, Description = description }, null, null, null, quote, failed);
        }

        if (!decimal.TryParse(found.Amount?.Trim().TrimStart('$').Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            || amount <= 0 || amount > 999_999_999m || !Amounts(quote).Contains(amount))
        {
            return null;
        }

        amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (found.AmountType is null)
        {
            failed.Add("The page does not say what kind of amount it is.");
        }

        var from = Day(found.EffectiveFrom);
        var to = Day(found.EffectiveTo);
        if (from is null && to is null)
        {
            failed.Add("The page gives no dates for the amount.");
        }
        else if ((from is { } f && f > wanted.DateOfService) || (to is { } t && t < wanted.DateOfService) || (from is not null && to is not null && to < from))
        {
            failed.Add("The amount's dates do not cover the date of service.");
        }
        else if (!new[] { from, to }.OfType<DateOnly>().All(d => HasWord(page, d.Year.ToString(CultureInfo.InvariantCulture))))
        {
            failed.Add("The amount's dates are not on the page.");
        }

        if (wanted.State is { } state)
        {
            if (!string.Equals(found.State?.Trim(), state, StringComparison.OrdinalIgnoreCase))
            {
                failed.Add("The amount is not for the state of service.");
            }
            else if (!HasWord(page, state) && !(Names.TryGetValue(state, out var name) && HasWord(page, name)))
            {
                failed.Add("The state is not on the page.");
            }
        }

        if (wanted.Locality is { } locality && found.Locality is { Length: > 0 } foundLocality && foundLocality.Trim().TrimStart('0') != locality.TrimStart('0'))
        {
            failed.Add("The amount is for another locality.");
        }

        if ((found.Setting ?? Wanted.Settings.NotApplicable) != wanted.Setting)
        {
            failed.Add("The amount is for another setting.");
        }

        var modifiers = found.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).Order(StringComparer.Ordinal);
        if (!modifiers.SequenceEqual(wanted.Modifiers.Order(StringComparer.Ordinal)))
        {
            failed.Add("The amount is for other modifiers.");
        }

        return new Checked(found with { Code = code }, amount, from, to, quote, failed);
    }

    internal static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static bool HasWord(string text, string word) =>
        Regex.IsMatch(text, $@"(?<![0-9A-Za-z]){Regex.Escape(word)}(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static HashSet<decimal> Amounts(string quote) =>
        [.. Money().Matches(quote).Select(m => decimal.Parse(m.Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture))];

    private static List<string> Words(string phrase) =>
        [.. Regex.Matches(phrase, "[A-Za-z]{3,}").Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)];

    [GeneratedRegex(@"(?<![0-9.,])[0-9]{1,3}(,[0-9]{3})*(\.[0-9]+)?(?![0-9]|,[0-9])|(?<![0-9.,])[0-9]+(\.[0-9]+)?(?![0-9.,])", RegexOptions.CultureInvariant)]
    private static partial Regex Money();

    [GeneratedRegex(@"\b(CPT|AMA|American\s+Medical\s+Association|Current\s+Procedural\s+Terminology)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Mention();

    /// <summary>Postal abbreviations and the names pages use for them.</summary>
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AK"] = "Alaska",
        ["AL"] = "Alabama",
        ["AR"] = "Arkansas",
        ["AS"] = "American Samoa",
        ["AZ"] = "Arizona",
        ["CA"] = "California",
        ["CO"] = "Colorado",
        ["CT"] = "Connecticut",
        ["DC"] = "District of Columbia",
        ["DE"] = "Delaware",
        ["FL"] = "Florida",
        ["GA"] = "Georgia",
        ["GU"] = "Guam",
        ["HI"] = "Hawaii",
        ["IA"] = "Iowa",
        ["ID"] = "Idaho",
        ["IL"] = "Illinois",
        ["IN"] = "Indiana",
        ["KS"] = "Kansas",
        ["KY"] = "Kentucky",
        ["LA"] = "Louisiana",
        ["MA"] = "Massachusetts",
        ["MD"] = "Maryland",
        ["ME"] = "Maine",
        ["MI"] = "Michigan",
        ["MN"] = "Minnesota",
        ["MO"] = "Missouri",
        ["MP"] = "Northern Mariana Islands",
        ["MS"] = "Mississippi",
        ["MT"] = "Montana",
        ["NC"] = "North Carolina",
        ["ND"] = "North Dakota",
        ["NE"] = "Nebraska",
        ["NH"] = "New Hampshire",
        ["NJ"] = "New Jersey",
        ["NM"] = "New Mexico",
        ["NV"] = "Nevada",
        ["NY"] = "New York",
        ["OH"] = "Ohio",
        ["OK"] = "Oklahoma",
        ["OR"] = "Oregon",
        ["PA"] = "Pennsylvania",
        ["PR"] = "Puerto Rico",
        ["RI"] = "Rhode Island",
        ["SC"] = "South Carolina",
        ["SD"] = "South Dakota",
        ["TN"] = "Tennessee",
        ["TX"] = "Texas",
        ["UT"] = "Utah",
        ["VA"] = "Virginia",
        ["VI"] = "Virgin Islands",
        ["VT"] = "Vermont",
        ["WA"] = "Washington",
        ["WI"] = "Wisconsin",
        ["WV"] = "West Virginia",
        ["WY"] = "Wyoming",
    };
}

/// <summary>The model's reply to an extraction request.</summary>
internal sealed record ExtractionReply([property: JsonPropertyName("findings")] IReadOnlyList<Extracted> Findings);
