using System.ComponentModel;
using System.Reflection;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Regressions from the tenth sweep: process actions, repair jobs, tasks and opening folders.</summary>
public sealed class Sweep10o1Tests
{
    private const uint Idle = 0x40, Normal = 0x20;

    [Fact]
    public void A_process_already_at_Low_goes_back_to_Low_after_efficiency_mode()
    {
        // A backup tool that put itself at Low: on, then off again.
        ProcessActions.PriorityToRemember(Idle, alreadyOn: false).Should().Be(Idle);
        ProcessActions.PriorityAfterEfficiencyMode(Idle, remembered: Idle).Should().Be(Idle);
    }

    [Fact]
    public void Low_that_efficiency_mode_itself_set_is_not_remembered()
    {
        ProcessActions.PriorityToRemember(Idle, alreadyOn: true).Should().BeNull();
        ProcessActions.PriorityToRemember(Idle, alreadyOn: null).Should().BeNull();
        ProcessActions.PriorityToRemember(0, alreadyOn: false).Should().BeNull("0 means the priority could not be read");
        ProcessActions.PriorityToRemember(Normal, alreadyOn: true).Should().Be(Normal);
    }

    [Fact]
    public void A_service_the_user_turned_off_does_not_fail_the_update_reset()
    {
        var off = CommandRunner.StartFailure("wuauserv", new InvalidOperationException("Cannot start", new Win32Exception(1058)));
        off.Code.Should().Be(0);
        off.Line.Should().Contain("turned off");

        CommandRunner.StartFailure("wuauserv", new InvalidOperationException("Cannot start", new Win32Exception(5))).Code.Should().Be(1);
        CommandRunner.StartFailure("wuauserv", new System.TimeoutException()).Code.Should().Be(1);
    }

    [Fact]
    public void A_refused_task_does_not_ask_an_administrator_for_administrator_rights()
    {
        ScheduledTasks.WhyNotChanged(new UnauthorizedAccessException(), @"\T", elevated: true)
            .Should().Be(@"Windows does not let administrators change \T.");
        ScheduledTasks.WhyNotChanged(new TargetInvocationException(new UnauthorizedAccessException()), @"\T", elevated: false)
            .Should().Be(@"Administrator rights required for \T.");
        ScheduledTasks.WhyNotChanged(new IOException("busy"), @"\T", elevated: true).Should().Be("busy");
    }

    [Theory]
    [InlineData(@"C:\My setup", true, "\"C:\\My setup\\\"")]
    [InlineData(@"C:\My setup\", true, "\"C:\\My setup\\\"")]
    [InlineData(@"D:\", true, "\"D:\\\"")]
    [InlineData(@"C:\a b\c.zip", false, "/select,\"C:\\a b\\c.zip\"")]
    public void Explorer_gets_a_folder_as_a_folder_and_a_file_selected(string path, bool folder, string expected) =>
        ShellLauncher.ExplorerArgs(path, folder).Should().Be(expected);
}
