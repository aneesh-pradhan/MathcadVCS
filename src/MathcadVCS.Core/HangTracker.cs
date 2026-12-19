namespace MathcadVCS.Core;

public enum HangChange
{
    None,
    /// <summary>Mathcad has now been unresponsive for the whole threshold: warn (once).</summary>
    Hung,
    /// <summary>Mathcad answers again after a warning was given.</summary>
    Recovered,
}

/// <summary>
/// Decides when "not responding" has lasted long enough to warn about, from a series of observations. Thread-safe:
/// the watchdog observes while the poll thread may read <see cref="IsUnresponsive"/>.
/// </summary>
public sealed class HangTracker(TimeSpan threshold)
{
    private readonly object _gate = new();
    private DateTimeOffset? _since;
    private bool _reported;

    public TimeSpan Threshold { get; } = threshold;

    /// <summary>True while the last observation was "not responding".</summary>
    public bool IsUnresponsive { get { lock (_gate) return _since is not null; } }

    /// <summary>How long Mathcad has been unresponsive as of <paramref name="now"/>, or null if it is responding.</summary>
    public TimeSpan? UnresponsiveFor(DateTimeOffset now) { lock (_gate) return now - _since; }

    public HangChange Observe(bool responding, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (responding)
            {
                var wasReported = _reported;
                _since = null;
                _reported = false;
                return wasReported ? HangChange.Recovered : HangChange.None;
            }
            _since ??= now;
            if (_reported || now - _since.Value < Threshold) return HangChange.None;
            _reported = true;
            return HangChange.Hung;
        }
    }

    /// <summary>Mathcad is gone (exited or crashed): forget any hang without reporting a recovery.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _since = null;
            _reported = false;
        }
    }
}
