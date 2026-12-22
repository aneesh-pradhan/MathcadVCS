using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class NoticeActionTests
{
    [Fact]
    public void Actions_survive_being_stored_in_a_notification()
    {
        foreach (var a in new[]
                 {
                     NoticeAction.History,
                     new NoticeAction(NoticeActionKind.History, "hw3_1a2b"),
                     new NoticeAction(NoticeActionKind.OpenCopy, "hw #3 (a&b)=x;y_1a2b", "20261221-233217-000-ManualSnapshot"),
                     new NoticeAction(NoticeActionKind.OpenLog),
                 })
            Assert.Equal(a, NoticeAction.From(a.Arguments));
    }

    [Fact]
    public void Unknown_arguments_open_the_history()
    {
        Assert.Equal(NoticeAction.History, NoticeAction.From([]));
        Assert.Equal(NoticeAction.History, NoticeAction.From([new("action", "FormatDisk")]));
        Assert.Equal(NoticeAction.History, NoticeAction.From([new("action", "99")]));
    }
}
