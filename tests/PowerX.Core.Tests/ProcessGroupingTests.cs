using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The Processes page's grouped view: Apps, Background processes and Windows processes, with
/// same-name processes folded into one group. Hand-built processes, nothing real is read.
/// </summary>
public class ProcessGroupingTests
{
    private static ProcessInfo P(int pid, string name, int parent = 1, double cpu = 0, ulong ws = 0, int threads = 1) => new()
    {
        Pid = pid, ParentPid = parent, Name = name,
        SessionId = 1, ThreadCount = threads, HandleCount = 1, BasePriority = 8,
        CpuPercent = cpu, WorkingSetBytes = ws, PrivateBytes = 0, IoBytesPerSec = 0,
        HardFaultDelta = 0, StartTime = null,
    };

    [Fact]
    public void A_window_makes_every_process_of_that_name_an_app()
    {
        var procs = new[] { P(10, "chrome.exe"), P(11, "chrome.exe", parent: 10), P(12, "chrome.exe", parent: 10) };
        var groups = ProcessGrouping.Build(procs, new HashSet<int> { 10 });

        groups.Should().ContainSingle();
        groups[0].Category.Should().Be(ProcessCategory.App);
        groups[0].Members.Should().HaveCount(3);
        groups[0].Main.Pid.Should().Be(10);
    }

    [Fact]
    public void A_reused_parent_pid_does_not_make_a_new_helper_the_main_process()
    {
        var root = P(30, "browser.exe", parent: 10) with { StartTime = DateTimeOffset.UnixEpoch };
        var helper = P(10, "browser.exe", parent: 30) with { StartTime = DateTimeOffset.UnixEpoch.AddMinutes(1) };
        var groups = ProcessGrouping.Build([helper, root], new HashSet<int>());

        groups.Single().Main.Should().BeSameAs(root);
    }

    [Fact]
    public void A_group_with_no_known_root_uses_the_lowest_pid()
    {
        var groups = ProcessGrouping.Build([P(30, "x", 10), P(10, "x", 30)], new HashSet<int>());
        groups.Single().Main.Pid.Should().Be(10);
    }

    [Fact]
    public void A_single_process_needs_no_parent_lookup_or_allocation()
    {
        var p = P(30, "tool.exe");
        var groups = ProcessGrouping.Build([P(20, "warmup.exe"), p], new HashSet<int>());
        var group = groups.Single(g => g.Name == p.Name);
        _ = groups.Single(g => g != group).Main;
        long before = GC.GetAllocatedBytesForCurrentThread();
        var main = group.Main;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        main.Should().BeSameAs(p);
        allocated.Should().Be(0);
    }

    [Fact]
    public void Windows_processes_are_known_by_name_or_by_a_path_under_the_windows_folder()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var procs = new[] { P(20, "svchost.exe"), P(21, "oddhelper.exe"), P(22, "vendor.exe") };
        var groups = ProcessGrouping.Build(procs, new HashSet<int>(),
            pid => pid == 21 ? Path.Combine(win, "System32", "oddhelper.exe") : @"C:\Program Files\Vendor\vendor.exe");

        groups.Single(g => g.Name == "svchost.exe").Category.Should().Be(ProcessCategory.Windows);
        groups.Single(g => g.Name == "oddhelper.exe").Category.Should().Be(ProcessCategory.Windows);
        groups.Single(g => g.Name == "vendor.exe").Category.Should().Be(ProcessCategory.Background);
    }

    [Fact]
    public void Groups_come_in_section_order_and_sum_their_members()
    {
        var procs = new[]
        {
            P(30, "svchost.exe", cpu: 1, ws: 100, threads: 2),
            P(31, "svchost.exe", cpu: 2, ws: 200, threads: 3),
            P(32, "tool.exe"),
            P(33, "app.exe"),
        };
        var groups = ProcessGrouping.Build(procs, new HashSet<int> { 33 });

        groups.Select(g => g.Category).Should().BeInAscendingOrder();
        var svc = groups.Single(g => g.Name == "svchost.exe");
        svc.CpuPercent.Should().Be(3);
        svc.WorkingSetBytes.Should().Be(300UL);
        svc.ThreadCount.Should().Be(5);
    }

    [Fact]
    public void Names_group_case_insensitively_and_keys_differ_by_section()
    {
        var procs = new[] { P(40, "Code.exe"), P(41, "code.exe") };
        var groups = ProcessGrouping.Build(procs, new HashSet<int>());

        groups.Should().ContainSingle().Which.Members.Should().HaveCount(2);
        groups[0].Key.Should().StartWith($"{(int)ProcessCategory.Background}:");
    }

    [Fact]
    public void Group_totals_match_a_sum_over_members_including_io_and_an_empty_group()
    {
        var a = P(40, "x.exe", cpu: 0.1, ws: ulong.MaxValue / 4, threads: 7) with { IoBytesPerSec = 1.5 };
        var b = P(41, "x.exe", cpu: 0.2, ws: 3, threads: 5) with { IoBytesPerSec = 2.25 };
        var g = new ProcessGroup { Key = "k", Category = ProcessCategory.Background, Name = "x.exe", Members = [a, b] };

        g.CpuPercent.Should().Be(new[] { a, b }.Sum(m => m.CpuPercent));
        g.WorkingSetBytes.Should().Be(ulong.MaxValue / 4 + 3);
        g.IoBytesPerSec.Should().Be(3.75);
        g.ThreadCount.Should().Be(12);

        var empty = new ProcessGroup { Key = "e", Category = ProcessCategory.App, Name = "e", Members = [] };
        empty.CpuPercent.Should().Be(0);
        empty.WorkingSetBytes.Should().Be(0UL);
        empty.ThreadCount.Should().Be(0);
    }
}
