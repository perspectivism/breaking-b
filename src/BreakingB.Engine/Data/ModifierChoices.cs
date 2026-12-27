namespace BreakingB.Engine;

/// <summary>
/// The sets of modifiers a published amount depends on, each written as <see cref="EquipmentRates.Key"/> writes it: "NU",
/// or "KF NU" for two modifiers entered together.
/// </summary>
public static class ModifierChoices
{
    /// <summary>
    /// The fewest modifiers that complete a set, each way: NU, RR or UE where KE NU has an amount of its own too. Empty when
    /// the line has a whole set, or modifiers no set has together.
    /// </summary>
    /// <param name="entered">Those of the line's modifiers that amounts depend on.</param>
    public static IReadOnlyList<string[]> ToAdd(IEnumerable<string> choices, IEnumerable<string> entered)
    {
        var sets = choices.Select(EquipmentRates.Split).Where(s => s.Length > 0).ToList();
        var own = entered.Distinct().ToList();
        var left = sets.Where(s => own.All(s.Contains)).Select(s => s.Except(own).ToArray()).ToList();
        return left.Any(s => s.Length == 0) ? [] : [.. left.Where(s => !left.Any(o => o.Length < s.Length && o.All(s.Contains)))];
    }

    /// <summary>"NU, RR or UE", or "KF with NU, RR or UE" where every way needs KF.</summary>
    /// <param name="named">How to write a modifier, such as with its meaning.</param>
    public static string Words(IReadOnlyList<string[]> ways, Func<string, string>? named = null)
    {
        string[] shared = ways.Count < 2 ? [] : [.. ways.Aggregate<IEnumerable<string>>((a, b) => a.Intersect(b))];
        string[] rest = [.. ways.Select(w => string.Join(" and ", w.Except(shared).Select(m => named?.Invoke(m) ?? m)))];
        var either = rest.Length < 2 ? string.Concat(rest) : $"{string.Join(", ", rest[..^1])} or {rest[^1]}";
        return shared.Length == 0 ? either : $"{string.Join(" and ", shared.Select(m => named?.Invoke(m) ?? m))} with {either}";
    }
}
