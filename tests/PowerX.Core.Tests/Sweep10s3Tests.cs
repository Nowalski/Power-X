using System.Collections.Concurrent;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Crash;
using PowerX.Core.Telemetry;
using Xunit;

#pragma warning disable CA1416 // pure logic on Windows-only types

namespace PowerX.Core.Tests;

public class Sweep10s3Tests
{
    private static readonly DateTimeOffset Boot = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private static EventCrashRecord Kernel(EventCrashKind kind, DateTimeOffset when) => new()
    {
        Kind = kind, When = when, BugcheckCode = kind == EventCrashKind.Bugcheck ? 0x124 : null,
    };

    [Fact]
    public void A_blue_screen_is_one_entry_not_also_an_unexpected_shutdown()
    {
        var insights = CrashScanner.Merge([],
            [Kernel(EventCrashKind.Bugcheck, Boot.AddMinutes(2)), Kernel(EventCrashKind.UnexpectedShutdown, Boot)],
            new CrashScanner.ScanOptions());

        insights.Should().ContainSingle().Which.Source.Should().Contain("1001");
    }

    [Fact]
    public void An_unexpected_shutdown_of_another_day_is_still_listed()
    {
        var insights = CrashScanner.Merge([],
            [Kernel(EventCrashKind.Bugcheck, Boot), Kernel(EventCrashKind.UnexpectedShutdown, Boot.AddDays(1))],
            new CrashScanner.ScanOptions());

        insights.Should().HaveCount(2);
    }

    [Fact]
    public void No_crashes_with_an_unread_log_is_not_checked_rather_than_clean()
    {
        var scan = new CrashScan([]) { Unreadable = ["the System event log"] };

        scan.Note.Should().Contain("the System event log");
        HealthCheck.Safe(() => HealthCheck.CrashItems(scan, 20, new())).Should().BeNull();
    }

    [Fact]
    public void Unread_firewall_rules_are_named_and_the_profile_finding_stays()
    {
        var gaps = new ConcurrentQueue<string>();
        var items = HealthCheck.FirewallItems(new FirewallProfileState(true, false, true),
            ProviderResult<IReadOnlyList<FirewallRule>>.NotAvailable("boom"), gaps);

        items.Should().ContainSingle();
        gaps.Should().Equal("the firewall rules");
    }

    private static DriverEntry Driver(bool signed, bool known) => new()
    {
        Device = "d", Version = "1", Signed = signed, SignatureKnown = known,
    };

    [Fact]
    public void A_driver_Windows_says_nothing_about_is_not_counted_as_unsigned()
    {
        var items = HealthCheck.DriverItems(
            ProviderResult<IReadOnlyList<DriverEntry>>.Ok([Driver(false, known: false)]), new());

        items.Should().BeEmpty();
        Driver(false, known: true).Unsigned.Should().BeTrue();
    }

    [Fact]
    public void A_driver_list_that_stopped_part_way_is_named()
    {
        var gaps = new ConcurrentQueue<string>();
        HealthCheck.DriverItems(
            ProviderResult<IReadOnlyList<DriverEntry>>.Approximate([Driver(true, true)]), gaps);

        gaps.Should().Equal("some drivers");
    }

    [Fact]
    public void An_unread_system_log_is_not_no_critical_events()
    {
        var reading = new EventReading([]) { Unreadable = ["System"] };

        HealthCheck.Safe(() => HealthCheck.EventItems(reading, new())).Should().BeNull();
    }

    [Fact]
    public void A_category_one_snapshot_could_not_read_is_reported_as_not_compared()
    {
        ConfigSnapshot Snap(params SnapshotCategory[] failed) => new()
        {
            TakenAt = Boot, Items = [], FailedCategories = [.. failed],
        };

        var diff = SystemSnapshot.Diff(Snap(), Snap(SnapshotCategory.Driver));

        diff.NotCompared.Should().Equal(SnapshotCategory.Driver);
    }

    [Fact]
    public void The_report_does_not_print_zero_for_a_source_that_could_not_be_read()
    {
        var text = ReliabilityHistory.FormatReport(new ReliabilitySummary { RecordsRead = false });

        text.Should().Contain("App failures:          could not be read")
            .And.Contain("Unexpected shutdowns:  0");
    }
}
