namespace BreakingB.Api.Tests;

/// <summary>A clock that stands still until a test moves it.</summary>
internal sealed class ShiftingClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(TimeSpan by) => now += by;
}
