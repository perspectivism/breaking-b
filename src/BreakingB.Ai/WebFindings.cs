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

    /// <summary>A provider's published self-pay price, for a service Medicare does not pay (PS-11).</summary>
    public const string PriceReference = "priceReference";

    public static readonly IReadOnlyList<string> All = [Code, Description, PriceReference, Rate];
}

/// <summary>
/// What is looked up, already resolved locally: a phrase for a code, or a code with its date, and for a rate the state,
/// contractor and locality from the ZIP code (never the ZIP code itself), the setting and the modifiers. A price
/// reference adds the state, the setting and the provider the user named, if any.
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

    /// <summary>For a price reference: the provider the user named, if any.</summary>
    public string? Provider { get; init; }

    /// <summary>The key identical lookups share (AI-04 merging): everything but the line.</summary>
    public string Key => string.Join('|', Field, Code, Phrase, DateOfService.ToString("O", CultureInfo.InvariantCulture), State, Contractor, Locality, Setting, string.Join(',', Modifiers.Order(StringComparer.Ordinal)), Provider);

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
        else if (Field == LookupFields.PriceReference)
        {
            Add(sent, "state", State);
            sent["setting"] = Setting;
            Add(sent, "provider", Provider);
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

    /// <summary>For a price: the provider that publishes it.</summary>
    public string? Provider { get; init; }

    public string Quote { get; init; } = "";
}

/// <summary>A finding Breaking B checked against the page it fetched: verified only when every check passes on a CMS or contractor page.</summary>
/// <remarks><see cref="Extracted.Unit"/> is kept only when the page states it as given (AI-07: model text has no authority).</remarks>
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

    /// <summary>
    /// The kinds of amount a Medicare rate can be (ENG-13 condition 3). A provider's self-pay price is a price reference
    /// (PS-11), never a rate, so an extraction that says it is one does not stand as a rate.
    /// </summary>
    public static readonly IReadOnlySet<string> RateKinds = new HashSet<string>(StringComparer.Ordinal) { "contractorFee", "feeSchedule", "paymentLimit" };

    /// <summary>
    /// Level II modifiers that choose which of a code's amounts applies: new, rented or used equipment, and the technical
    /// component. A quote naming one the request does not have is about another amount.
    /// </summary>
    private static readonly string[] AmountModifiers = ["NU", "RR", "TC", "UE"];

    /// <summary>The payment systems whose rates differ by locality.</summary>
    private static readonly string[] ByLocality = ["anesthesia", "physician-fee-schedule"];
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
                  "amountType": { "type": ["string", "null"], "enum": ["feeSchedule", "paymentLimit", "contractorFee", "selfPayPrice", null] },
                  "unit": { "type": ["string", "null"] },
                  "effectiveFrom": { "type": ["string", "null"] },
                  "effectiveTo": { "type": ["string", "null"] },
                  "state": { "type": ["string", "null"] },
                  "locality": { "type": ["string", "null"] },
                  "setting": { "type": ["string", "null"], "enum": ["facility", "nonFacility", "notApplicable", null] },
                  "modifiers": { "type": "array", "items": { "type": "string" } },
                  "provider": { "type": ["string", "null"] },
                  "quote": { "type": "string" }
                },
                "required": ["passage", "code", "description", "amount", "amountType", "unit", "effectiveFrom", "effectiveTo", "state", "locality", "setting", "modifiers", "provider", "quote"],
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
    /// most of its words. A part that may hold Level I content is left out unless the instance may send it, and one with a
    /// dental code unless the ADA license is confirmed (CPT-11).
    /// </summary>
    public static IReadOnlyList<string> Passages(string text, Wanted wanted, bool levelOneAllowed, bool dentalAllowed)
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

        return [.. passages.Where(p => (levelOneAllowed || !MayHoldLevelOne(p)) && (dentalAllowed || !CodeShape.MayQuoteDental(p))).Take(MostPassages)];
    }

    /// <summary>
    /// Checks one extraction against the page it cites. Null when it does not stand at all: its quote is not on the
    /// page, it is about another code, or for a rate its amount is not in the quote or is a self-pay price. Otherwise
    /// every failed check is listed; none failing on a CMS or contractor page makes it verified. The model's reading of
    /// the qualifiers is never enough on its own (AI-04): the quote must show the amount as money, the modifiers the
    /// request has and no other amount-choosing one, and the setting; the page must show the dates as written dates,
    /// the state and the locality.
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

        if (found.AmountType == "selfPayPrice" || Amount(found, quote) is not { } amount)
        {
            return null;
        }

        if (found.AmountType is null || !RateKinds.Contains(found.AmountType))
        {
            failed.Add("The page does not say what kind of amount it is.");
        }

        if (!AsMoney(quote).Contains(amount))
        {
            failed.Add("The quoted text does not state the amount as money.");
        }

        // A quote that names another code does not tie the amount to this one: it may be the other's row (AI-04). The
        // other code is not named, as it may be a Level I code.
        if (CodeWords(quote).Any(c => c != code))
        {
            failed.Add("The quoted text names another code as well, so the amount may be that code's.");
        }

        var (from, to) = Dates(found, wanted, page, failed);
        Place(found, wanted, page, failed);

        if (wanted.Locality is { } locality)
        {
            // Only the physician fee schedule and anesthesia are priced by locality; other rates are by state or nationwide,
            // so their pages need not give one, but one that conflicts still does.
            var foundLocality = found.Locality?.Trim() ?? "";
            if (foundLocality.Length == 0)
            {
                if (ByLocality.Contains(wanted.PaymentSystem ?? ""))
                {
                    failed.Add("The page gives no locality for the amount.");
                }
            }
            else if (foundLocality.TrimStart('0') != locality.TrimStart('0'))
            {
                failed.Add("The amount is for another locality.");
            }
            else if (!LocalityInRow(quote, foundLocality, code) && !Regex.IsMatch(page, $@"(?<![0-9A-Za-z])locality\s*(#|no\.?|:)?\s*0*{Regex.Escape(Digits(foundLocality))}(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                // In the quote's row before the code, or named as a locality on the page: a bare number elsewhere, such as a
                // day or a count, is not one.
                failed.Add("The locality is not on the page.");
            }
        }

        if ((found.Setting ?? Wanted.Settings.NotApplicable) != wanted.Setting)
        {
            failed.Add("The amount is for another setting.");
        }
        else if (wanted.Setting != Wanted.Settings.NotApplicable && !StatesSetting(quote, wanted.Setting))
        {
            failed.Add("The quoted text does not state the setting.");
        }
        else if (wanted.Setting != Wanted.Settings.NotApplicable && !SettingOfAmount(quote, wanted.Setting, amount))
        {
            failed.Add("The quoted text does not tie the amount to the setting asked for.");
        }

        var modifiers = found.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).Order(StringComparer.Ordinal);
        if (!modifiers.SequenceEqual(wanted.Modifiers.Order(StringComparer.Ordinal)))
        {
            failed.Add("The amount is for other modifiers.");
        }
        else if (wanted.Modifiers.Any(m => !HasWord(quote, m)) || AmountModifiers.Any(m => !wanted.Modifiers.Contains(m) && HasWord(quote, m)))
        {
            failed.Add("The quoted text does not show the modifiers.");
        }

        var unit = Clean(found.Unit ?? "");
        if (unit.Length > 0 && (unit.Length > 40 || !page.Contains(unit, StringComparison.OrdinalIgnoreCase)))
        {
            failed.Add("The unit is not on the page as given.");
            unit = "";
        }

        return new Checked(found with { Code = code, Unit = unit.Length == 0 ? null : unit }, amount, from, to, quote, failed);
    }

    /// <summary>
    /// The amounts a quote writes as money: after a dollar sign, or with cents. A bare whole number, such as a year or a
    /// count, is not one.
    /// </summary>
    internal static HashSet<decimal> AsMoney(string quote) => [.. Money(quote).Select(m => m.Value)];

    // Each amount of money in a quote, to the cent as a finding keeps it, with where it starts.
    private static IEnumerable<(decimal Value, int At)> Money(string quote) =>
        Currency().Matches(quote).Select(m => (
            decimal.Round(decimal.Parse((m.Groups["dollars"].Success ? m.Groups["dollars"] : m.Groups["cents"]).Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero),
            m.Index));

    // Where a quote names both settings, each must label the one amount after it ("facility $50.00, non-facility $60.00");
    // any other layout, such as a header row or labels after their amounts, cannot tie the amount to a setting.
    private static bool SettingOfAmount(string quote, string setting, decimal amount)
    {
        var facility = Regex.Matches(quote, @"(?<!non[- ]?)(?<![0-9A-Za-z])facility(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Select(m => (m.Index, Setting: Wanted.Settings.Facility));
        var nonFacility = Regex.Matches(quote, @"(?<![0-9A-Za-z])non[- ]?facility(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Select(m => (m.Index, Setting: Wanted.Settings.NonFacility));
        var named = facility.Concat(nonFacility).OrderBy(n => n.Index).ToList();
        if (named.Select(n => n.Setting).Distinct().Count() < 2)
        {
            return true;
        }

        var tokens = named.Select(n => (At: n.Index, Setting: (string?)n.Setting, Value: (decimal?)null))
            .Concat(Money(quote).Select(m => (m.At, Setting: (string?)null, Value: (decimal?)m.Value)))
            .OrderBy(t => t.At)
            .ToList();
        var alternates = tokens.Count % 2 == 0 && tokens.Select((t, i) => (t.Setting is not null) == (i % 2 == 0)).All(ok => ok);
        return alternates && Enumerable.Range(0, tokens.Count / 2).Any(i => tokens[2 * i].Setting == setting && tokens[(2 * i) + 1].Value == amount);
    }

    // A locality as a table row gives it: a number standing alone before the code, not part of an amount such as $45.01,
    // a date such as 2026-07-01 or July 1, 2026, or a longer number.
    private static bool LocalityInRow(string quote, string locality, string code)
    {
        var at = quote.IndexOf(code, StringComparison.OrdinalIgnoreCase);
        return at > 0 && Regex.IsMatch(
            quote[..at],
            $@"(?<![0-9A-Za-z.,$/-])(?<!\b(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?\s+){Regex.Escape(locality)}(?![0-9A-Za-z]|[.,/-][0-9]|,\s*[0-9]{{4}})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // A locality's number without leading zeros, keeping one zero for a locality of zeros.
    private static string Digits(string locality) => locality.TrimStart('0') is { Length: > 0 } digits ? digits : "0";

    // "Non-facility" names the other setting, so "facility" counts only without "non" before it.
    private static bool StatesSetting(string quote, string setting) => setting == Wanted.Settings.Facility
        ? Regex.IsMatch(quote, @"(?<!non[- ]?)(?<![0-9A-Za-z])facility(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        : Regex.IsMatch(quote, @"(?<![0-9A-Za-z])non[- ]?facility(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Checks a provider's price against the page it cites (PS-11). Null when it does not stand: its quote is not on the
    /// page, it is about another code, or its amount is not in the quote. Otherwise every qualifier that is missing or
    /// conflicts is listed: the kind of amount, the provider, the place, the setting and the dates. Whether the page is
    /// the provider's own publication is decided separately, from the provider's price file index.
    /// </summary>
    public static Checked? CheckPrice(Extracted found, Wanted wanted, string pageText)
    {
        var quote = Clean(found.Quote);
        var page = Clean(pageText);
        var code = found.Code.Trim().ToUpperInvariant();
        if (quote.Length is 0 or > LongestQuote || !page.Contains(quote, StringComparison.OrdinalIgnoreCase) || code != wanted.Code
            || Amount(found, quote) is not { } amount)
        {
            return null;
        }

        var failed = new List<string>();
        if (!HasWord(quote, code))
        {
            failed.Add("The quoted text does not name the code.");
        }

        if (found.AmountType != "selfPayPrice")
        {
            failed.Add("The page does not say this is a self-pay price.");
        }

        var provider = Clean(found.Provider ?? "");
        if (provider.Length is 0 or > 200 || !page.Contains(provider, StringComparison.OrdinalIgnoreCase))
        {
            failed.Add("The page does not name the provider.");
        }
        else if (wanted.Provider is { } asked && !SameProvider(provider, asked))
        {
            failed.Add("The price is another provider's.");
        }

        var (from, to) = Dates(found, wanted, page, failed);
        Place(found, wanted, page, failed);
        if (wanted.Setting != Wanted.Settings.NotApplicable)
        {
            if (found.Setting != wanted.Setting)
            {
                failed.Add("The price is for another setting.");
            }
            else if (!SettingWords[wanted.Setting].Any(w => HasWord(page, w)))
            {
                failed.Add("The page does not state the setting.");
            }
        }

        return new Checked(found with { Code = code, Provider = provider.Length is 0 or > 200 ? null : provider }, amount, from, to, quote, failed);
    }

    /// <summary>Whether two provider names are the same provider: one, ignoring case and spacing, holds the other as whole words.</summary>
    public static bool SameProvider(string a, string b)
    {
        var (x, y) = (Clean(a), Clean(b));
        return x.Length > 0 && y.Length > 0 && (HasWord(x, y) || HasWord(y, x));
    }

    /// <summary>
    /// Words a page uses for each setting (PS-11): facility for hospital and other facility prices, and the office for
    /// non-facility ones. They show the page states a setting; which one the price is for comes from the quote's reading.
    /// </summary>
    private static readonly Dictionary<string, string[]> SettingWords = new(StringComparer.Ordinal)
    {
        [Wanted.Settings.Facility] = ["facility", "hospital", "inpatient", "outpatient"],
        [Wanted.Settings.NonFacility] = ["clinic", "non-facility", "nonfacility", "office", "physician"],
    };

    private static decimal? Amount(Extracted found, string quote) =>
        decimal.TryParse(found.Amount?.Trim().TrimStart('$').Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            && amount > 0 && amount <= 999_999_999m && Amounts(quote).Contains(amount)
            ? decimal.Round(amount, 2, MidpointRounding.AwayFromZero)
            : null;

    private static (DateOnly? From, DateOnly? To) Dates(Extracted found, Wanted wanted, string page, List<string> failed)
    {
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
        else if (!(from is { Month: 1, Day: 1 } && to is { Month: 12, Day: 31 } && from.Value.Year == to.Value.Year && HasWord(page, from.Value.Year.ToString(CultureInfo.InvariantCulture)))
            && !(Written(page, from, true) && Written(page, to, false)))
        {
            failed.Add("The amount's dates are not on the page.");
        }

        return (from, to);
    }

    /// <summary>
    /// Whether the page writes a day, in a common form; the first or last day of a month also counts when the page names
    /// that month and year. A whole calendar year needs only the year (checked by the caller). Null counts as written.
    /// </summary>
    private static bool Written(string page, DateOnly? day, bool from)
    {
        if (day is not { } d)
        {
            return true;
        }

        string[] forms = ["yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy", "MMMM d, yyyy", "MMM d, yyyy", "MMMM d yyyy"];
        return forms.Any(f => HasWord(page, d.ToString(f, CultureInfo.InvariantCulture)))
            || ((from ? d.Day == 1 : d.AddDays(1).Day == 1) && HasWord(page, d.ToString("MMMM yyyy", CultureInfo.InvariantCulture)));
    }

    private static void Place(Extracted found, Wanted wanted, string page, List<string> failed)
    {
        if (wanted.State is not { } state)
        {
            return;
        }

        if (!string.Equals(StateCode(found.State), state, StringComparison.OrdinalIgnoreCase))
        {
            failed.Add("The amount is not for the state of service.");
        }
        else if (!HasWord(page, state) && !(Names.TryGetValue(state, out var name) && HasWord(page, name)))
        {
            failed.Add("The state is not on the page.");
        }
    }

    internal static bool HasCode(string text, string code) => HasWord(Clean(text), code);

    internal static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    // Words shaped as HCPCS codes: a letter and four digits, or four digits and a digit or letter, but no part of an
    // amount ("12345.67", "$12345") or a longer number.
    private static IEnumerable<string> CodeWords(string text) =>
        Regex.Matches(text, @"(?<![0-9A-Za-z$.,])(?:[A-Va-v][0-9]{4}|[0-9]{4}[0-9A-Za-z])(?![0-9A-Za-z]|[.,][0-9])", RegexOptions.CultureInvariant)
            .Select(m => m.Value.ToUpperInvariant());

    private static bool HasWord(string text, string word) =>
        Regex.IsMatch(text, $@"(?<![0-9A-Za-z]){Regex.Escape(word)}(?![0-9A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The amounts a quote states: numbers in running text, with or without thousands separators, and the fields of a
    /// delimited row such as a price file's. A row field counts only where it cannot be the end of a number with
    /// thousands separators: <c>1,234.56</c> states 1234.56, never 234.56.
    /// </summary>
    internal static HashSet<decimal> Amounts(string quote)
    {
        var amounts = Money().Matches(quote).Select(m => decimal.Parse(m.Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)).ToHashSet();
        var fields = quote.Split([',', ';', '|', '\t']).Select(f => f.Trim().Trim('"').Trim().TrimStart('$')).ToList();
        for (var i = 0; i < fields.Count; i++)
        {
            var grouped = i > 0 && GroupStart().IsMatch(fields[i - 1]) && GroupPart().IsMatch(fields[i]);
            if (!grouped && PlainNumber().IsMatch(fields[i]))
            {
                amounts.Add(decimal.Parse(fields[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture));
            }
        }

        return amounts;
    }

    private static List<string> Words(string phrase) =>
        [.. Regex.Matches(phrase, "[A-Za-z]{3,}").Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)];

    [GeneratedRegex(@"(?<![0-9.,])[0-9]{1,3}(,[0-9]{3})*(\.[0-9]+)?(?![0-9]|,[0-9])|(?<![0-9.,])[0-9]+(\.[0-9]+)?(?![0-9.,])", RegexOptions.CultureInvariant)]
    private static partial Regex Money();

    [GeneratedRegex(@"^[0-9]+(\.[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainNumber();

    // Money: after a dollar sign; with cents; or, past the cent as drug limits are, after a word naming an amount, so a relative
    // value unit or index is not money.
    [GeneratedRegex(@"\$\s?(?<dollars>[0-9][0-9,]*(\.[0-9]+)?)|(?<![0-9.,])(?<cents>[0-9][0-9,]*\.[0-9]{2})(?![0-9])|(?<=\b(?:limit|fee|price|rate|amount|allowance)s?\b[^0-9$]{0,20})(?<![0-9.,])(?<cents>[0-9][0-9,]*\.[0-9]{3,})(?![0-9])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Currency();

    // A field that could open a number with thousands separators, and one that could continue it.
    [GeneratedRegex(@"(?<![0-9A-Za-z.])[0-9]{1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex GroupStart();

    [GeneratedRegex(@"^[0-9]{3}(\.[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex GroupPart();

    [GeneratedRegex(@"\b(CPT|AMA|American\s+Medical\s+Association|Current\s+Procedural\s+Terminology)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Mention();

    /// <summary>
    /// A state as its two-letter code, from the code or the name the page gives; null for anything else, which a finding
    /// never stores (migration 0017).
    /// </summary>
    public static string? StateCode(string? given) => given?.Trim() is not { Length: > 0 } text ? null
        : text.Length == 2 && text.All(char.IsAsciiLetter) ? text.ToUpperInvariant()
        : Names.FirstOrDefault(n => string.Equals(n.Value, text, StringComparison.OrdinalIgnoreCase)).Key;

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
