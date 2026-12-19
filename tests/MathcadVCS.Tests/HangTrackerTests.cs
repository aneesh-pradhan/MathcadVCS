using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class HangTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 6, 34, 0, TimeSpan.Zero);
    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void Warns_once_after_the_threshold_then_reports_recovery()
    {
        var h = new HangTracker(TimeSpan.FromSeconds(15));
        Assert.Equal(HangChange.None, h.Observe(true, At(0)));
        Assert.Equal(HangChange.None, h.Observe(false, At(2)));
        Assert.True(h.IsUnresponsive);
        Assert.Equal(TimeSpan.FromSeconds(7), h.UnresponsiveFor(At(9)));
        Assert.Equal(HangChange.None, h.Observe(false, At(16.9)));
        Assert.Equal(HangChange.Hung, h.Observe(false, At(17)));
        Assert.Equal(HangChange.None, h.Observe(false, At(60)));   // only once per hang
        Assert.Equal(HangChange.Recovered, h.Observe(true, At(206)));
        Assert.False(h.IsUnresponsive);
        Assert.Null(h.UnresponsiveFor(At(207)));
        Assert.Equal(HangChange.None, h.Observe(true, At(208)));
    }

    [Fact]
    public void A_short_freeze_neither_warns_nor_reports_recovery()
    {
        var h = new HangTracker(TimeSpan.FromSeconds(15));
        h.Observe(false, At(0));
        h.Observe(false, At(10));
        Assert.Equal(HangChange.None, h.Observe(true, At(12)));
        // The clock restarts: a later freeze needs the full threshold again.
        Assert.Equal(HangChange.None, h.Observe(false, At(20)));
        Assert.Equal(HangChange.None, h.Observe(false, At(34)));
        Assert.Equal(HangChange.Hung, h.Observe(false, At(35)));
    }

    [Fact]
    public void Reset_forgets_a_hang_without_a_recovery_and_allows_a_new_warning()
    {
        var h = new HangTracker(TimeSpan.FromSeconds(15));
        h.Observe(false, At(0));
        Assert.Equal(HangChange.Hung, h.Observe(false, At(15)));
        h.Reset(); // Mathcad exited (the crash prompt covers that)
        Assert.False(h.IsUnresponsive);
        Assert.Equal(HangChange.None, h.Observe(true, At(20)));
        h.Observe(false, At(30));
        Assert.Equal(HangChange.Hung, h.Observe(false, At(45)));
    }
}
