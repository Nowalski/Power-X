using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The priority saved when efficiency mode was turned on was keyed by process ID alone,
/// so a process that reused the ID got another program's priority back.</summary>
public class EfficiencyModePriorityTests
{
    // IDs high enough not to clash with anything else using the shared table in a test run.
    [Fact]
    public void A_saved_priority_belongs_to_the_process_that_had_it()
    {
        const int pid = 900_001;
        ProcessActions.RememberPriority(pid, 1000, 0x80);   // HIGH_PRIORITY_CLASS
        ProcessActions.TakeRememberedPriority(pid, 2000).Should().BeNull("a later process with the same ID is another program");
        ProcessActions.TakeRememberedPriority(pid, 1000).Should().Be(0x80u);
        ProcessActions.TakeRememberedPriority(pid, 1000).Should().BeNull("it is taken, not copied");
    }

    [Fact]
    public void Remembering_for_a_new_process_drops_the_stale_entry_for_that_ID()
    {
        const int pid = 900_002;
        ProcessActions.RememberPriority(pid, 1000, 0x80);
        ProcessActions.RememberPriority(pid, 3000, 0x4000);  // BELOW_NORMAL
        ProcessActions.TakeRememberedPriority(pid, 1000).Should().BeNull();
        ProcessActions.TakeRememberedPriority(pid, 3000).Should().Be(0x4000u);
    }

    [Fact]
    public void An_unreadable_start_time_still_round_trips()
    {
        const int pid = 900_003;
        ProcessActions.RememberPriority(pid, null, 0x20);
        ProcessActions.TakeRememberedPriority(pid, null).Should().Be(0x20u);
    }
}
