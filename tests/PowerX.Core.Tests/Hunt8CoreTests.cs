using System.Diagnostics;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;
using PowerX.Core.Programs;
using PowerX.Core.Transactions;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Regression tests for the bugs found in the sweep after 0.1.33 (Core: cleanup, storage,
/// updater, elevated launches).</summary>
public sealed class Hunt8CoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "px-hunt8-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _alsoDelete = [];

    public Hunt8CoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var d in _alsoDelete.Append(_root))
            try { Directory.Delete(d, recursive: true); } catch (Exception) { /* temp */ }
    }

    private string Write(string relative, int bytes, DateTime? modifiedUtc = null)
    {
        string p = Path.Combine([_root, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
        if (modifiedUtc is { } m) Age(p, m, folder: false);
        return p;
    }

    private static void Age(string path, DateTime utc, bool folder)
    {
        if (folder)
        {
            if (OperatingSystem.IsWindows()) Directory.SetCreationTimeUtc(path, utc);
            Directory.SetLastWriteTimeUtc(path, utc);
        }
        else
        {
            if (OperatingSystem.IsWindows()) File.SetCreationTimeUtc(path, utc);
            File.SetLastWriteTimeUtc(path, utc);
        }
    }

    private static CleanupTarget Target(string id, string path, TimeSpan minAge = default) =>
        new() { Id = id, Name = id, Description = "test", Paths = [path], MinAge = minAge };

    // ---------------------------------------------------------------- cleanup

    [Fact]
    public void A_new_empty_folder_in_temp_is_left_for_the_installer_that_just_made_it()
    {
        var old = DateTime.UtcNow.AddDays(-5);
        string temp = Path.Combine(_root, "Temp");
        Write("Temp/stale/setup.log", 10, old);
        string fresh = Directory.CreateDirectory(Path.Combine(temp, "nsx41.tmp")).FullName;
        string emptyOld = Directory.CreateDirectory(Path.Combine(temp, "abandoned")).FullName;
        Age(Path.Combine(temp, "stale"), old, folder: true);
        Age(emptyOld, old, folder: true);

        var r = CleanupScanner.Clean(Target("user-temp", temp, CleanupScanner.TempMinAge), new PortableCleanupFs(), null, CancellationToken.None);

        r.Deleted.Should().Be(1);
        Directory.Exists(fresh).Should().BeTrue("it is seconds old: something is about to use it");
        Directory.Exists(emptyOld).Should().BeFalse();
        Directory.Exists(Path.Combine(temp, "stale")).Should().BeFalse("emptying an old folder must not make it look new");
        Directory.Exists(temp).Should().BeTrue();
    }

    [Fact]
    public void Without_an_age_limit_empty_folders_still_go()
    {
        string cache = Path.Combine(_root, "Cache");
        Write("Cache/a/b/x.bin", 10);
        CleanupScanner.Clean(Target("edge-cache", cache), new PortableCleanupFs(), null, CancellationToken.None);
        Directory.GetFileSystemEntries(cache).Should().BeEmpty();
    }

    [Theory]
    [InlineData(@"C:\Temp\setup.", @"\\?\C:\Temp\setup.")]
    [InlineData(@"C:\Temp\old. \x.log", @"\\?\C:\Temp\old. \x.log")]
    [InlineData(@"C:\Temp\nul", @"\\?\C:\Temp\nul")]
    [InlineData(@"C:\Temp\aux.js", @"\\?\C:\Temp\aux.js")]
    [InlineData(@"C:\Temp\COM1.log", @"\\?\C:\Temp\COM1.log")]
    [InlineData(@"\\server\share\a.", @"\\?\UNC\server\share\a.")]
    [InlineData(@"C:\Temp\setup.exe", @"C:\Temp\setup.exe")]
    [InlineData(@"C:\Temp\.config\console.log", @"C:\Temp\.config\console.log")]
    [InlineData(@"C:\Temp\..\x.", @"C:\Temp\..\x.")]
    [InlineData(@"\\?\C:\Temp\a.", @"\\?\C:\Temp\a.")]
    [InlineData("/tmp/a.", "/tmp/a.")]
    public void Names_win32_would_rewrite_are_opened_literally(string path, string expected) =>
        CleanupScanner.VerbatimPath(path).Should().Be(expected);

    [Fact]
    public void Deleting_a_file_whose_name_ends_in_a_dot_leaves_its_neighbour_alone()
    {
        if (!OperatingSystem.IsWindows()) return;   // the name is only special to Win32
        string neighbour = Write("setup", 5);
        string dotted = @"\\?\" + neighbour + ".";
        File.WriteAllBytes(dotted, new byte[7]);
        CleanupScanner.RefuseRoot(_root, out string? final).Should().BeNull();

        CleanupScanner.TryDeleteContained(neighbour + ".", isDirectory: false, final!, out long length).Should().BeTrue();

        length.Should().Be(7);
        File.Exists(neighbour).Should().BeTrue();
        Directory.GetFileSystemEntries(_root).Should().ContainSingle();
    }

    [Fact]
    public void Recycle_bin_result_is_what_it_held_not_what_the_scan_saw()
    {
        // Emptied by hand between the scan and the clean.
        CleanupScanner.RecycleBinOutcome((10_000, 5), before: (0, 0), after: (0, 0), emptied: true)
            .Should().BeEquivalentTo(new CleanupOutcome(0, 0, 0));
        // Filled further since the scan.
        CleanupScanner.RecycleBinOutcome((10_000, 5), (15_000, 7), (0, 0), true).Freed.Should().Be(15_000);
        // Windows failed part way: what did go counts, the rest is reported as left.
        var partly = CleanupScanner.RecycleBinOutcome((10_000, 5), (10_000, 5), (4_000, 2), emptied: false);
        (partly.Freed, partly.Deleted, partly.Failed).Should().Be((6_000, 3, 2));
        // The bin could not be read: the scan's figures are all there is.
        CleanupScanner.RecycleBinOutcome((10_000, 5), null, null, true).Freed.Should().Be(10_000);
        CleanupScanner.RecycleBinOutcome((10_000, 5), null, null, false).Should().BeEquivalentTo(new CleanupOutcome(0, 0, 5));
    }

    [Fact]
    public void Damaged_history_lines_neither_break_the_totals_nor_get_copied_on()
    {
        string path = Path.Combine(_root, "history.jsonl");
        File.WriteAllLines(path,
        [
            "root:x:0:0:not a run at all",
            """{"When":"2026-12-01T10:00:00+00:00","Items":null}""",
            """{"When":"2026-12-01T10:00:00+00:00","Items":[null]}""",
        ]);
        CleanupInsights.Record(new CleanupRun
        {
            When = DateTimeOffset.UtcNow, Items = [new CleanupRunItem { Id = "a", Name = "A", FreedBytes = 5 }],
        }, path);

        var runs = CleanupInsights.History(path);
        runs.Should().ContainSingle();
        CleanupInsights.Totals(runs).FreedBytes.Should().Be(5);
        File.ReadAllText(path).Should().NotContain("not a run at all");
    }

    // ---------------------------------------------------------------- Steam libraries

    [Fact]
    public void Steam_libraries_are_read_from_new_and_old_library_files()
    {
        const string current = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t\t\"label\"\t\t\"\"\n" +
                               "\t\t\"apps\"\n\t\t{\n\t\t\t\"440\"\t\t\"25000000\"\n\t\t}\n\t}\n\t\"1\"\r\n\t{\r\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\r\n\t}\n}\n";
        CleanupScanner.ParseSteamLibraries(current).Should().Contain([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"]);
        CleanupScanner.ParseSteamLibraries("\"LibraryFolders\"\n{\n\t\"1\"\t\t\"E:\\\\Games\"\n}").Should().Equal(@"E:\Games");
        CleanupScanner.ParseSteamLibraries("").Should().BeEmpty();
    }

    [Fact]
    public void Shader_caches_of_other_steam_libraries_are_offered_by_app_folder_only()
    {
        using var m = new FakeMachine();
        string steam = m.Dir(m.Base, "Steam");
        string lib = m.Dir(m.Profile, "SteamLibrary");
        string app = m.Dir(lib, @"steamapps\shadercache\1091500");
        m.Dir(lib, @"steamapps\shadercache\not-an-app");
        m.Dir(lib, @"steamapps\common\Game");
        // Outside the profile on the system drive, inside Windows, and relative: all refused.
        m.Dir(m.Base, @"elsewhere\steamapps\shadercache\440");
        m.Dir(m.Windows, @"steamapps\shadercache\440");
        static string Q(string p) => p.Replace(@"\", @"\\");
        m.Dir(steam, "steamapps");
        File.WriteAllLines(FakeMachine.P(steam, @"steamapps\libraryfolders.vdf"),
            new[] { steam, lib, Path.Combine(m.Base, "elsewhere"), m.Windows, "SteamLibrary" }.Select(p => $"\t\t\"path\"\t\t\"{Q(p)}\""));

        var t = CleanupScanner.BuildTargets(m.Env(steam: steam)).Single(x => x.Id == "steam-library-cache");
        t.Paths.Should().Equal(app);
        t.Group.Should().Be(CleanupGroup.Apps);
        t.RecommendedDefault.Should().BeFalse();

        File.Delete(FakeMachine.P(steam, @"steamapps\libraryfolders.vdf"));
        CleanupScanner.BuildTargets(m.Env(steam: steam)).Should().NotContain(x => x.Id == "steam-library-cache");
    }

    // ---------------------------------------------------------------- time stamps

    /// <summary>A folder holding one file whose modified time .NET cannot represent, or null when
    /// this system cannot store one (needs Linux with tmpfs at /dev/shm).</summary>
    private string? FolderWithBogusTime()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return null;
        string dir;
        try { dir = Directory.CreateDirectory("/dev/shm/px-hunt8-" + Guid.NewGuid().ToString("N")).FullName; }
        catch (Exception) { return null; }
        _alsoDelete.Add(dir);
        foreach (var n in new[] { "a.bin", "b.bin", "c.bin" }) File.WriteAllBytes(Path.Combine(dir, n), new byte[100]);
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllBytes(Path.Combine(dir, "sub", "d.bin"), new byte[1000]);
        foreach (var n in new[] { "a.bin", "b.bin", "c.bin" })
        {
            using var p = Process.Start("touch", ["-d", "@400000000000", Path.Combine(dir, n)]);
            p.WaitForExit();
            if (p.ExitCode != 0) return null;
        }
        return dir;
    }

    [Fact]
    public async Task One_impossible_time_stamp_does_not_drop_a_folder_from_the_storage_scan()
    {
        if (FolderWithBogusTime() is not { } dir) return;
        var tree = await StorageScan.RunAsync(dir, null, new StorageScanOptions { Method = StorageScanMethod.Walk });
        tree.Folder(StorageTree.Root).Size.Should().Be(1300);
        tree.Folder(StorageTree.Root).Files.Should().Be(4);
        tree.Find(Path.Combine(dir, "a.bin"))!.LastWriteUtc.Should().Be(DateTime.MinValue);
    }

    [Fact]
    public void One_impossible_time_stamp_does_not_end_the_cleanup()
    {
        if (FolderWithBogusTime() is not { } dir) return;
        var t = Target("edge-cache", dir);
        CleanupScanner.Measure(t, new PortableCleanupFs(), CancellationToken.None);
        t.SizeBytes.Should().Be(1300);
        var aged = Target("user-temp", dir, CleanupScanner.TempMinAge);
        CleanupScanner.Measure(aged, new PortableCleanupFs(), CancellationToken.None);
        aged.SizeBytes.Should().Be(0, "an unknown age counts as new");
        aged.RecentKept.Should().Be(4);
        CleanupScanner.Clean(t, new PortableCleanupFs(), null, CancellationToken.None).Freed.Should().Be(1300);
    }

    // ---------------------------------------------------------------- storage

    [Fact]
    public async Task A_folder_name_ending_in_a_dot_is_read_as_itself()
    {
        Write("backup/x.bin", 10);
        string dotted = Path.Combine(_root, "backup.");
        string literal = OperatingSystem.IsWindows() ? @"\\?\" + dotted : dotted;
        Directory.CreateDirectory(literal);
        File.WriteAllBytes(Path.Combine(literal, "y.bin"), new byte[300]);
        try
        {
            var tree = await StorageScan.RunAsync(_root, null, new StorageScanOptions { Method = StorageScanMethod.Walk });
            tree.Folder(StorageTree.Root).Size.Should().Be(310);
            tree.Children(StorageTree.Root).Select(c => (c.Name, c.Size)).Should().Equal(("backup.", 300L), ("backup", 10L));
        }
        finally { Directory.Delete(literal, recursive: true); }
    }

    [Fact]
    public void Removing_a_file_from_a_folder_already_removed_changes_no_total()
    {
        var b = new StorageTree.Builder(@"C:\");
        var now = DateTime.UtcNow;
        int data = b.SetContent(StorageTree.Root, [("Data", now)], [("keep.bin", 100, now)])[0];
        int inner = b.SetContent(data, [("Inner", now)], [("a.bin", 1000, now)])[0];
        b.SetContent(inner, [], [("b.bin", 50, now)]);
        var tree = b.Build();
        var file = tree.Find(@"C:\Data\Inner\b.bin")!;
        var folder = tree.Folder(inner);

        tree.MarkRemoved(tree.Folder(data));
        tree.MarkRemoved(file);
        tree.MarkRemoved(folder);

        var root = tree.Folder(StorageTree.Root);
        (root.Size, root.Files, root.Folders).Should().Be((100, 1, 0));
    }

    [Theory]
    [InlineData(@"C:\Data\backup.")]
    [InlineData(@"C:\Data\backup ")]
    [InlineData(@"C:\Data\old.\file.txt")]
    public void A_name_the_shell_would_read_as_its_neighbour_is_not_recycled(string path) =>
        StorageSafety.WhyNotRemovable(path, new ProtectedFolders([], [])).Should().Contain("dot or a space");

    [Fact]
    public void A_folder_that_holds_a_protected_one_is_protected()
    {
        string docs = Path.Combine(_root, "Data", "Documents");
        var folders = new ProtectedFolders([Path.Combine(_root, "Apps", "Program Files")], [docs]);
        StorageSafety.WhyNotRemovable(Path.Combine(_root, "Data"), folders).Should().Contain(docs);
        StorageSafety.WhyNotRemovable(Path.Combine(_root, "Apps"), folders).Should().NotBeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(_root, "Dat"), folders).Should().BeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(docs, "x"), folders).Should().BeNull();
    }

    // ---------------------------------------------------------------- updater

    /// <summary>Gives some bytes, then nothing, like a connection that died without closing.</summary>
    private sealed class StallingStream(int first) : MemoryStream(new byte[first])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int n = Read(buffer.Span);
            if (n == 0) await Task.Delay(Timeout.Infinite, ct);
            return n;
        }
    }

    [Fact]
    public async Task A_download_that_goes_silent_ends_instead_of_waiting_for_ever()
    {
        var copy = () => UpdateInstaller.CopyUpToAsync(new StallingStream(1000), Stream.Null, 5000, null, TimeSpan.FromMilliseconds(200), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));
        (await copy.Should().ThrowAsync<TimeoutException>()).Which.Message.Should().Contain("nothing arrived");

        using var cts = new CancellationTokenSource(100);
        var stopped = () => UpdateInstaller.CopyUpToAsync(new StallingStream(1000), Stream.Null, 5000, null, TimeSpan.FromMinutes(1), cts.Token);
        await stopped.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_download_is_copied_whole_and_refused_past_its_size()
    {
        var dst = new MemoryStream();
        (await UpdateInstaller.CopyUpToAsync(new MemoryStream(new byte[200_000]), dst, 200_000, null, TimeSpan.FromMinutes(1), CancellationToken.None)).Should().BeTrue();
        dst.Length.Should().Be(200_000);
        (await UpdateInstaller.CopyUpToAsync(new MemoryStream(new byte[200_001]), new MemoryStream(), 200_000, null, TimeSpan.FromMinutes(1), CancellationToken.None)).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(1618, false)]
    [InlineData(1602, false)]
    public void Only_a_running_or_finished_installer_lets_powerx_close(int code, bool accepted) =>
        UpdateInstaller.InstallerAccepted(code).Should().Be(accepted);

    // ---------------------------------------------------------------- elevated launches, setup files

    [Fact]
    public void A_bare_program_name_is_taken_from_system32()
    {
        string sys = Directory.CreateDirectory(Path.Combine(_root, "System32")).FullName;
        File.WriteAllText(Path.Combine(sys, "MsiExec.exe"), "");
        InstalledPrograms.ResolveSystemTool("MsiExec.exe", sys).Should().Be(Path.Combine(sys, "MsiExec.exe"));
        InstalledPrograms.ResolveSystemTool("MsiExec", sys).Should().Be(Path.Combine(sys, "MsiExec.exe"));
        InstalledPrograms.ResolveSystemTool("unins000.exe", sys).Should().Be("unins000.exe");
        InstalledPrograms.ResolveSystemTool(@"C:\App\MsiExec.exe", sys).Should().Be(@"C:\App\MsiExec.exe");
    }

    [Fact]
    public void A_setup_file_that_repeats_a_tweak_lists_it_once()
    {
#pragma warning disable CA1416   // JSON only, no Windows call
        var b = ConfigBundleService.FromJson("""{"Schema":"powerx.config/1","AppliedTweaks":["a.b","a.b","c.d"],"RemovedApps":["X","X"]}""");
#pragma warning restore CA1416
        b!.AppliedTweaks.Should().Equal("a.b", "c.d");
        b.RemovedApps.Should().Equal("X");
    }
}
