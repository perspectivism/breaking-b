using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// Above 4 liters of oxygen a minute, Medicare pays the higher of the flow increase and the portable
/// equipment, not both (42 CFR 414.226(g)(2)). So QG and QR are not for patients with portable equipment
/// within 30 days. Modifiers QF and QB, whose published amounts allow for it, go on both lines of a month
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

    // Lines that contradict each other, directly or through others; any other that the rule is about, alone.
    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        if (!IsStationary(line) && !IsPortable(line))
        {
            return null;
        }

        var oxygen = encounter.Where(l => IsStationary(l) || IsPortable(l)).ToList();
        var linked = new HashSet<string> { line.Line.Id };
        var next = new Queue<LineContext>([line]);
        while (next.TryDequeue(out var one))
        {
            foreach (var other in oxygen.Where(o => !linked.Contains(o.Line.Id) && (Contradict(one, o, oxygen) || Contradict(o, one, oxygen))).ToList())
            {
                linked.Add(other.Line.Id);
                next.Enqueue(other);
            }
        }

        return linked.Count > 1 ? $"together: {oxygen.First(o => linked.Contains(o.Line.Id)).Line.Id}"
            : IsPortable(line) || Has(line, HighFlow) || Has(line, HighFlowWithPortable) ? $"alone: {line.Line.Id}"
            : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        if (linked.Count < 2)
        {
            return;
        }

        var reason = new Reason(
            ReasonCodes.LinesConflict,
            ("lines", string.Join(linked.Count == 2 ? " and " : ", ", linked.Select(d => d.Line.Line.Id))),
            ("why", "with portable oxygen, modifier QF or QB goes on both lines or neither, and QG and QR cannot be used"),
            ("field", "modifiers"));
        foreach (var draft in linked)
        {
            draft.Unavailable(reason);
        }
    }

    private static bool Contradict(LineContext stationary, LineContext portable, IReadOnlyList<LineContext> oxygen) =>
        IsStationary(stationary) && IsPortable(portable) && Apart(stationary, portable) <= Days
        && (Has(stationary, HighFlow) || (Has(stationary, HighFlowWithPortable) != Has(portable, HighFlowWithPortable) && SameMonth(stationary, portable, oxygen)));

    // The flow can change from one month to the next, so only the lines nearest to each other belong together.
    private static bool SameMonth(LineContext stationary, LineContext portable, IReadOnlyList<LineContext> oxygen) =>
        oxygen.All(o => IsPortable(o) ? Apart(stationary, o) >= Apart(stationary, portable) : Apart(o, portable) >= Apart(stationary, portable));

    private static int Apart(LineContext one, LineContext other) => Math.Abs(one.Line.DateOfService.DayNumber - other.Line.DateOfService.DayNumber);

    private static bool Has(LineContext line, FrozenSet<string> modifiers) => line.Line.Modifiers.Any(modifiers.Contains);

    private static bool IsStationary(LineContext line) => line.Line.Modifiers.Contains("RR") && EquipmentSystem.StationaryOxygen.Contains(line.Line.Code);

    // The other equipment with a published amount for QF, on any date: a line without data for its own still counts.
    private static bool IsPortable(LineContext line) =>
        line.Line.Modifiers.Contains("RR") && !EquipmentSystem.StationaryOxygen.Contains(line.Line.Code)
        && line.Data.Equipment.Releases.Any(r => r.Data.Rates.Items.GetValueOrDefault(line.Line.Code)?.ContainsKey("QF RR") == true);
}
