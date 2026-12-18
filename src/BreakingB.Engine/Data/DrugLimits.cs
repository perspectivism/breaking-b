using System.Collections.Frozen;
using System.Globalization;

namespace BreakingB.Engine;

/// <summary>What CMS publishes for a drug.</summary>
/// <param name="Dosage">What one unit is.</param>
/// <param name="Limit">The payment limit for a unit; null when the file gives none.</param>
/// <param name="Coinsurance">The patient's share, as a fraction; null when the file gives none.</param>
public sealed record DrugLimit(string? Dosage, decimal? Limit, decimal? Coinsurance, FileRow Row)
{
    /// <summary>How CMS set the limit, where its notes say, such as "8% of reference add-on applied" for a biosimilar.</summary>
    public string? Notes { get; init; }

    /// <summary>
    /// The first day of a seasonal vaccine's limit: its season's, unless its notes give another, such as "Effective
    /// 08/27/2026". Null when its notes say something else, so that it prices nothing.
    /// </summary>
    public DateOnly? Starts(DateOnly season) =>
        Notes is null ? season
        : DateOnly.TryParseExact(Notes, "'Effective 'MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day
        : null;
}

/// <summary>One quarter's drugs.</summary>
/// <param name="Limits">By code.</param>
/// <param name="NotPayable">The codes Part B does not pay for, because their manufacturers have no rebate agreement, and where CMS lists them.</param>
public sealed record DrugRelease(FrozenDictionary<string, DrugLimit> Limits, FrozenDictionary<string, FileRow> NotPayable);
