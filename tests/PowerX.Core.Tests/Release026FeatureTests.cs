using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Session statistics, hour-long history, reliability history parsing, cleanup insights
/// and the largest-files collector added in 0.1.26.</summary>
public class Release026FeatureTests
{
    // ---------------------------------------------------------------- SessionStats

    [Fact]
    public void SessionStats_tracks_min_mean_max_and_ignores_nan()
    {
        var s = new SessionStats();
        s.Count.Should().Be(0);
        s.Mean.Should().Be(0);
        foreach (var v in new[] { 10.0, 30, double.NaN, 20, double.PositiveInfinity }) s.Add(v);
        s.Count.Should().Be(3);
        s.Min.Should().Be(10);
        s.Max.Should().Be(30);
        s.Mean.Should().BeApproximately(20, 1e-9);
    }

    [Fact]
    public void SessionStats_reset_starts_over_and_moves_since()
    {
        var s = new SessionStats();
        s.Add(99);
        var at = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        s.Reset(at);
        s.Count.Should().Be(0);
        s.Since.Should().Be(at);
        s.Add(-5);
        s.Min.Should().Be(-5);
        s.Max.Should().Be(-5);
    }

    // ---------------------------------------------------------------- BucketedRing

    private static long Sec(double s) => (long)(s * TimeSpan.TicksPerSecond);

    [Fact]
    public void BucketedRing_averages_each_bucket_and_shows_the_open_one_last()
    {
        var r = new BucketedRing(4, TimeSpan.FromSeconds(10));
        r.Add(10, Sec(0)); r.Add(20, Sec(5));      // bucket 0 -> 15
        r.Add(40, Sec(10)); r.Add(60, Sec(19));    // bucket 1 -> 50
        r.Add(7, Sec(21));                         // open bucket 2
        r.Count.Should().Be(2);
        r.ToArray().Should().Equal(15, 50, 7);
        r.Covered.Should().Be(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void BucketedRing_skips_empty_buckets_and_drops_the_oldest_when_full()
    {
        var r = new BucketedRing(2, TimeSpan.FromSeconds(10));
        r.Add(1, Sec(0));
        r.Add(2, Sec(100));   // a 90 s gap (sleep): no zero buckets are invented
        r.Add(3, Sec(200));
        r.Add(4, Sec(300));
        r.Count.Should().Be(2);
        r.ToArray().Should().Equal(2, 3, 4);
    }

    [Fact]
    public void BucketedRing_rejects_a_zero_bucket()
    {
        var act = () => new BucketedRing(10, TimeSpan.Zero);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    // ---------------------------------------------------------------- ReliabilityHistory

    [Fact]
    public void ToPowerEvent_maps_the_system_log_events()
    {
        var t = new DateTime(2026, 11, 27, 17, 33, 57, DateTimeKind.Local);
        ReliabilityHistory.ToPowerEvent("EventLog", 6005, t, [])!.Kind.Should().Be(PowerEventKind.Startup);
        ReliabilityHistory.ToPowerEvent("EventLog", 6006, t, [])!.Kind.Should().Be(PowerEventKind.CleanShutdown);
        ReliabilityHistory.ToPowerEvent("EventLog", 6008, t, [])!.IsProblem.Should().BeTrue();
        ReliabilityHistory.ToPowerEvent("Microsoft-Windows-Kernel-Power", 41, t, [])!.IsProblem.Should().BeTrue();
        ReliabilityHistory.ToPowerEvent("EventLog", 6013, t, []).Should().BeNull();
        ReliabilityHistory.ToPowerEvent("EventLog", 6005, null, []).Should().BeNull();
    }

    [Fact]
    public void ToPowerEvent_reads_who_asked_for_a_restart()
    {
        var e = ReliabilityHistory.ToPowerEvent("User32", 1074, DateTime.Now,
        [
            @"C:\Windows\servicing\TrustedInstaller.exe (DESKTOP)", "DESKTOP",
            "Operating System: Upgrade (Planned)", "0x80020003", "restart", "", @"NT AUTHORITY\SYSTEM",
        ])!;
        e.Kind.Should().Be(PowerEventKind.RequestedRestart);
        e.Process.Should().Be("TrustedInstaller.exe");
        e.Reason.Should().Be("Operating System: Upgrade (Planned)");
        e.Action.Should().Be("restart");
        ReliabilityHistory.Describe(e).Should().Be("Restart requested by TrustedInstaller.exe (Operating System: Upgrade (Planned))");
    }

    [Fact]
    public void ToPowerEvent_survives_a_1074_with_missing_properties()
    {
        var e = ReliabilityHistory.ToPowerEvent("User32", 1074, DateTime.Now, [])!;
        e.Process.Should().BeNull();
        ReliabilityHistory.Describe(e).Should().Be("Restart");
    }

    [Theory]
    [InlineData("Application Error", 1000, ReliabilityCategory.AppFailure, false)]
    [InlineData("Application Hang", 1002, ReliabilityCategory.AppFailure, false)]
    [InlineData("Microsoft-Windows-WindowsUpdateClient", 19, ReliabilityCategory.Update, false)]
    [InlineData("Microsoft-Windows-WindowsUpdateClient", 20, ReliabilityCategory.Update, true)]
    [InlineData("MsiInstaller", 1033, ReliabilityCategory.Install, false)]
    [InlineData("MsiInstaller", 11708, ReliabilityCategory.Install, true)]
    [InlineData("Microsoft-Windows-UserPnp", 20001, ReliabilityCategory.Driver, false)]
    [InlineData("EventLog", 6008, ReliabilityCategory.WindowsFailure, false)]
    [InlineData("Something else", 1, ReliabilityCategory.Other, false)]
    public void Classify_groups_records_like_reliability_monitor(string source, int id, ReliabilityCategory cat, bool failed)
    {
        ReliabilityHistory.Classify(source, id).Should().Be((cat, failed));
    }

    [Theory]
    [InlineData("9NMPJ99VJBWV-Microsoft.YourPhone", "Microsoft.YourPhone")]
    [InlineData("2026-11 Cumulative Update for Windows 11", "2026-11 Cumulative Update for Windows 11")]
    [InlineData("game.exe", "game.exe")]
    public void TidyProduct_drops_the_store_product_id(string raw, string tidy) =>
        ReliabilityHistory.TidyProduct(raw).Should().Be(tidy);

    [Fact]
    public void Summarize_picks_the_faulting_module_and_explains_known_update_errors()
    {
        var crash = new ReliabilityRecord
        {
            When = DateTimeOffset.Now, Category = ReliabilityCategory.AppFailure, Source = "Application Error", EventId = 1000,
            Message = "Faulting application name: game.exe, version: 1.0.0.0, time stamp: 0x1\r\nFaulting module name: nvwgf2umx.dll, version: 32.0, time stamp: 0x2\r\nException code: 0xc0000005",
        };
        ReliabilityHistory.Summarize(crash).Should().Be("Crashed in nvwgf2umx.dll (0xc0000005)");

        var update = new ReliabilityRecord
        {
            When = DateTimeOffset.Now, Category = ReliabilityCategory.Update, Source = "Microsoft-Windows-WindowsUpdateClient", EventId = 20, Failed = true,
            Message = "Installation Failure: Windows failed to install the following update with error 0x80073D02: 9NMPJ99VJBWV-Microsoft.YourPhone.",
        };
        ReliabilityHistory.Summarize(update).Should().StartWith("Failed with error 0x80073D02: the app was in use");
    }

    [Theory]
    [InlineData("MsiInstaller", "Windows Installer installed the product. Product Name: X. Installation success or error status: 0.", false)]
    [InlineData("MsiInstaller", "Windows Installer installed the product. Product Name: X. Installation success or error status: 3010.", false)]
    [InlineData("MsiInstaller", "Windows Installer installed the product. Product Name: X. Installation success or error status: 1603.", true)]
    [InlineData("Application Error", "status: 1603", false)]
    public void MsiFailed_reads_the_status_in_the_message(string source, string message, bool failed) =>
        ReliabilityHistory.MsiFailed(source, message).Should().Be(failed);

    [Fact]
    public void Summary_counts_and_report_text()
    {
        var now = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        var s = new ReliabilitySummary
        {
            LastBoot = now.AddHours(-30), Uptime = TimeSpan.FromHours(30),
            PowerEvents =
            [
                new PowerEvent { Kind = PowerEventKind.UnexpectedShutdown, When = now.AddDays(-2) },
                new PowerEvent { Kind = PowerEventKind.Startup, When = now.AddDays(-2) },
            ],
            Records =
            [
                new ReliabilityRecord { When = now.AddDays(-1), Category = ReliabilityCategory.AppFailure, Source = "Application Error", EventId = 1000, Product = "game.exe" },
                new ReliabilityRecord { When = now.AddDays(-3), Category = ReliabilityCategory.Update, Source = "Microsoft-Windows-WindowsUpdateClient", EventId = 20, Product = "KB1", Failed = true },
            ],
            Stability = [new StabilityPoint(now.AddDays(-1), 7.25)],
        };
        s.UnexpectedShutdowns.Should().Be(1);
        s.AppFailures.Should().Be(1);
        s.FailedUpdates.Should().Be(1);
        s.CurrentStability.Should().Be(7.25);

        string text = ReliabilityHistory.FormatReport(s, now);
        text.Should().Contain("Stability index:       7.3 / 10")
            .And.Contain("Unexpected shutdowns:  1")
            .And.Contain("FAILED KB1")
            .And.Contain("Restart pending:       no");
    }

    // ---------------------------------------------------------------- CleanupInsights

    [Fact]
    public void Every_cleanup_target_has_a_group_and_a_safety_label()
    {
        foreach (var t in CleanupScanner.BuildTargets())
        {
            CleanupInsights.GroupName(CleanupInsights.GroupOf(t.Id)).Should().NotBeNullOrWhiteSpace();
            CleanupInsights.SafetyLabel(CleanupInsights.SafetyOf(t.Id)).Should().NotBeNullOrWhiteSpace();
        }
        CleanupInsights.SafetyOf("crash-dumps").Should().Be(CleanupSafety.KeepUntilDiagnosed);
        CleanupInsights.GroupOf("chrome-cache").Should().Be(CleanupGroup.Browsers);
    }

    [Fact]
    public void Preview_lists_the_largest_files_first_and_deletes_nothing()
    {
        string root = Path.Combine(Path.GetTempPath(), "px-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        try
        {
            File.WriteAllBytes(Path.Combine(root, "small.bin"), new byte[10]);
            File.WriteAllBytes(Path.Combine(root, "sub", "big.bin"), new byte[5000]);
            File.WriteAllBytes(Path.Combine(root, "mid.bin"), new byte[300]);
            var target = new CleanupTarget { Id = "t", Name = "t", Description = "", Paths = [root] };

            var top = CleanupInsights.Preview(target, 2);

            top.Select(p => Path.GetFileName(p.Path)).Should().Equal("big.bin", "mid.bin");
            top[0].SizeBytes.Should().Be(5000);
            File.Exists(Path.Combine(root, "small.bin")).Should().BeTrue();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Preview_of_the_recycle_bin_is_empty()
    {
        var bin = new CleanupTarget { Id = "recycle-bin", Name = "Recycle Bin", Description = "", Paths = [], IsRecycleBin = true };
        CleanupInsights.Preview(bin).Should().BeEmpty();
    }

    [Fact]
    public void History_round_trips_newest_first_and_skips_bad_lines()
    {
        string path = Path.Combine(Path.GetTempPath(), "px-hist-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var first = new CleanupRun
            {
                When = DateTimeOffset.Now.AddDays(-1),
                Items = [new CleanupRunItem { Id = "user-temp", Name = "Temp", EstimatedBytes = 1000, FreedBytes = 900, Deleted = 9, Failed = 1 }],
            };
            var second = new CleanupRun { When = DateTimeOffset.Now, Cancelled = true, Items = [] };
            CleanupInsights.Record(first, path);
            File.AppendAllText(path, "{not json\n");
            CleanupInsights.Record(second, path);

            var runs = CleanupInsights.History(path);
            runs.Should().HaveCount(2);
            runs[0].Cancelled.Should().BeTrue();
            runs[1].FreedBytes.Should().Be(900);
            runs[1].EstimatedBytes.Should().Be(1000);
            runs[1].Failed.Should().Be(1);
        }
        finally { File.Delete(path); }
    }

    // ---------------------------------------------------------------- SafeFile

    [Fact]
    public void SafeFile_appends_and_writes_new_temp_files()
    {
        string dir = Path.Combine(Path.GetTempPath(), "px-safefile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "crash.log");
            SafeFile.AppendAllText(log, "one\n").Should().BeTrue();
            SafeFile.AppendAllText(log, "two\n").Should().BeTrue();
            File.ReadAllText(log).Should().Be("one\ntwo\n");

            string tmp = SafeFile.WriteNewTemp(Path.Combine(dir, "settings.json"), "{}");
            Path.GetDirectoryName(tmp).Should().Be(dir);
            File.ReadAllText(tmp).Should().Be("{}");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SafeFile_refuses_to_append_through_a_hard_link()
    {
        string dir = Path.Combine(Path.GetTempPath(), "px-safefile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string victim = Path.Combine(dir, "victim.txt");
            File.WriteAllText(victim, "original");
            string link = Path.Combine(dir, "crash.log");
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                       Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /H \"{link}\" \"{victim}\"")
                   { CreateNoWindow = true, UseShellExecute = false })!)
                p.WaitForExit(10_000);
            File.Exists(link).Should().BeTrue("the test needs the hard link");

            SafeFile.AppendAllText(link, "injected").Should().BeFalse();
            File.ReadAllText(victim).Should().Be("original");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---------------------------------------------------------------- LargestFiles

    [Fact]
    public void LargestFiles_keeps_only_the_biggest()
    {
        string dir = Path.Combine(Path.GetTempPath(), "px-largest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var lf = new LargestFiles(3);
            for (int i = 1; i <= 10; i++)
            {
                string f = Path.Combine(dir, $"f{i}.bin");
                File.WriteAllBytes(f, new byte[i * 10]);
                lf.Offer(new FileInfo(f), i * 10);
            }
            lf.Snapshot().Select(e => e.SizeBytes).Should().Equal(100, 90, 80);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task FolderSizer_scan_reports_every_child_and_the_largest_files()
    {
        string dir = Path.Combine(Path.GetTempPath(), "px-sizer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "a"));
        Directory.CreateDirectory(Path.Combine(dir, "b"));
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "a", "x.bin"), new byte[2048]);
            File.WriteAllBytes(Path.Combine(dir, "b", "y.bin"), new byte[64]);
            File.WriteAllBytes(Path.Combine(dir, "loose.bin"), new byte[512]);

            var all = await FolderSizer.ScanAsync(dir);
            all.Select(e => e.Name).Should().BeEquivalentTo(["a", "b", "loose.bin"]);
            all[0].Name.Should().Be("a");

            var lf = new LargestFiles(2);
            await FolderSizer.ScanAsync(dir, null, null, default, lf);
            lf.Snapshot().Select(e => e.Name).Should().Equal("x.bin", "loose.bin");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
