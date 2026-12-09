using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// Above 4 liters of oxygen a minute, Medicare pays the higher of the flow increase and the portable
/// equipment, not both (42 CFR 414.226(g)(2)). With portable equipment in the same 30 days, both lines
/// carry modifier QF or QB, whose published amounts allow for that; otherwise the claims are returned
/// (Claims Processing Manual, chapter 20, 130.6).
/// </summary>
internal sealed class PortableOxygenRule(int position) : Adjustment
{
    private const int Days = 30;

    private static readonly FrozenSet<string> HighFlow = new[] { "QG", "QR" }.ToFrozenSet();
    private static readonly FrozenSet<string> HighFlowWithPortable = new[] { "QB", "QF" }.ToFrozenSet();

    public override string Rule => EquipmentSystem.PortableOxygen;

    public override int Position => position;

    public override Reason? Unseen => new Reason(ReasonCodes.RequiresClaimHistory);

    // The lines that contradict each other, as one; any other that the rule is about, alone.
    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        encounter.Any(other => Contradict(line, other) || Contradict(other, line)) ? "together"
        : IsPortable(line) || (IsStationary(line) && (Has(line, HighFlow) || Has(line, HighFlowWithPortable))) ? $"alone: {line.Line.Id}"
        : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        if (linked.Count < 2)
        {
            return;
        }

        var reason = new Reason(
            ReasonCodes.LinesConflict,
            ("lines", string.Join(" and ", linked.Select(d => d.Line.Line.Id))),
            ("why", "above 4 liters of oxygen a minute with portable equipment, both need modifier QF or QB"),
            ("field", "modifiers"));
        foreach (var draft in linked)
        {
            draft.Unavailable(reason);
        }
    }

    private static bool Contradict(LineContext stationary, LineContext portable) =>
        IsStationary(stationary) && IsPortable(portable)
        && Math.Abs(stationary.Line.DateOfService.DayNumber - portable.Line.DateOfService.DayNumber) <= Days
        && (Has(stationary, HighFlow) || Has(stationary, HighFlowWithPortable) != Has(portable, HighFlowWithPortable));

    private static bool Has(LineContext line, FrozenSet<string> modifiers) => line.Line.Modifiers.Any(modifiers.Contains);

    private static bool IsStationary(LineContext line) => line.Line.Modifiers.Contains("RR") && EquipmentSystem.StationaryOxygen.Contains(line.Line.Code);

    // The other equipment with a published amount for QF.
    private static bool IsPortable(LineContext line) =>
        line.Line.Modifiers.Contains("RR") && !EquipmentSystem.StationaryOxygen.Contains(line.Line.Code)
        && line.Data.Equipment.On(line.Day)?.Data.Rates.Items.GetValueOrDefault(line.Line.Code)?.ContainsKey("QF RR") == true;
}
