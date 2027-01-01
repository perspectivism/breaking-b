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

    /// <summary>Other wordings of the phrase, for finding its parts of a web page; never sent to search.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>The words that tell the phrase's parts of a page, where its own are not the ones to look for; never sent.</summary>
    [JsonIgnore]
    public IReadOnlyList<string>? Words { get; init; }

    /// <summary>The key identical lookups share (AI-04 merging): everything but the line.</summary>
    public string Key => string.Join('|', Field, Code, Phrase, DateOfService.ToString("O", CultureInfo.InvariantCulture), State, Contractor, Locality, Setting, string.Join(',', Modifiers.Order(StringComparer.Ordinal)), Provider);

    /// <summary>
    /// Whether anything the caller wrote that is sent may hold Level I content (CPT-05): the code, a numeric modifier, or
    /// the words of a phrase or a provider's name. The rest is resolved locally: a contractor's number only looks like a code.
    /// </summary>
    public bool MaySendLevelOne() =>
        (Code is { } code && CodeShape.IsLevelOne(code)) || Modifiers.Any(CodeShape.IsLevelOneModifier)
        || WebFindings.MayHoldLevelOne(Phrase ?? "") || WebFindings.MayHoldLevelOne(Provider ?? "");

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
    internal static readonly string[] ByLocality = ["anesthesia", "physician-fee-schedule", "vaccine-administration"];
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
            // A page rarely has the person's own words: "rfa" is written out, and is no part of "surface".
            var words = Words(string.Join(' ', wanted.Words ?? wanted.Names.Prepend(phrase)));
            var chosen = new List<(int At, string Part)>();

            // The parts overlap, so that no sentence is cut in every one it stands in; those chosen do not.
            foreach (var (at, part, _) in Enumerable.Range(0, (text.Length + PassageReach - 1) / PassageReach)
                .Select(i => (At: i * PassageReach, Part: text.Substring(i * PassageReach, Math.Min(2 * PassageReach, text.Length - (i * PassageReach)))))
                .Select(p => (p.At, p.Part, Score: words.Count(w => Regex.IsMatch(p.Part, $@"(?<![A-Za-z]){w}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))))
                .Where(p => p.Score > 0)
                .OrderByDescending(p => p.Score).ThenByDescending(p => Codes(p.Part).Any()))
            {
                if (chosen.Count < 3 && chosen.TrueForAll(c => Math.Abs(c.At - at) >= 2 * PassageReach))
                {
                    chosen.Add((at, part));
                }
            }

            passages.AddRange(chosen.Select(c => c.Part));
        }

        return [.. passages.Where(p => (levelOneAllowed || !MayHoldLevelOne(p)) && (dentalAllowed || !CodeShape.MayQuoteDental(p))).Take(MostPassages)];
    }

    /// <summary>
    /// Checks one extraction against the page it cites. Null when it does not stand at all: its quote is not on the
    /// page, it is about another code, or for a rate its amount is not in the quote or is a self-pay price. Otherwise
    /// every failed check is listed; none failing on a CMS or contractor page makes it verified. The model's reading is
    /// never enough on its own (AI-04), nor are the same words anywhere on the page: the amount's own row, its column's
    /// heading or the nearest heading above must say the kind of amount, the state, the dates and the locality, and the
    /// row itself the modifiers and the setting. A rate the page does not tie to the request, or says is for something
    /// else, keeps no kind of amount, so it can never be used as a rate (ENG-13 condition 3).
    /// </summary>
    public static Checked? Check(Extracted found, Wanted wanted, string pageText, Publisher publisher) =>
        Check(found, wanted, PageEvidence.Read(pageText), publisher);

    internal static Checked? Check(Extracted found, Wanted wanted, PageEvidence page, Publisher publisher)
    {
        var quote = Clean(found.Quote);
        var code = found.Code.Trim().ToUpperInvariant();
        if (quote.Length is 0 or > LongestQuote || !(CodeShape.IsLevelTwo(code) || CodeShape.IsLevelOne(code)) || (wanted.Code is { } asked && code != asked))
        {
            return null;
        }

        var leading = new List<string>();
        if (!publisher.MayVerify)
        {
            leading.Add("The page is not published by CMS or a Medicare contractor.");
        }

        if (!HasWord(quote, code))
        {
            leading.Add("The quoted text does not name the code.");
        }

        if (wanted.Field is LookupFields.Code or LookupFields.Description)
        {
            var description = Clean(found.Description ?? "");
            if (description.Length == 0)
            {
                return null;
            }

            return Best(page.Find(quote, null).Select(spot => new Checked(found with { Code = code, Description = description }, null, null, null, quote,
                [.. leading, .. Describes(spot.Row, quote, code, description)])));
        }

        return found.AmountType == "selfPayPrice" || Amount(found, quote) is not { } amount
            ? null
            : Best(page.Find(quote, amount).Select(spot => CheckRate(found with { Code = code }, wanted, page, spot, quote, amount, leading)));
    }

    // The page may have the same words in several places: the one that holds most stands.
    private static Checked? Best(IEnumerable<Checked> places) => places.MinBy(c => c.Failed.Count);

    // A description is the code's only when its own row holds both and no other code.
    private static IEnumerable<string> Describes(string row, string quote, string code, string description)
    {
        if (Codes(quote).Any(c => !c.Value.Equals(code, StringComparison.OrdinalIgnoreCase)))
        {
            yield return "The quoted text names another code as well, so the description may be that code's.";
        }
        else if (!row.Contains(description, StringComparison.OrdinalIgnoreCase))
        {
            yield return "The page does not give the description beside the code.";
        }
    }

    private static Checked CheckRate(Extracted found, Wanted wanted, PageEvidence page, Spot spot, string quote, decimal amount, List<string> leading)
    {
        List<string> failed = [.. leading];

        // Whether the amount is this code's rate as far as the page says: once not, it can never be used as one.
        var tied = true;
        void Untied(string reason)
        {
            failed.Add(reason);
            tied = false;
        }

        if (!AsMoney(quote).Contains(amount))
        {
            Untied("The quoted text does not state the amount as money.");
        }

        // A quote that names another code does not tie the amount to this one: it may be the other's row (AI-04). The
        // other code is not named, as it may be a Level I code.
        if (Codes(spot.Tabular ? spot.Row : quote).Any(c => !c.Value.Equals(found.Code, StringComparison.OrdinalIgnoreCase)))
        {
            Untied("The quoted text names another code as well, so the amount may be that code's.");
        }

        if (found.AmountType is null || !RateKinds.Contains(found.AmountType))
        {
            Untied(NoKind);
        }
        else
        {
            switch (page.Judge(spot.OfAmount, "rate kind", RateWords(), text => RateKind(text, found.AmountType)).Row)
            {
                case Says.Other:
                    Untied("The page says the amount, or another beside it, is a charge, a copayment or another price, not only a Medicare rate.");
                    break;
                case Says.Same:
                    break;
                default:
                    Untied(NoKind);
                    break;
            }
        }

        var settings = wanted.Setting != Wanted.Settings.NotApplicable;
        var headed = spot.Column is { } column && (StatesSetting(column, Wanted.Settings.Facility) || StatesSetting(column, Wanted.Settings.NonFacility));
        var setting = headed ? spot.Column! : spot.Row;
        if ((found.Setting ?? Wanted.Settings.NotApplicable) != wanted.Setting)
        {
            failed.Add("The amount is for another setting.");
        }
        else if (settings && !StatesSetting(setting, wanted.Setting))
        {
            failed.Add("The quoted text does not state the setting.");
        }
        else if (settings && (headed ? StatesBoth(setting) : !SettingOfAmount(setting, wanted.Setting, amount)))
        {
            Untied("The quoted text does not tie the amount to the setting asked for.");
        }

        if (spot.Column is null && AsMoney(spot.Row).Count > 1 && !(settings && StatesBoth(spot.Row)))
        {
            Untied("The page gives more than one amount there, so this one may not be the rate.");
        }

        if (OtherUnit(spot.Column is null ? spot.Row : $"{spot.Column} ; {spot.Row}", wanted.Modifiers))
        {
            Untied("The page gives the amount for another quantity or period than one unit.");
        }

        var (from, to) = Dates(found, wanted, page, spot, failed, ref tied);
        Place(found, wanted, page, spot, failed, ref tied);
        Locality(found, wanted, page, spot, failed, ref tied);

        var modifiers = found.Modifiers.Select(m => m.Trim().ToUpperInvariant()).Where(m => m.Length > 0).Order(StringComparer.Ordinal);
        var row = spot.Column is null ? spot.Row : $"{spot.Column} ; {spot.Row}";
        if (!modifiers.SequenceEqual(wanted.Modifiers.Order(StringComparer.Ordinal)))
        {
            failed.Add("The amount is for other modifiers.");
        }
        else if (wanted.Modifiers.Any(m => !HasWord(row, m))
            || page.Judge(spot, "modifiers", ModifierWords(), text => OtherModifier(text, wanted.Modifiers)).Row is Says.Other or Says.Unclear)
        {
            Untied("The quoted text does not show the modifiers.");
        }

        var unit = Clean(found.Unit ?? "");
        if (unit.Length > 0 && (unit.Length > 40 || !row.Contains(unit, StringComparison.OrdinalIgnoreCase)))
        {
            failed.Add("The unit is not beside the amount as given.");
            unit = "";
        }

        return new Checked(found with { AmountType = tied ? found.AmountType : null, Unit = unit.Length == 0 ? null : unit }, amount, from, to, quote, failed);
    }

    private const string NoKind = "The page does not say what kind of amount it is.";

    // A fee schedule amount or contractor fee is a fee; a payment limit is a limit. Anything else named beside the amount
    // means it may be something else.
    private static Says RateKind(string text, string type) =>
        OtherAmounts().IsMatch(text) ? Says.Other
        : type == "paymentLimit" ? LimitWords().IsMatch(text) ? Says.Same : FeeWords().IsMatch(text) ? Says.Other : Says.Nothing
        : FeeWords().IsMatch(text) ? Says.Same : LimitWords().IsMatch(text) ? Says.Other : Says.Nothing;

    private static Says OtherModifier(string text, IReadOnlyList<string> wanted)
    {
        var named = AmountModifiers.Where(m => HasWord(text, m)).ToList();
        return named.Count == 0 ? Says.Nothing : named.All(wanted.Contains) ? Says.Same : Says.Other;
    }

    // Whether the words beside an amount say it buys something other than one unit: a pair, a box, a month. A month is the
    // unit of rented equipment.
    private static bool OtherUnit(string text, IReadOnlyList<string> modifiers) =>
        Quantity().Matches(text).Any(m => !(modifiers.Contains("RR") && m.Value.Contains("month", StringComparison.OrdinalIgnoreCase)));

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

    private static bool StatesBoth(string text) => StatesSetting(text, Wanted.Settings.Facility) && StatesSetting(text, Wanted.Settings.NonFacility);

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
    /// conflicts is listed: the kind of amount, the provider, the place, the setting and the dates, each read beside the
    /// amount, in its column's heading or in the nearest heading above. Whether the page is the provider's own
    /// publication is decided separately, from the provider's price file index.
    /// </summary>
    public static Checked? CheckPrice(Extracted found, Wanted wanted, string pageText) => CheckPrice(found, wanted, PageEvidence.Read(pageText));

    internal static Checked? CheckPrice(Extracted found, Wanted wanted, PageEvidence page)
    {
        var quote = Clean(found.Quote);
        var code = found.Code.Trim().ToUpperInvariant();
        return quote.Length is 0 or > LongestQuote || code.Length == 0 || code != wanted.Code || Amount(found, quote) is not { } amount
            ? null
            : Best(page.Find(quote, amount).Select(spot => CheckPrice(found with { Code = code }, wanted, page, spot, quote, amount)));
    }

    private static Checked CheckPrice(Extracted found, Wanted wanted, PageEvidence page, Spot spot, string quote, decimal amount)
    {
        var failed = new List<string>();
        if (!HasWord(quote, found.Code))
        {
            failed.Add("The quoted text does not name the code.");
        }

        // A table's row is one item, which may carry the provider's own numbers beside its code.
        if (!spot.Tabular && Codes(quote).Any(c => !c.Value.Equals(found.Code, StringComparison.OrdinalIgnoreCase)))
        {
            failed.Add("The quoted text names another code as well, so the amount may be that code's.");
        }

        if (spot.Column is null && Amounts(spot.Row).Intersect(AsMoney(spot.Row)).Count() > 1)
        {
            failed.Add("The page gives more than one amount there, so this one may not be the price.");
        }

        if (found.AmountType != "selfPayPrice"
            || page.Judge(spot.OfAmount, "price kind", PriceWords(), text => OtherPrices().IsMatch(text) ? Says.Other : SelfPay().IsMatch(text) ? Says.Same : Says.Nothing).Row != Says.Same)
        {
            failed.Add("The page does not say this is a self-pay price.");
        }

        if (OtherUnit(spot.Row, []))
        {
            failed.Add("The page gives the amount for another quantity or period than one unit.");
        }

        var provider = Clean(found.Provider ?? "");
        if (provider.Length is 0 or > 200 || !page.Flat.Contains(provider, StringComparison.OrdinalIgnoreCase))
        {
            failed.Add("The page does not name the provider.");
        }
        else if (wanted.Provider is { } asked && !SameProvider(provider, asked))
        {
            failed.Add("The price is another provider's.");
        }

        var tied = true;
        var (from, to) = Dates(found, wanted, page, spot, failed, ref tied);
        Place(found, wanted, page, spot, failed, ref tied);
        if (wanted.Setting != Wanted.Settings.NotApplicable)
        {
            if (found.Setting != wanted.Setting)
            {
                failed.Add("The price is for another setting.");
            }
            else if (page.Judge(spot, "price setting", SettingMention(), text => SettingSays(text, wanted.Setting)).Row != Says.Same)
            {
                failed.Add("The page does not state the setting.");
            }
        }

        return new Checked(found with { Provider = provider.Length is 0 or > 200 ? null : provider }, amount, from, to, quote, failed);
    }

    private static Says SettingSays(string text, string setting)
    {
        var rest = NonFacilityWords().Replace(text, " ");
        var (office, facility) = (NonFacilityWords().IsMatch(text), FacilityWords().IsMatch(rest));
        return (office, facility) switch
        {
            (false, false) => Says.Nothing,
            (true, true) => Says.Unclear,
            _ => facility == (setting == Wanted.Settings.Facility) ? Says.Same : Says.Other,
        };
    }

    /// <summary>Whether two provider names are the same provider: one, ignoring case and spacing, holds the other as whole words.</summary>
    public static bool SameProvider(string a, string b)
    {
        var (x, y) = (Clean(a), Clean(b));
        return x.Length > 0 && y.Length > 0 && (HasWord(x, y) || HasWord(y, x));
    }

    private static decimal? Amount(Extracted found, string quote) =>
        decimal.TryParse(found.Amount?.Trim().TrimStart('$').Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            && amount > 0 && amount <= 999_999_999m && Amounts(quote).Contains(amount)
            ? decimal.Round(amount, 2, MidpointRounding.AwayFromZero)
            : null;

    private static (DateOnly? From, DateOnly? To) Dates(Extracted found, Wanted wanted, PageEvidence page, Spot spot, List<string> failed, ref bool tied)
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
        else
        {
            switch (page.Judge(spot, "dates", PageDates.Mention, text => PageDates.Say(text, from, to, wanted.DateOfService)).Both)
            {
                case Says.Same:
                    break;
                case Says.Other:
                    failed.Add("The page gives other dates for the amount.");
                    tied = false;
                    break;
                default:
                    failed.Add("The page does not give the amount these dates.");
                    break;
            }
        }

        return (from, to);
    }

    private static void Place(Extracted found, Wanted wanted, PageEvidence page, Spot spot, List<string> failed, ref bool tied)
    {
        if (wanted.State is not { } state)
        {
            return;
        }

        if (!string.Equals(StateCode(found.State), state, StringComparison.OrdinalIgnoreCase))
        {
            failed.Add("The amount is not for the state of service.");
            return;
        }

        // Every state a page can name, and the one asked for.
        var mention = Names.ContainsKey(state) ? StateMention : new Regex($@"{StateMention}|(?<![0-9A-Za-z]){Regex.Escape(state)}(?![0-9A-Za-z])", RegexOptions.CultureInvariant);
        switch (page.Judge(spot, $"state {state}", mention, text => StateSays(mention, text, state)).Row)
        {
            case Says.Same:
                break;
            case Says.Other:
                failed.Add("The page gives the amount for another state.");
                tied = false;
                break;
            default:
                failed.Add("The page does not give the amount for the state alone.");
                break;
        }
    }

    private static Says StateSays(Regex mention, string text, string state)
    {
        var named = mention.Matches(text).Select(m => StateCode(Clean(m.Value)) ?? "DC").ToHashSet(StringComparer.OrdinalIgnoreCase);
        return named.Count == 0 ? Says.Nothing : !named.Contains(state) ? Says.Other : named.Count == 1 ? Says.Same : Says.Unclear;
    }

    private static void Locality(Extracted found, Wanted wanted, PageEvidence page, Spot spot, List<string> failed, ref bool tied)
    {
        if (wanted.Locality is not { } locality)
        {
            return;
        }

        // Only the physician fee schedule and anesthesia are priced by locality; other rates are by state or nationwide, so
        // their pages need not give one, but one that conflicts still does.
        var given = found.Locality?.Trim() ?? "";
        var says = page.Judge(spot, "locality", LocalityMention(), text => LocalitySays(text, found.Code, locality)).Row;
        if (given.Length > 0 && given.TrimStart('0') != locality.TrimStart('0'))
        {
            failed.Add("The amount is for another locality.");
        }
        else if (says == Says.Other)
        {
            failed.Add("The page gives the amount for another locality.");
            tied = false;
        }
        else if (given.Length == 0)
        {
            if (ByLocality.Contains(wanted.PaymentSystem ?? ""))
            {
                failed.Add("The page gives no locality for the amount.");
            }
        }
        else if (says != Says.Same)
        {
            failed.Add("The page does not give the amount for the locality.");
        }
    }

    // A locality named as one ("Locality 01"), or in a table row a number standing alone before the code.
    private static Says LocalitySays(string text, string code, string locality)
    {
        var named = LocalityMention().Matches(text).Select(m => Digits(m.Groups["number"].Value)).ToHashSet(StringComparer.Ordinal);
        if (named.Count == 0)
        {
            return LocalityInRow(text, locality, code) ? Says.Same : Says.Nothing;
        }

        return !named.Contains(Digits(locality)) ? Says.Other : named.Count == 1 ? Says.Same : Says.Unclear;
    }

    /// <summary>
    /// A state as a page writes it: its name in any case, or its code in capitals. A code that is also a word counts only
    /// where it does not stand between words, so "FEES IN FLORIDA" names one state.
    /// </summary>
    internal static Regex StateMention => StateMentions.Value;

    private static readonly Lazy<Regex> StateMentions = new(() =>
    {
        string[] words = ["HI", "ID", "IN", "ME", "OK", "OR"];
        var names = string.Join('|', Names!.Values.OrderByDescending(n => n.Length).Select(n => Regex.Escape(n).Replace("\\ ", @"\s+", StringComparison.Ordinal)));
        return new Regex(
            $@"(?<![0-9A-Za-z])(?:(?i:washington,?\s+d\.?c\.?|{names})|{string.Join('|', Names.Keys.Except(words))}|(?<![A-Za-z]{{3}}\s)(?:{string.Join('|', words)})(?!\s[A-Za-z]{{3}}))(?![0-9A-Za-z])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
    });

    internal static bool HasCode(string text, string code) => HasWord(Clean(text), code);

    internal static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    // Words shaped as HCPCS codes: a letter and four digits, or four digits and a digit or letter, but no part of an
    // amount ("12345.67", "$12345") or a longer number.
    internal static IEnumerable<Match> Codes(string text) => CodeWord().Matches(text);

    [GeneratedRegex(@"(?<![0-9A-Za-z$.])(?<![0-9],)(?:[A-Va-v][0-9]{4}|[0-9]{4}[0-9A-Za-z])(?![0-9A-Za-z]|\.[0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex CodeWord();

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

    // What a Medicare rate is called, and what makes an amount something else: what a patient or another payer pays, a
    // charge, or a bound or average rather than the amount itself.
    [GeneratedRegex(@"(?<![0-9A-Za-z])(?:fees?|allowed|allowances?|allowable|(?:payment|reimbursement)\s+(?:amounts?|rates?)|medicare\s+pays)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FeeWords();

    [GeneratedRegex(@"(?<![0-9A-Za-z])(?:payment\s+(?:allowance\s+)?limits?|payment\s+limitations?)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LimitWords();

    private const string NotTheRate = @"(?<![0-9A-Za-z])(?:co-?pay(?:ment)?s?|co-?insurance|deductibles?|self[- ]?pay|cash|uninsured|discount(?:ed|s)?|charges?|billed|retail|list\s+price|patients?\s+(?:pays?|share|responsibility|costs?)|(?:you|beneficiary|beneficiaries)\s+pays?|out[- ]of[- ]pocket|non-?par(?:ticipating)?|limiting|ceilings?|floors?|maximum(?!\s+allow)|minimum|average(?!\s+sales\s+price)|median|commercial|medicaid|tricare|negotiated|estimated?)(?![0-9A-Za-z])";

    [GeneratedRegex(NotTheRate, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OtherAmounts();

    [GeneratedRegex(NotTheRate + @"|(?<![0-9A-Za-z])(?:fees?|allowed|allowances?|allowable|(?:payment|reimbursement)\s+(?:amounts?|rates?)|medicare\s+pays|payment\s+(?:allowance\s+)?limits?|payment\s+limitations?)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RateWords();

    private const string SelfPayWords = @"(?<![0-9A-Za-z])(?:self[-_ ]?pay(?:ing)?|cash|uninsured|private[-_ ]pay|out[- ]of[- ]pocket)(?![0-9A-Za-z])";
    private const string NotSelfPayWords = @"(?<![0-9A-Za-z])(?:co-?pay(?:ment)?s?|co-?insurance|deductibles?|deposits?|medicare|medicaid|gross|negotiated|insured|insurance|payers?|chargemaster|billed|minimum|maximum|average|median|estimated?)(?![0-9A-Za-z])";

    [GeneratedRegex(SelfPayWords, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SelfPay();

    [GeneratedRegex(NotSelfPayWords, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OtherPrices();

    [GeneratedRegex(SelfPayWords + "|" + NotSelfPayWords, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PriceWords();

    // A quantity or period an amount buys, other than one unit, item, service or mile.
    [GeneratedRegex(@"(?<![0-9A-Za-z])(?:per\s+(?!(?:units?|items?|each|services?|miles?|procedures?|visits?|codes?|hcpcs)(?![0-9A-Za-z]))[0-9A-Za-z]+(?:\s+months?)?|(?:a|an|each|every|for|by\s+the)\s+(?:[0-9]+\s+)?(?:pairs?|dozens?|box(?:es)?|cases?|packs?|packages?|bundles?|days?|weeks?|months?|years?)|for\s+(?:[2-9]|[1-9][0-9]+)\s+[a-z]+|dozen|daily|weekly|monthly)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Quantity();

    [GeneratedRegex(@"(?<![0-9A-Za-z])(?:NU|RR|TC|UE)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ModifierWords();

    [GeneratedRegex(@"(?<![0-9A-Za-z])locality\s*(?:#|no\.?|number|code|:)?\s*(?<number>[0-9]{1,2})(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LocalityMention();

    // Words a page uses for each setting of a price (PS-11): facility for hospital and other facility prices, and the
    // office for non-facility ones.
    [GeneratedRegex(@"(?<![0-9A-Za-z])(?:clinic|non-?\s?facility|office|physician)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NonFacilityWords();

    [GeneratedRegex(@"(?<![0-9A-Za-z])(?:facility|hospital|inpatient|outpatient)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FacilityWords();

    [GeneratedRegex(@"(?<![0-9A-Za-z])(?:clinic|non-?\s?facility|office|physician|facility|hospital|inpatient|outpatient)(?![0-9A-Za-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SettingMention();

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
