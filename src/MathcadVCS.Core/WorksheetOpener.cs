namespace MathcadVCS.Core;

public enum MathcadState { Closed, Starting, Ready }

/// <summary>
/// Decides how to open a worksheet in Mathcad. Windows opens one by starting Mathcad hidden and then sending it the file
/// name. If Mathcad takes long to start, that message is lost and an empty, invisible Mathcad stays behind (see
/// docs/FINDINGS.md). So a closed Mathcad is started with the file instead. That works for one file only, so the next
/// ones wait until Mathcad is ready and then go through Windows.
/// </summary>
/// <param name="state">What Mathcad is doing now.</param>
/// <param name="start">Starts Mathcad with a file.</param>
/// <param name="open">Has Windows open a file.</param>
/// <param name="wait">Waits for the given time.</param>
public sealed class WorksheetOpener(Func<MathcadState> state, Action<string> start, Action<string> open, Action<TimeSpan> wait)
{
    /// <summary>After this long, a file is handed to Windows even if Mathcad still seems to be starting.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    private readonly Lock _oneAtATime = new();

    /// <summary>Opens the file. Can take as long as <see cref="MaxWait"/>.</summary>
    public void Open(string path)
    {
        lock (_oneAtATime)
        {
            var now = state();
            for (var waited = TimeSpan.Zero; now == MathcadState.Starting && waited < MaxWait; waited += Step)
            {
                wait(Step);
                now = state();
            }
            if (now == MathcadState.Closed) start(path);
            else open(path);
        }
    }
}
