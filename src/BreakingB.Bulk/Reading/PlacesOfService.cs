using System.Collections.Frozen;
using BreakingB.Engine;

namespace BreakingB.Bulk.Reading;

/// <summary>
/// Which physician fee schedule rate an 837P line's place of service takes (ADJ-01, WS-03): Claims Processing Manual,
/// chapter 12, section 20.4.2, revision 12823, effective October 8, 2024, lists the places paid at the facility rate
/// and those paid at the non-facility rate. A place it does not list, or a date of service before that revision, sets
/// no setting, so both estimates are kept.
/// </summary>
internal static class PlacesOfService
{
    private static readonly DateOnly Listed = new(2024, 10, 8);

    private static readonly FrozenSet<string> Facility = new[]
    {
        "02", "19", "21", "22", "23", "24", "26", "31", "34", "41", "42", "51", "52", "53", "56", "61",
    }.ToFrozenSet();

    private static readonly FrozenSet<string> NonFacility = new[]
    {
        "01", "03", "04", "09", "10", "11", "12", "13", "14", "15", "16", "17", "20", "25", "27", "32", "33", "49", "50", "54", "55", "57",
        "58", "60", "62", "65", "71", "72", "81", "99",
    }.ToFrozenSet();

    // Outpatient therapy takes the non-facility rate wherever it is furnished (20.4.2); its plan of care modifier marks it
    // (chapter 5, 20.1).
    private static readonly FrozenSet<string> TherapyPlans = new[] { "GN", "GO", "GP" }.ToFrozenSet();

    // An inpatient place (inpatient hospital, inpatient psychiatric facility, comprehensive inpatient rehabilitation
    // facility) contradicts an outpatient plan of care, so such a therapy line sets no setting.
    private static readonly FrozenSet<string> Inpatient = new[] { "21", "51", "61" }.ToFrozenSet();

    public static string? Setting(string? place, DateOnly? day, IReadOnlyList<string> modifiers) =>
        place is null || day is not { } date || date < Listed ? null
        : modifiers.Any(TherapyPlans.Contains) && Inpatient.Contains(place) ? null
        : NonFacility.Contains(place) || (Facility.Contains(place) && modifiers.Any(TherapyPlans.Contains)) ? PhysicianSystem.NonFacility
        : Facility.Contains(place) ? PhysicianSystem.Facility
        : null;
}
