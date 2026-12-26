using System.ServiceProcess;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Services;
using Xunit;

namespace PowerX.Core.Tests;

public class ServiceAndFirewallTests
{
    [Fact]
    public void Restart_includes_indirect_dependents_after_both_parents_and_only_once()
    {
        var snapshot = ServiceProvider.RunningDependents("Root", name => name switch
        {
            "Root" => ["Left", "Right"],
            "Left" => ["Shared"],
            "Right" => ["SHARED"],
            "Shared" => ["Leaf"],
            _ => [],
        });
        snapshot.Value.Should().Equal("Right", "Left", "Shared", "Leaf");
    }

    [Fact]
    public void Unreadable_nested_dependents_are_not_an_empty_or_partial_snapshot()
    {
        var snapshot = ServiceProvider.RunningDependents("Root", name => name == "Root"
            ? ["Child"] : throw new UnauthorizedAccessException("denied"));
        snapshot.HasValue.Should().BeFalse();
        snapshot.Detail.Should().Contain("denied");
    }

    [Fact]
    public void An_unreadable_service_is_unknown_and_excluded_from_stopped()
    {
        var service = new ServiceEntry
        {
            Name = "Example", DisplayName = "Example", CanStop = false,
            StartMode = ServiceStartMode2.Manual,
            Status = ServiceProvider.SafeStatus(() => throw new InvalidOperationException()),
        };
        service.Status.Should().BeNull();
        service.StatusText.Should().Be("Unknown");
        service.IsStopped.Should().BeFalse();
        (service with { Status = ServiceControllerStatus.Paused }).IsStopped.Should().BeFalse();
        (service with { Status = ServiceControllerStatus.StopPending }).IsStopped.Should().BeFalse();
        (service with { Status = ServiceProvider.SafeStatus(() => ServiceControllerStatus.Stopped) })
            .IsStopped.Should().BeTrue();
    }

    [Fact]
    public void A_failed_stop_reports_any_dependents_that_could_not_be_restored()
    {
        var attempts = new List<string>();
        var result = ServiceProvider.FinishRestart(ActionResult.Fail("Another operation is already in progress."),
            ["First", "Second"], () => throw new InvalidOperationException(), name =>
            {
                attempts.Add(name);
                return name == "First" ? ActionResult.Fail("Denied") : ActionResult.Ok;
            });
        attempts.Should().Equal("First", "Second");
        result.Success.Should().BeFalse();
        result.Message.Should().Contain("already in progress").And.Contain("First").And.NotContain("Second");
    }

    [Fact]
    public void A_failed_start_reports_the_dependents_left_stopped()
    {
        var result = ServiceProvider.FinishRestart(ActionResult.Ok, ["Child"],
            () => ActionResult.Fail("Timed out."), _ => throw new InvalidOperationException());
        result.Success.Should().BeFalse();
        result.Message.Should().Contain("Timed out.").And.Contain("Child");
    }

    [Fact]
    public void Restart_restores_dependents_in_start_order()
    {
        var attempts = new List<string>();
        ActionResult Start(string name) { attempts.Add(name); return ActionResult.Ok; }
        var result = ServiceProvider.FinishRestart(ActionResult.Ok, ["First", "Second"], () => Start("Parent"), Start);
        result.Success.Should().BeTrue();
        attempts.Should().Equal("Parent", "First", "Second");
    }

    [Fact]
    public void Unknown_firewall_profiles_cannot_claim_the_firewall_is_on_or_off()
    {
        (new FirewallProfileState(true, true, true) { Known = false }).AllOn.Should().BeFalse();
        (new FirewallProfileState(false, true, false) { Known = false }).AnyOff.Should().BeFalse();
        new FirewallProfileState(true, true, true).AllOn.Should().BeTrue();
        new FirewallProfileState(false, true, false).AnyOff.Should().BeTrue();
    }

    [Fact]
    public void Windows_firewall_labels_use_the_system_dll_and_preserve_unresolved_ids()
    {
        const string raw = "@firewallapi.dll,-28502";
        string? requested = null;
        string text = FirewallRules.ResolveLabel(raw, source =>
        {
            requested = source;
            return "File and Printer Sharing";
        });
        requested.Should().Be($@"@{Environment.SystemDirectory}\FirewallAPI.dll,-28502");
        text.Should().Be("File and Printer Sharing");
        FirewallRules.ResolveLabel(raw, _ => null).Should().Be(raw);
    }

    [Theory]
    [InlineData("User rule")]
    [InlineData("@{Microsoft.Example?ms-resource://Example}")]
    [InlineData("@other.dll,-42")]
    [InlineData(@"@C:\Temp\FirewallAPI.dll,-42")]
    [InlineData("@FirewallAPI.dll,-1;extra")]
    [InlineData("@FirewallAPI.dll,-0")]
    [InlineData("@FirewallAPI.dll,-999999999")]
    public void Only_recognized_windows_firewall_ids_go_to_the_resource_loader(string raw)
    {
        FirewallRules.ResolveLabel(raw, _ => throw new InvalidOperationException()).Should().Be(raw);
    }

    [Fact]
    public void Invalid_firewall_fields_are_not_interpreted_as_inbound_or_block()
    {
        FirewallRules.DirectionOf(1).Should().Be(FwDirection.In);
        FirewallRules.DirectionOf(2).Should().Be(FwDirection.Out);
        FirewallRules.ActionOf(0).Should().Be(FwAction.Block);
        FirewallRules.ActionOf(1).Should().Be(FwAction.Allow);
        Assert.Throws<InvalidDataException>(() => FirewallRules.DirectionOf(0));
        Assert.Throws<InvalidDataException>(() => FirewallRules.ActionOf(99));
    }
}
