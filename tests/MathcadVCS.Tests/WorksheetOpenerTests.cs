using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class WorksheetOpenerTests
{
    private readonly List<string> _done = [];
    private MathcadState _state = MathcadState.Closed;
    private TimeSpan _startsIn = TimeSpan.FromSeconds(44);
    private TimeSpan _waited;

    private WorksheetOpener Opener() => new(() => _state,
        p => { _done.Add($"start {p}"); _state = MathcadState.Starting; },
        p => _done.Add($"open {p} after {_waited.TotalSeconds:0} s"),
        t => { _waited += t; if (_waited >= _startsIn && _state == MathcadState.Starting) _state = MathcadState.Ready; });

    [Fact]
    public void Starts_a_closed_Mathcad_with_the_first_file_and_sends_the_others_once_it_is_ready()
    {
        var opener = Opener();
        foreach (var f in new[] { "a", "b", "c" }) opener.Open(f);
        Assert.Equal(["start a", "open b after 44 s", "open c after 44 s"], _done);
    }

    [Fact]
    public void Uses_a_running_Mathcad_straight_away()
    {
        _state = MathcadState.Ready;
        Opener().Open("a");
        Assert.Equal(["open a after 0 s"], _done);
    }

    [Fact]
    public void Does_not_wait_forever()
    {
        (_state, _startsIn) = (MathcadState.Starting, TimeSpan.MaxValue);
        Opener().Open("a");
        Assert.Equal([$"open a after {WorksheetOpener.MaxWait.TotalSeconds:0} s"], _done);
    }

    [Fact]
    public void Starts_Mathcad_again_if_it_closes_while_starting()
    {
        _state = MathcadState.Starting;
        new WorksheetOpener(() => _state, p => _done.Add($"start {p}"), p => _done.Add($"open {p}"), _ => _state = MathcadState.Closed).Open("a");
        Assert.Equal(["start a"], _done);
    }
}
