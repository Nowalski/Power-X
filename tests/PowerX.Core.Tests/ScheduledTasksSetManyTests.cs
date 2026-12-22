using System.Runtime.InteropServices;
using FluentAssertions;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>ScheduledTasks.SetEnabledMany said it returned the first failure but always returned Ok.</summary>
public class ScheduledTasksSetManyTests
{
    [Fact]
    public void The_first_real_failure_is_returned_and_the_rest_are_still_set()
    {
        var set = new List<string>();
        var r = ScheduledTasks.SetEach([@"\A", @"\Denied", @"\Gone", @"\Broken", @"\B"], path =>
        {
            if (path == @"\Denied") throw new UnauthorizedAccessException();
            if (path == @"\Gone") throw new COMException("not found", unchecked((int)0x80070002));
            if (path == @"\Broken") throw new COMException("busy", unchecked((int)0x80070020));
            set.Add(path);
        });

        r.Success.Should().BeFalse();
        r.Message.Should().ContainEquivalentOf("administrator").And.Contain(@"\Denied");
        set.Should().Equal(@"\A", @"\B");
    }

    [Fact]
    public void Tasks_that_do_not_exist_are_not_a_failure()
    {
        var r = ScheduledTasks.SetEach([@"\Gone", @"\NoFolder\X"], path =>
            throw new COMException("gone", unchecked((int)(path.Contains("NoFolder") ? 0x80070003 : 0x80070002))));
        r.Should().Be(PowerX.Core.Processes.ActionResult.Ok);
    }
}
