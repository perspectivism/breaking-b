namespace BreakingB.Engine;

/// <summary>
/// The combinations of setting and qualifying Alternative Payment Model participant status that a payment system's
/// totals, deductible balances and linked rules each work out (ENG-09, ADJ-10, PS-04). A setting or status counts only
/// where some line leaves it open, with an estimate for more than one value; otherwise there is one combination, as
/// entered (null).
/// </summary>
internal static class Alternatives
{
    // The values of the lines that leave the dimension open: a value entered on one line alone is not a combination.
    public static List<string?> Settings<T>(IReadOnlyList<IGrouping<string, T>> lines, Func<T, string?> setting) =>
        [.. lines.Select(l => l.Select(setting).OfType<string>().Distinct().ToList()).Where(v => v.Count > 1).SelectMany(v => v).Distinct().DefaultIfEmpty()];

    public static List<bool?> Statuses<T>(IReadOnlyList<IGrouping<string, T>> lines, Func<T, bool?> status) =>
        [.. lines.Select(l => l.Select(status).OfType<bool>().Distinct().ToList()).Where(v => v.Count > 1).SelectMany(v => v).Distinct().Cast<bool?>().DefaultIfEmpty()];

    /// <summary>
    /// Whether an estimate counts in a combination: there is only the one combination (null), its value matches, does
    /// not matter (null), or is one its line has no estimate for, such as a setting that was entered. Across payment
    /// systems a line can hold an estimate with a setting beside one without, such as a physician fee schedule estimate
    /// beside a hospital outpatient one, and both count in the one combination.
    /// </summary>
    public static bool Fits<T, TValue>(T estimate, IEnumerable<T> line, Func<T, TValue> of, TValue value) =>
        value is null || of(estimate) is null || Equals(of(estimate), value) || line.All(o => !Equals(of(o), value));
}
