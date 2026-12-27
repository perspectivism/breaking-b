using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>An equipment amount as published.</summary>
/// <param name="Area">A state, or a former competitive bidding area.</param>
/// <param name="Fee">Null when CMS publishes none.</param>
/// <param name="RuralFee">Null when the rural amount is the same.</param>
/// <param name="GapFill">Whether CMS leaves a missing amount to the contractor.</param>
public sealed record EquipmentPrice(string Area, decimal? Fee, decimal? RuralFee, bool GapFill, FileRow Row)
{
    /// <summary>The release it was published in, where that is an earlier one of the same year; null for the one that prices the day.</summary>
    public LoadedRelease? PublishedIn { get; init; }
}

/// <summary>The amounts of one item with one set of modifiers.</summary>
public sealed class EquipmentPrices
{
    /// <summary>Parenteral and enteral nutrition, whose file has no category column.</summary>
    public const string Nutrition = "PE";

    /// <summary>The payment category, as the file abbreviates it.</summary>
    public required string Category { get; init; }

    public required FrozenDictionary<string, EquipmentPrice> States { get; init; }

    /// <summary>By former competitive bidding area.</summary>
    public required FrozenDictionary<string, EquipmentPrice> Areas { get; init; }

    /// <summary>By mail, in every area.</summary>
    public EquipmentPrice? MailOrder { get; init; }

    /// <summary>The one amount paid everywhere, if CMS publishes the same for every place.</summary>
    public EquipmentPrice? Uniform =>
        MailOrder ?? (Areas.Count == 0 && States.Count > 1 && States.Values.All(p => p.RuralFee is null && p.Fee is not null && p.Fee == States.Values[0].Fee) ? States.Values.MinBy(p => p.Area) : null);
}

/// <summary>The amounts of one equipment release.</summary>
public sealed class EquipmentRates(FrozenDictionary<string, FrozenDictionary<string, EquipmentPrices>> items)
{
    /// <summary>By code, then by modifiers as <see cref="Key"/> writes them.</summary>
    public FrozenDictionary<string, FrozenDictionary<string, EquipmentPrices>> Items { get; } = items;

    /// <summary>Every modifier that any item's amount depends on.</summary>
    public FrozenSet<string> Modifiers { get; } = items.Values.SelectMany(i => i.Keys).SelectMany(Split).ToFrozenSet();

    /// <summary>Whether the fees for parenteral and enteral nutrition, which only some releases have, are among them.</summary>
    public bool HasNutrition { get; } = items.Values.SelectMany(i => i.Values).Any(p => p.Category == EquipmentPrices.Nutrition);

    /// <summary>Modifiers in one order: the files' first and second positions mean nothing more.</summary>
    public static string Key(IEnumerable<string> modifiers) => string.Join(' ', modifiers.Where(m => m.Length > 0).Distinct().Order(StringComparer.Ordinal));

    public static string[] Split(string key) => key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>One equipment release: its amounts and its ZIP codes.</summary>
public sealed record EquipmentRelease(EquipmentRates Rates, EquipmentAreas Areas);
