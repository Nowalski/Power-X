using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>End process tree ended descendants by ID alone, so a child that exited while the
/// confirmation was open could have its ID, and its fate, taken by an unrelated program.</summary>
public class EndTreeIdentityTests
{
    private static ProcessInfo P(int pid, DateTimeOffset? started) => new()
    {
        Pid = pid, ParentPid = 1, Name = "x", SessionId = 1, ThreadCount = 1, HandleCount = 1, BasePriority = 8,
        CpuPercent = 0, WorkingSetBytes = 0, PrivateBytes = 0, IoBytesPerSec = 0, HardFaultDelta = 0, StartTime = started,
    };

    [Fact]
    public void Snapshot_start_times_round_trip_to_the_FILETIME_the_end_check_compares()
    {
        const long fileTime = 133_800_000_123_456_789;
        var snap = new ProcessSnapshot([P(100, DateTimeOffset.FromFileTime(fileTime)), P(200, null)], DateTimeOffset.Now, 2, 2);
        var map = ProcessActions.StartTimes(snap);
        map.Should().ContainKey(100).WhoseValue.Should().Be(fileTime);
        map.Should().NotContainKey(200, "a process with no start time cannot be identified");
    }

    [Fact]
    public void Two_missing_start_times_do_not_establish_identity()
    {
        ProcessActions.SameProcess(null, null).Should().BeFalse();
        ProcessActions.SameProcess(0, 0).Should().BeFalse();
        ProcessActions.Ended(ActionResult.Fail(ProcessActions.UnknownIdentity)).Should().BeFalse();
    }

    [Fact]
    public void An_unidentified_child_stops_the_whole_tree_before_any_action()
    {
        // Impossible PIDs, even if a regression were to bypass the preflight check.
        var parent = P(int.MaxValue, DateTimeOffset.UnixEpoch);
        var child = P(int.MaxValue - 1, null) with { ParentPid = parent.Pid };
        var snapshot = new ProcessSnapshot([parent, child], DateTimeOffset.Now, 2, 2);
        ProcessActions.EndTaskTree(parent.Pid, snapshot).Message.Should().Be(ProcessActions.UnknownIdentity);
    }

    [Fact]
    public void A_child_whose_ID_went_to_another_program_counts_as_already_gone()
    {
        ProcessActions.Ended(ActionResult.Fail(ProcessActions.Replaced)).Should().BeTrue();
        ProcessActions.Ended(ActionResult.Fail(ProcessActions.AlreadyEnded)).Should().BeTrue();
        ProcessActions.Ended(ActionResult.Fail("End task failed: Access is denied.")).Should().BeFalse();
    }
}
