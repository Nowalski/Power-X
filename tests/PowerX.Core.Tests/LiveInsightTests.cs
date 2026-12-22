using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Disk activity, the activity history, GPU use per process, the process map, "what is
/// using this file" and closing a connection.</summary>
public class LiveInsightTests
{
    private static ProcessInfo P(int pid, string name, double cpu = 0, ulong mem = 0, double io = 0, ulong priv = 0) => new()
    {
        Pid = pid, ParentPid = 0, Name = name, SessionId = 1, ThreadCount = 1, HandleCount = 1, BasePriority = 8,
        CpuPercent = cpu, WorkingSetBytes = mem, PrivateBytes = priv, IoBytesPerSec = io, HardFaultDelta = 0, StartTime = null,
    };

    private static ProcessSnapshot Snap(params ProcessInfo[] p) => new(p, DateTimeOffset.UnixEpoch, p.Length, p.Length);

    // ---- disks

    [Theory]
    [InlineData("0 C:", 0, "C:")]
    [InlineData("1 D: E:", 1, "D: E:")]
    [InlineData("12", 12, "")]
    public void A_disk_instance_is_its_number_and_letters(string instance, int number, string drives) =>
        DiskMetricsProvider.ParseInstance(instance).Should().Be((number, drives));

    [Theory]
    [InlineData("_Total")]
    [InlineData("")]
    [InlineData("C:")]
    public void Other_instances_are_not_disks(string instance) =>
        DiskMetricsProvider.ParseInstance(instance).Should().BeNull();

    [Fact]
    public void Disks_are_combined_in_order_and_an_idle_one_has_no_response_time()
    {
        var disks = DiskMetricsProvider.Combine(
            [("_Total", 80), ("1 D:", 100.4), ("0 C:", 60)],
            [("0 C:", 1000), ("1 D:", 0), ("_Total", 1000)],
            [("0 C:", 500), ("1 D:", 0)],
            [("0 C:", 0.0021), ("1 D:", 0)],
            [("0 C:", 2)]);
        disks.Select(d => d.Name).Should().Equal("Disk 0 (C:)", "Disk 1 (D:)");
        disks[0].ActivePercent.Should().Be(40);
        disks[0].ResponseMs.Should().BeApproximately(2.1, 1e-9);
        disks[0].QueueLength.Should().Be(2);
        disks[1].ActivePercent.Should().Be(0);   // idle a little over 100
        disks[1].ResponseMs.Should().BeNull();
        var all = new DiskMetrics(disks, default);
        all.ActivePercent.Should().Be(40);
        all.ReadBytesPerSec.Should().Be(1000);
        all.WriteBytesPerSec.Should().Be(500);
    }

    [Fact]
    public void Live_disk_sample_is_in_range_or_says_it_is_unavailable()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var provider = new DiskMetricsProvider();
        Thread.Sleep(200);
        var r = provider.Sample();
        if (r.Value is not { } m) { r.Detail.Should().NotBeNullOrEmpty(); return; }
        m.Disks.Should().NotBeEmpty();
        m.Disks.Should().OnlyContain(d => d.ActivePercent >= 0 && d.ActivePercent <= 100 && d.ReadBytesPerSec >= 0 && d.QueueLength >= 0);
    }

    // ---- activity history

    private const long Second = TimeSpan.TicksPerSecond;
    private static ActivityHistory History(int capacity = 6) => new(capacity, TimeSpan.FromSeconds(10), top: 2);

    [Fact]
    public void A_moment_adds_up_a_programs_processes_and_averages_over_time()
    {
        var h = History();
        h.Add(Snap(P(0, "Idle", 50), P(1, "a.exe", 10, 100), P(2, "A.exe", 20, 300), P(3, "b.exe", 5, 900)), 100 * Second);
        // Three seconds without a.exe: its 30% held for one second out of four.
        h.Add(Snap(P(0, "Idle", 95), P(3, "b.exe", 5, 900)), 103 * Second);
        var m = h.At(105 * Second)!;
        m.TopCpu[0].Name.Should().Be("a.exe");
        m.TopCpu[0].Processes.Should().Be(2);
        m.TopCpu[0].CpuPercent.Should().BeApproximately(7.5, 1e-9);
        m.TopCpu[1].CpuPercent.Should().BeApproximately(5, 1e-9);
        m.TopMemory[0].Name.Should().Be("b.exe");
        m.TopIo.Should().BeEmpty();
        m.CpuPercent.Should().BeApproximately(12.5, 1e-9);
    }

    [Fact]
    public void Nothing_is_reported_for_a_gap_or_what_has_been_dropped()
    {
        var h = History(capacity: 2);
        h.Add(Snap(P(1, "a.exe", 10)), 5 * Second);
        h.Add(Snap(P(1, "a.exe", 20)), 45 * Second);
        h.At(9 * Second)!.CpuPercent.Should().Be(10);
        h.At(10 * Second).Should().BeNull();
        h.At(44 * Second)!.CpuPercent.Should().Be(20);
        h.Add(Snap(P(1, "a.exe", 30)), 55 * Second);
        h.Add(Snap(P(1, "a.exe", 40)), 65 * Second);
        h.At(5 * Second).Should().BeNull();
        h.At(45 * Second)!.CpuPercent.Should().Be(20);
        h.LatestTicks.Should().Be(65 * Second);
    }

    [Fact]
    public void The_busiest_moment_is_found_within_the_range_shown()
    {
        var h = History();
        h.Add(Snap(P(1, "a.exe", 90)), 5 * Second);
        h.Add(Snap(P(1, "b.exe", 40)), 15 * Second);
        h.Add(Snap(P(1, "c.exe", 10)), 25 * Second);
        h.Busiest(0)!.TopCpu[0].Name.Should().Be("a.exe");
        h.Busiest(0, m => -m.CpuPercent)!.TopCpu[0].Name.Should().Be("c.exe");
        h.Busiest(12 * Second)!.TopCpu[0].Name.Should().Be("b.exe");
        h.Busiest(20 * Second)!.TopCpu[0].Name.Should().Be("c.exe");
        h.Busiest(99 * Second)!.TopCpu[0].Name.Should().Be("c.exe", "the open bucket is the newest there is");
    }

    [Fact]
    public void A_list_that_could_not_be_read_is_not_a_quiet_moment()
    {
        var h = History();
        h.Add(Snap(), 5 * Second);
        h.At(5 * Second).Should().BeNull();
        h.Busiest(0).Should().BeNull();
    }

    [Fact]
    public void Times_below_zero_fall_into_the_right_ten_seconds()
    {
        var h = History();
        h.Add(Snap(P(1, "a.exe", 10)), -5 * Second);
        h.Add(Snap(P(1, "b.exe", 10)), 1 * Second);
        h.At(-1 * Second)!.TopCpu[0].Name.Should().Be("a.exe");
        h.At(0)!.TopCpu[0].Name.Should().Be("b.exe");
    }

    // ---- GPU per process

    [Fact]
    public void A_processs_gpu_use_is_its_busiest_engine_and_a_groups_adds_up_per_engine()
    {
        const string luid = "luid_0x00000000_0x0001E92C", other = "luid_0x00000000_0x0000AAAA";
        var use = new GpuProcessUsage();
        GpuMetricsProvider.GroupEngineLoads(
        [
            ($"pid_10_{luid}_phys_0_eng_0_engtype_3D", 30),
            ($"pid_10_{luid}_phys_0_eng_1_engtype_VideoDecode", 40),
            ($"pid_11_{luid}_phys_0_eng_0_engtype_3D", 25),
            ($"pid_11_{other}_phys_0_eng_0_engtype_3D", 35),
            ($"pid_12_{luid}_phys_0_eng_0_engtype_3D", 0),
        ], [], use);
        use.Of(10).Should().Be(40);
        use.Of(11).Should().Be(35);
        use.Of(12).Should().Be(0);
        use.Of([10, 11]).Should().Be(55);
        use.Of(99).Should().Be(0);
    }

    // ---- process map

    [Fact]
    public void The_cpu_map_fills_the_whole_processor()
    {
        var snap = Snap(P(0, "Idle", 60), P(1, "a.exe", 10), P(2, "a.exe", 5), P(3, "b.exe", 20), P(4, "c.exe", 1), P(5, "quiet.exe"));
        var map = ProcessMap.Build(snap, ProcessMapMetric.Cpu, totalCpu: 40, max: 2);
        map.Sum(b => b.Value).Should().BeApproximately(100, 1e-9);
        map.Select(b => b.Kind).Should().Equal(ProcessMapKind.Idle, ProcessMapKind.Program, ProcessMapKind.Program, ProcessMapKind.System, ProcessMapKind.Others);
        map.Single(b => b.Name == "a.exe").Should().Match<ProcessMapBlock>(b => b.Processes == 2 && b.MainPid == 1 && b.Value == 15);
    }

    [Fact]
    public void Processes_that_add_up_to_more_than_the_total_leave_no_negative_block()
    {
        var map = ProcessMap.Build(Snap(P(1, "a.exe", 100.2)), ProcessMapMetric.Cpu, totalCpu: 97);
        map.Should().OnlyContain(b => b.Value > 0);
        map.Should().ContainSingle();
    }

    [Fact]
    public void The_memory_map_counts_private_memory()
    {
        var map = ProcessMap.Build(Snap(P(1, "a.exe", mem: 900, priv: 10), P(2, "b.exe", mem: 100, priv: 50)), ProcessMapMetric.Memory, 5);
        map.Select(b => (b.Name, b.Value)).Should().Equal(("b.exe", 50d), ("a.exe", 10d));
    }

    // ---- what is using this file

    [Theory]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData("//server/share/file.txt")]
    [InlineData(@"\\?\C:\file.txt")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData("file.txt")]
    [InlineData(@"C:file.txt")]
    [InlineData(@"C:\file.txt:stream")]
    [InlineData(@"C:\*.txt")]
    [InlineData("")]
    public void Paths_that_are_not_plainly_on_this_pc_are_refused(string path)
    {
        FileLocks.Refusal(path).Should().NotBeNull();
        FileLocks.Find(path).HasValue.Should().BeFalse();
    }

    [Fact]
    public void A_pasted_path_loses_its_quotes()
    {
        FileLocks.Clean(" \"C:\\My files\\a.txt\" ").Should().Be(@"C:\My files\a.txt");
        FileLocks.Refusal(@"C:\My files\a.txt").Should().BeNull();
    }

    [Fact]
    public void A_folder_is_listed_with_what_is_below_it_up_to_the_cap()
    {
        string dir = Directory.CreateTempSubdirectory("powerx-locks").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            foreach (string n in new[] { "a", "b", Path.Combine("sub", "c") }) File.WriteAllText(Path.Combine(dir, n), "");
            FileLocks.FilesIn(dir, 3).Should().Match<(IReadOnlyList<string> Files, bool Capped)>(r => r.Files.Count == 3 && !r.Capped);
            FileLocks.FilesIn(dir, 2).Should().Match<(IReadOnlyList<string> Files, bool Capped)>(r => r.Files.Count == 2 && r.Capped);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_open_file_names_this_process_directly_and_through_its_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        string dir = Directory.CreateTempSubdirectory("powerx-locks").FullName;
        try
        {
            string file = Path.Combine(dir, "held.txt");
            File.WriteAllText(Path.Combine(dir, "free.txt"), "");
            using (new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                foreach (string path in new[] { file, dir })
                {
                    var r = FileLocks.Find(path);
                    r.Detail.Should().BeNull();
                    var me = r.Value!.Holders.Should().ContainSingle(h => h.Pid == Environment.ProcessId).Subject;
                    me.StartedAt.Should().Be(ProcessActions.StartTimeOf(Environment.ProcessId));
                    me.Name.Should().NotBeEmpty();
                }
            }
            FileLocks.Find(Path.Combine(dir, "free.txt")).Value!.Holders.Should().BeEmpty();
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---- windows and efficiency mode

    [Fact]
    public void A_window_scan_only_calls_apps_hung()
    {
        if (!OperatingSystem.IsWindows()) return;
        var scan = WindowOwners.Scan();
        scan.Hung.Should().BeSubsetOf(scan.Apps);
    }

    [Fact]
    public void Efficiency_mode_can_be_read_for_this_process()
    {
        if (!OperatingSystem.IsWindows()) return;
        ProcessActions.EfficiencyMode(Environment.ProcessId).Should().Be(false);
        ProcessActions.EfficiencyMode(4).Should().BeNull();
    }

    // ---- connections

    private static NetworkConnection Conn(string proto = "TCP", int local = 51000, string? remote = "192.0.2.7", int remotePort = 443,
        string state = "ESTABLISHED", int pid = 4321, string name = "chrome.exe") => new()
    {
        Protocol = proto, Pid = pid, ProcessName = name, LocalAddress = "192.0.2.24", LocalPort = local,
        RemoteAddress = remote, RemotePort = remotePort, State = state, IsListening = state == "LISTEN", Exposed = false,
    };

    [Theory]
    [InlineData("443", true)]      // the remote port
    [InlineData("51000", true)]    // the local port
    [InlineData("4321", true)]     // the process
    [InlineData("44", false)]      // part of a port is another port
    [InlineData("192", false)]
    [InlineData("192.0.2.7", true)]
    [InlineData("CHROME", true)]
    [InlineData("", true)]
    [InlineData("99999999999999", false)]
    public void Digits_are_a_whole_port_or_process_id(string filter, bool matches) =>
        ConnectionProvider.Matches(Conn(), filter).Should().Be(matches);

    [Fact]
    public void Only_open_ipv4_connections_can_be_closed()
    {
        ConnectionProvider.CanClose(Conn()).Should().BeTrue();
        ConnectionProvider.CanClose(Conn(proto: "TCPv6")).Should().BeFalse();
        ConnectionProvider.CanClose(Conn(proto: "UDP", state: "", remote: null)).Should().BeFalse();
        ConnectionProvider.CanClose(Conn(state: "LISTEN", remote: null)).Should().BeFalse();
        ConnectionProvider.CanClose(Conn(state: "TIME-WAIT")).Should().BeFalse();
    }

    [Fact]
    public void The_row_to_close_is_in_network_byte_order()
    {
        var row = ConnectionProvider.Row(Conn());
        row.State.Should().Be(12u);
        row.LocalPort.Should().Be(0x38C7u);     // 51000 = 0xC738
        row.RemotePort.Should().Be(0xBB01u);    // 443 = 0x01BB
        BitConverter.GetBytes(row.RemoteAddr).Should().Equal(192, 0, 2, 7);
    }

    [Fact]
    public void Closing_a_connection_ends_it_at_the_other_side()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        using var client = new System.Net.Sockets.TcpClient();
        client.Connect((System.Net.IPEndPoint)server.LocalEndpoint);
        using var accepted = server.AcceptTcpClient();
        int port = ((System.Net.IPEndPoint)client.Client.LocalEndPoint!).Port;
        var mine = ConnectionProvider.Enumerate(new Dictionary<int, string>())
            .Single(c => c.Protocol == "TCP" && c.LocalPort == port && c.Pid == Environment.ProcessId);

        ConnectionProvider.Close(mine with { Pid = 1 }).Success.Should().BeFalse("it belongs to another process");
        var r = ConnectionProvider.Close(mine);
        if (!r.Success) return;   // not an administrator
        ConnectionProvider.Close(mine).Success.Should().BeFalse("it is already closed");
    }
}
