using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Services;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// When a Windows Update change is in force now and when it waits for a restart. Pure logic: no
/// service or registry value is touched.
/// </summary>
public class WindowsUpdateRestartTests
{
    [Fact]
    public void Registry_and_scm_agreeing_needs_no_restart()
    {
        WindowsUpdateControl.RestartNeeded([
            new("wuauserv", 4, 4, false),
            new("UsoSvc", 4, 4, false),
            new("WaaSMedicSvc", 3, 3, true),   // protected, left as it was, running: fine
            new("uhssvc", -1, null, false),     // not on this build
        ]).Should().BeFalse();

        WindowsUpdateControl.RestartNeeded([new("wuauserv", 3, 3, true), new("UsoSvc", 2, 2, true)]).Should().BeFalse();
    }

    [Fact]
    public void A_registry_only_start_type_waits_for_the_next_boot()
    {
        // Written to the registry (the SCM refused), so the SCM still runs with the old value.
        WindowsUpdateControl.RestartNeeded([new("wuauserv", 4, 3, false)]).Should().BeTrue();
        // Same the other way round, after a Restore through the registry fallback.
        WindowsUpdateControl.RestartNeeded([new("UsoSvc", 2, 4, false)]).Should().BeTrue();
    }

    [Fact]
    public void A_disabled_service_that_is_still_running_needs_a_restart()
    {
        WindowsUpdateControl.RestartNeeded([new("wuauserv", 4, 4, true)]).Should().BeTrue();
    }

    [Fact]
    public void An_unreadable_service_does_not_count_as_pending()
    {
        WindowsUpdateControl.RestartNeeded([new("WaaSMedicSvc", 3, null, false), new("x", 3, -1, false)]).Should().BeFalse();
    }

    [Fact]
    public void Details_are_empty_for_a_clean_change()
    {
        WindowsUpdateControl.ChangeDetails(true, [], [], []).Should().BeNull();
        WindowsUpdateControl.ChangeDetails(false, [], [], []).Should().BeNull();
    }

    [Fact]
    public void Details_name_protected_pending_and_running_services()
    {
        var text = WindowsUpdateControl.ChangeDetails(true, ["WaaSMedicSvc"], ["uhssvc"], ["wuauserv"]);
        text.Should().Contain("Windows protects WaaSMedicSvc, so that service was left as it was");
        text.Should().Contain("new start type of uhssvc at the next restart");
        text.Should().Contain("wuauserv did not stop");

        WindowsUpdateControl.ChangeDetails(false, ["WaaSMedicSvc", "uhssvc"], [], [])
            .Should().Be("Windows protects WaaSMedicSvc, uhssvc, so their start type could not be put back.");
    }

    [Fact]
    public void The_result_says_restart_needed_only_when_it_is()
    {
        WindowsUpdateControl.DisabledText(false, null).Should().EndWith("This takes effect now; no restart is needed.")
            .And.NotContain(WindowsUpdateControl.RestartNeededText);
        WindowsUpdateControl.DisabledText(true, "wuauserv did not stop.")
            .Should().Contain("\n\nRestart needed for this to take effect.\n\nwuauserv did not stop.");
        WindowsUpdateControl.RestoredText(true, null).Should().EndWith(WindowsUpdateControl.RestartNeededText);
        WindowsUpdateControl.RestoredText(false, null).Should().StartWith("Services, tasks and policy are back")
            .And.EndWith("no restart is needed.");
    }

    [Fact]
    public void Live_state_reads_the_scm_without_changing_anything()
    {
        // RpcSs is always running and automatic; a made-up name does not exist.
        ServiceProvider.LiveState("RpcSs").Should().Be((2, true));
        ServiceProvider.LiveState("PowerXNoSuchService_" + Guid.NewGuid().ToString("N")).Should().BeNull();
        // Status reads both sides and must not throw on any machine.
        WindowsUpdateControl.Status().Should().NotBeNull();
    }
}
