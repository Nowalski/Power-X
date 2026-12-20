using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;
using Xunit;
using Xunit.Abstractions;

namespace PowerX.Core.Tests;

/// <summary>The fast (MFT) scan against the folder walk on the real system drive. Runs only on
/// Windows as administrator on NTFS (GitHub's Windows runners are); elsewhere it returns at once.
/// The whole-drive walk takes minutes on a cold disk, so it runs only with POWERX_MFT_BENCH=1.</summary>
public sealed class MftScanWindowsTests(ITestOutputHelper output)
{
    private static bool CanRun =>
        OperatingSystem.IsWindows() && PrivilegeCheck.IsElevated()
        && new DriveInfo(SystemDrive).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);

    private static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory)!;

    private static readonly StorageScanOptions Walk = new() { Method = StorageScanMethod.Walk };

    private void Log(string line) => output.WriteLine("MFT-TIMING " + line);

    [Fact]
    public async Task The_fast_scan_reads_the_system_drive_and_its_folders_match_the_walk()
    {
        if (!CanRun) return;
        string drive = SystemDrive;
        var cold = await StorageScan.RunAsync(drive);
        Log($"first fast scan {cold.Elapsed.TotalSeconds:0.00} s: {MftScanStats()}");
        var mft = await StorageScan.RunAsync(drive);
        Log($"second fast scan {mft.Elapsed.TotalSeconds:0.00} s: {MftScanStats()}");
        mft.Method.Should().Be(StorageScanMethod.Mft, mft.FallbackReason);
        mft.Complete.Should().BeTrue();
        var m = mft.Folder(StorageTree.Root);
        var meta = mft.Folder(mft.MetadataFolder);
        var d = new DriveInfo(drive);
        long used = d.TotalSize - d.TotalFreeSpace;
        Log($"mft: {m.Files:N0} files, {m.Folders:N0} folders, {m.Size:N0} bytes, {m.Allocated:N0} on disk; metadata {meta.Size:N0}; drive used {used:N0}; memory {mft.ApproximateBytes / 1048576} MB");
        foreach (var c in mft.Children(mft.MetadataFolder)) Log($"  meta {c.Name,-24} {c.Size,18:N0}");
        // On disk the scan comes close to the drive's used space: above it by what hard links
        // count twice (WinSxS), below it by what no file holds.
        ((double)m.Allocated).Should().BeInRange(used * 0.6, used * 1.25);

        foreach (string folder in new[]
                 {
                     Path.Combine(Environment.SystemDirectory, "drivers"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
                 })
        {
            if (!Directory.Exists(folder)) continue;
            var walk = await StorageScan.RunAsync(folder, options: Walk);
            var a = walk.Folder(StorageTree.Root);
            var b = mft.Find(folder);
            b.Should().NotBeNull(folder);
            Log($"{folder}: walk {a.Size:N0} / {a.Allocated:N0} on disk / {a.Files:N0} files in {walk.Elapsed.TotalSeconds:0.00} s; mft {b!.Size:N0} / {b.Allocated:N0} / {b.Files:N0}");
            Mismatches(walk, mft, folder, 4);
            ((double)b.Size).Should().BeApproximately(a.Size, Math.Max(1_000_000, a.Size * 0.02), folder);
            ((double)b.Files).Should().BeApproximately(a.Files, Math.Max(20, a.Files * 0.02), folder);
        }
    }

    [Fact]
    public async Task Whole_drive_benchmark_against_the_walk()
    {
        if (!CanRun || Environment.GetEnvironmentVariable("POWERX_MFT_BENCH") != "1") return;
        string drive = SystemDrive;
        var walk = await StorageScan.RunAsync(drive, options: Walk);
        var mft = await StorageScan.RunAsync(drive);
        var walk2 = await StorageScan.RunAsync(drive, options: Walk);
        Log($"whole drive: walk cold {walk.Elapsed.TotalSeconds:0.00} s, walk warm {walk2.Elapsed.TotalSeconds:0.00} s, mft {mft.Elapsed.TotalSeconds:0.00} s ({MftScanStats()})");
        var m = mft.Folder(StorageTree.Root);
        var w = walk2.Folder(StorageTree.Root);
        long metaSize = mft.Folder(mft.MetadataFolder).Size;
        Log($"mft:  {m.Files:N0} files, {m.Folders:N0} folders, {m.Size - metaSize:N0} bytes outside metadata, {m.Allocated:N0} on disk");
        Log($"walk: {w.Files:N0} files, {w.Folders:N0} folders, {w.Size:N0} bytes, {w.Allocated:N0} on disk, denied {walk2.DeniedFolders}, links {walk2.SkippedLinks}/{mft.SkippedLinks}");
        var prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Log($"profile: walk {walk2.Find(prof)?.Size:N0} / {walk2.Find(prof)?.Files:N0}, mft {mft.Find(prof)?.Size:N0} / {mft.Find(prof)?.Files:N0}");
        foreach (var c in walk2.Children(StorageTree.Root).Where(c => c.IsDirectory).Take(10))
        {
            var o = mft.Find(walk2.PathOf(c));
            Log($"  {c.Name,-26} walk {c.Size,18:N0} {c.Files,10:N0}   mft {o?.Size ?? -1,18:N0} {o?.Files ?? -1,10:N0}");
        }
        Mismatches(walk2, mft, Environment.GetFolderPath(Environment.SpecialFolder.Windows), 6);
        ((double)(m.Size - metaSize)).Should().BeGreaterThan(w.Size * 0.97);
        mft.Elapsed.Should().BeLessThan(walk2.Elapsed);
    }

    private static string MftScanStats() => MftScan.LastStats ?? "(no stats)";

    /// <summary>Print the files whose size differs most between the two scans, with their MFT record.</summary>
    private void Mismatches(StorageTree walk, StorageTree mft, string folder, int max)
    {
        int? wd = walk.FindFolder(folder);
        if (wd is null) return;
        var diffs = new List<(long Diff, string Path, StorageItem W, StorageItem? M)>();
        var stack = new Stack<int>();
        stack.Push(wd.Value);
        while (stack.Count > 0)
        {
            int dir = stack.Pop();
            foreach (var c in walk.Children(dir))
            {
                if (c.IsDirectory) { stack.Push(c.Index); continue; }
                string path = walk.PathOf(c);
                var o = mft.Find(path);
                if (o is not null && o.Size == c.Size) continue;
                diffs.Add((Math.Abs(c.Size - (o?.Size ?? 0)), path, c, o));
            }
        }
        Log($"{diffs.Count:N0} files differ under {folder}");
        foreach (var (_, path, c, o) in diffs.OrderByDescending(d => d.Diff).Take(max))
        {
            string rec;
            try { rec = MftScan.DescribeRecord(SystemDrive, MftScan.FileRecordOf(path)); } catch (Exception ex) { rec = ex.Message; }
            string attrs;
            try { attrs = File.GetAttributes(path).ToString(); } catch (Exception ex) { attrs = ex.Message; }
            Log($"MISMATCH {path}: walk {c.Size:N0} alloc {c.Allocated:N0}; mft {o?.Size ?? -1:N0} alloc {o?.Allocated ?? -1:N0}; attrs {attrs}; {rec}");
        }
    }

    [Fact]
    public async Task Auto_keeps_the_walk_for_a_folder_and_says_why()
    {
        string dir = Directory.CreateTempSubdirectory("powerx-mft-").FullName;
        try
        {
            var tree = await StorageScan.RunAsync(dir);
            tree.Method.Should().Be(StorageScanMethod.Walk);
            tree.FallbackReason.Should().NotBeNullOrEmpty();
            var forced = await StorageScan.RunAsync(dir, options: Walk);
            forced.FallbackReason.Should().BeNull();
        }
        finally { Directory.Delete(dir, true); }
    }
}
