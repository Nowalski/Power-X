using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The Storage explorer's one-pass scan, its in-memory tree and the duplicate finder,
/// against a real folder tree built in the temp folder.</summary>
public sealed class StorageScanTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("powerx-storage-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Make(string relative, int bytes, DateTime? modifiedUtc = null, byte fill = 0x5A)
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        Array.Fill(data, fill);
        File.WriteAllBytes(path, data);
        if (modifiedUtc is { } m) File.SetLastWriteTimeUtc(path, m);
        return path;
    }

    private void Standard()
    {
        Make("videos/a.mp4", 300_000);
        Make("videos/b.mkv", 200_000);
        Make("videos/clips/c.mp4", 50_000);
        Make("docs/report.pdf", 40_000);
        Make("docs/notes.txt", 1_000);
        Make("setup.msi", 120_000);
        Make("big.bin", 500_000);
        Directory.CreateDirectory(Path.Combine(_root, "empty"));
    }

    private Task<StorageTree> Scan(CancellationToken ct = default) =>
        StorageScan.RunAsync(_root, null, new StorageScanOptions { MaxParallelism = 4, ClusterSize = 4096 }, ct);

    [Fact]
    public async Task Scan_totals_every_file_once_and_sizes_each_folder_recursively()
    {
        Standard();
        var tree = await Scan();

        tree.Complete.Should().BeTrue();
        var root = tree.Folder(StorageTree.Root);
        root.Size.Should().Be(300_000 + 200_000 + 50_000 + 40_000 + 1_000 + 120_000 + 500_000);
        root.Files.Should().Be(7);
        root.Folders.Should().Be(4);   // videos, videos/clips, docs, empty
        tree.FileCount.Should().Be(7);

        var children = tree.Children(StorageTree.Root);
        children.Select(c => c.Name).Should().Equal("videos", "big.bin", "setup.msi", "docs", "empty");
        children[0].Size.Should().Be(550_000);
        children[0].Files.Should().Be(3);
        children[0].IsDirectory.Should().BeTrue();
        children[4].Size.Should().Be(0);
    }

    [Fact]
    public async Task Size_on_disk_rounds_each_file_up_to_whole_clusters()
    {
        Make("one.txt", 1);
        Make("exact.bin", 8192);
        Make("zero.bin", 0);
        var tree = await Scan();
        tree.Folder(StorageTree.Root).Allocated.Should().Be(4096 + 8192);
        tree.Folder(StorageTree.Root).Size.Should().Be(8193);
    }

    [Fact]
    public async Task Drill_down_paths_and_find_folder_round_trip()
    {
        Standard();
        var tree = await Scan();
        var videos = tree.Children(StorageTree.Root).First(c => c.Name == "videos");
        var clips = tree.Children(videos.Index).First(c => c.IsDirectory);
        clips.Name.Should().Be("clips");

        tree.PathOf(clips.Index).Should().Be(Path.Combine(_root, "videos", "clips"));
        tree.Parent(clips.Index).Should().Be(videos.Index);
        tree.Ancestry(clips.Index).Should().Equal(StorageTree.Root, videos.Index, clips.Index);
        tree.FindFolder(Path.Combine(_root, "videos", "clips")).Should().Be(clips.Index);
        tree.FindFolder(Path.Combine(_root, "VIDEOS") + Path.DirectorySeparatorChar).Should().Be(videos.Index);
        tree.FindFolder(_root).Should().Be(StorageTree.Root);
        tree.FindFolder(Path.Combine(_root, "nope")).Should().BeNull();
        tree.FindFolder(_root + "x").Should().BeNull();

        var file = tree.Children(clips.Index).Single();
        tree.PathOf(file).Should().Be(Path.Combine(_root, "videos", "clips", "c.mp4"));
    }

    [Fact]
    public async Task Sorting_by_name_files_and_modified()
    {
        Make("b/x1", 10, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Make("b/x2", 10);
        Make("a/y", 1000, new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Make("c.txt", 5, new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        var tree = await Scan();
        tree.Children(StorageTree.Root, StorageSort.Name).Select(c => c.Name).Should().Equal("a", "b", "c.txt");
        tree.Children(StorageTree.Root, StorageSort.Files).First().Name.Should().Be("b");
        tree.Children(StorageTree.Root, StorageSort.Size).First().Name.Should().Be("a");
        var c = tree.Children(StorageTree.Root).Single(i => i.Name == "c.txt");
        c.LastWriteUtc.Should().Be(new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Largest_files_come_from_anywhere_below_the_folder_largest_first()
    {
        Standard();
        var tree = await Scan();
        tree.LargestFiles(StorageTree.Root, 3).Select(f => f.Name).Should().Equal("big.bin", "a.mp4", "b.mkv");
        var videos = tree.Children(StorageTree.Root).First(c => c.Name == "videos").Index;
        tree.LargestFiles(videos, 10).Select(f => f.Name).Should().Equal("a.mp4", "b.mkv", "c.mp4");
    }

    [Fact]
    public async Task Categories_group_files_by_extension()
    {
        Standard();
        var tree = await Scan();
        var cats = tree.Categories(StorageTree.Root).ToDictionary(c => c.Category);
        cats[FileCategory.Videos].Bytes.Should().Be(550_000);
        cats[FileCategory.Videos].Files.Should().Be(3);
        cats[FileCategory.Documents].Bytes.Should().Be(41_000);
        cats[FileCategory.Installers].Bytes.Should().Be(120_000);
        cats[FileCategory.Other].Bytes.Should().Be(500_000);
        tree.Categories(StorageTree.Root)[0].Category.Should().Be(FileCategory.Videos);
        tree.LargestOfCategory(StorageTree.Root, FileCategory.Videos, 2).Select(f => f.Name).Should().Equal("a.mp4", "b.mkv");
    }

    [Theory]
    [InlineData("movie.MP4", FileCategory.Videos)]
    [InlineData(@"C:\x\photo.heic", FileCategory.Pictures)]
    [InlineData("song.flac", FileCategory.Music)]
    [InlineData("a.tar.gz", FileCategory.Archives)]
    [InlineData("Win11.iso", FileCategory.Archives)]
    [InlineData("setup.msix", FileCategory.Installers)]
    [InlineData("app.pdb", FileCategory.Code)]
    [InlineData("kernel32.dll", FileCategory.System)]
    [InlineData(".gitignore", FileCategory.Other)]
    [InlineData("README", FileCategory.Other)]
    [InlineData("trailing.", FileCategory.Other)]
    public void Category_by_extension(string name, FileCategory expected) =>
        FileCategories.Of(name).Should().Be(expected);

    [Fact]
    public async Task Old_files_are_those_not_modified_for_n_days_and_big_enough()
    {
        var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        Make("old-big.bin", 50_000, now.AddDays(-400));
        Make("old-small.bin", 10, now.AddDays(-400));
        Make("sub/old-mid.bin", 20_000, now.AddDays(-200));
        Make("new.bin", 90_000, now.AddDays(-5));
        var tree = await Scan();
        tree.OldFiles(StorageTree.Root, days: 180, minBytes: 1000, nowUtc: now).Select(f => f.Name)
            .Should().Equal("old-big.bin", "old-mid.bin");
        tree.OldFiles(StorageTree.Root, days: 365, minBytes: 0, nowUtc: now).Select(f => f.Name)
            .Should().Equal("old-big.bin", "old-small.bin");
    }

    [Fact]
    public async Task Symbolic_links_are_not_followed_or_counted()
    {
        Make("real/data.bin", 100_000);
        Make("real/file.bin", 7_000);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_root, "loop"), _root);
            Directory.CreateSymbolicLink(Path.Combine(_root, "link-to-real"), Path.Combine(_root, "real"));
            File.CreateSymbolicLink(Path.Combine(_root, "file-link.bin"), Path.Combine(_root, "real", "data.bin"));
        }
        catch (Exception) { return; }   // no symlink support here (e.g. Windows without developer mode)

        var tree = await Scan();
        tree.Folder(StorageTree.Root).Size.Should().Be(107_000);
        var names = tree.Children(StorageTree.Root).Select(c => c.Name).ToList();
        names.Should().NotContain(["loop", "link-to-real"]);
        // Windows lists a file symlink as a 0-byte file (kept, as a hydrated OneDrive file is also a reparse point).
        if (OperatingSystem.IsWindows()) names.Should().BeEquivalentTo(["real", "file-link.bin"]);
        else names.Should().Equal("real");
        tree.SkippedLinks.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task An_unreadable_folder_is_marked_and_the_rest_is_still_measured()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;   // root reads everything
        Make("locked/secret.bin", 5_000);
        Make("open.bin", 3_000);
        var locked = Path.Combine(_root, "locked");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            var tree = await Scan();
            tree.Folder(StorageTree.Root).Size.Should().Be(3_000);
            tree.DeniedFolders.Should().Be(1);
            tree.Children(StorageTree.Root).Single(c => c.Name == "locked").Denied.Should().BeTrue();
        }
        finally { File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public async Task Stopping_returns_a_partial_tree_without_throwing()
    {
        for (int d = 0; d < 40; d++)
            for (int f = 0; f < 20; f++) Make($"d{d}/s/f{f}.bin", 10);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var tree = await Scan(cts.Token);
        tree.Complete.Should().BeFalse();
        tree.FileCount.Should().BeLessThan(800);
    }

    [Fact]
    public async Task Progress_reports_files_and_bytes()
    {
        Standard();
        var reports = new List<StorageScanProgress>();
        var tree = await StorageScan.RunAsync(_root, new SyncProgress<StorageScanProgress>(reports.Add));
        reports.Should().NotBeEmpty();
        reports[^1].Files.Should().Be(7);
        reports[^1].Bytes.Should().Be(tree.Folder(StorageTree.Root).Size);
    }

    [Fact]
    public async Task A_missing_root_gives_an_empty_denied_tree()
    {
        var tree = await StorageScan.RunAsync(Path.Combine(_root, "not-there"));
        tree.FileCount.Should().Be(0);
        tree.DeniedFolders.Should().Be(1);
    }

    [Fact]
    public async Task Mark_removed_takes_the_item_out_and_lowers_every_total_above_it()
    {
        Standard();
        var tree = await Scan();
        long before = tree.Folder(StorageTree.Root).Size;
        var videos = tree.Children(StorageTree.Root).First(c => c.Name == "videos");
        var clips = tree.Children(videos.Index).First(c => c.IsDirectory);
        tree.MarkRemoved(clips);
        tree.Folder(videos.Index).Size.Should().Be(500_000);
        tree.Folder(StorageTree.Root).Size.Should().Be(before - 50_000);
        tree.Folder(StorageTree.Root).Files.Should().Be(6);
        tree.Children(videos.Index).Should().NotContain(c => c.Name == "clips");
        tree.LargestFiles(StorageTree.Root, 100).Should().NotContain(f => f.Name == "c.mp4");

        var big = tree.Children(StorageTree.Root).First(c => c.Name == "big.bin");
        tree.MarkRemoved(big);
        tree.MarkRemoved(big);   // twice changes nothing
        tree.Folder(StorageTree.Root).Size.Should().Be(before - 550_000);
    }

    [Fact]
    public void Builder_makes_the_same_tree_shape_for_demo_data()
    {
        var b = new StorageTree.Builder(@"C:\");
        var now = DateTime.UtcNow;
        var ids = b.SetContent(StorageTree.Root, [("Users", now), ("Windows", now)], [("pagefile.sys", 8_000_000_000, now)]);
        b.SetContent(ids[0], [], [("movie.mkv", 4_000_000_000, now)]);
        var tree = b.Build();
        tree.Folder(StorageTree.Root).Size.Should().Be(12_000_000_000);
        tree.Children(StorageTree.Root)[0].Name.Should().Be("pagefile.sys");
        tree.PathOf(ids[0]).Should().Be(@"C:\Users");
    }

    [Fact]
    public async Task Progress_carries_live_top_level_totals_that_end_at_the_final_figures()
    {
        Standard();
        var reports = new List<StorageScanProgress>();
        var tree = await StorageScan.RunAsync(_root, new SyncProgress<StorageScanProgress>(reports.Add),
            new StorageScanOptions { MaxParallelism = 4, ClusterSize = 4096 });
        var live = reports[^1].Live;
        live.Should().NotBeNull();
        live!.FolderTotal.Should().Be(3);
        live.Folders.Select(f => f.Name).Should().Equal("videos", "docs", "empty");
        live.Folders[0].Bytes.Should().Be(550_000);
        live.Folders[0].Files.Should().Be(3);
        live.RootFileBytes.Should().Be(620_000);
        live.RootFiles.Should().Be(2);
        (live.Folders.Sum(f => f.Bytes) + live.RootFileBytes).Should().Be(tree.Folder(StorageTree.Root).Size);
    }

    [Fact]
    public void Live_totals_add_each_folder_to_its_top_level_folder_and_leave_online_only_files_out()
    {
        var b = new StorageTree.Builder(@"C:");
        var now = DateTime.UtcNow;
        var top = b.SetContent(StorageTree.Root, [("A", now), ("B", now)], [("root.bin", 10, now)]);
        var a = b.SetContent(top[0], [("deep", now)], [("a.bin", 100, now)]);
        var tree0 = b.Build();
        // Before B and A\deep are listed: what is known so far.
        var snap = tree0.SnapshotLive()!;
        snap.Folders.Select(f => (f.Name, f.Bytes)).Should().Equal(("A", 100L), ("B", 0L));
        snap.RootFileBytes.Should().Be(10);

        var b2 = new StorageTree.Builder(@"C:");
        var t2 = b2.SetContent(StorageTree.Root, [("A", now), ("B", now)], []);
        var deep = b2.SetContent(t2[0], [("deep", now)], [("a.bin", 100, now)]);
        b2.SetContent(deep[0], [], [("d.bin", 1_000, now)]);
        b2.SetContent(t2[1], [], [("b.bin", 500, now)]);
        var snap2 = b2.Build().SnapshotLive()!;
        snap2.Folders.Select(f => (f.Name, f.Bytes, f.Files)).Should().Equal(("A", 1_100L, 2L), ("B", 500L, 1L));
    }

    [Fact]
    public async Task Children_of_a_category_size_each_folder_by_that_type_only()
    {
        Standard();
        var tree = await Scan();
        var videos = tree.ChildrenOfCategory(StorageTree.Root, FileCategory.Videos);
        videos.Should().ContainSingle();
        videos[0].Name.Should().Be("videos");
        videos[0].Size.Should().Be(550_000);
        videos[0].Files.Should().Be(3);
        videos[0].IsDirectory.Should().BeTrue();

        var installers = tree.ChildrenOfCategory(StorageTree.Root, FileCategory.Installers);
        installers.Select(i => i.Name).Should().Equal("setup.msi");
        tree.ChildrenOfCategory(StorageTree.Root, FileCategory.Music).Should().BeEmpty();
    }

    [Fact]
    public async Task Find_files_filters_by_category_minimum_size_and_name()
    {
        Standard();
        var tree = await Scan();
        tree.FindFiles(StorageTree.Root, 100).Select(f => f.Name).Should().Equal(tree.LargestFiles(StorageTree.Root, 100).Select(f => f.Name));
        tree.FindFiles(StorageTree.Root, 100, FileCategory.Videos, minBytes: 100_000).Select(f => f.Name).Should().Equal("a.mp4", "b.mkv");
        tree.FindFiles(StorageTree.Root, 100, nameContains: " MP4 ").Select(f => f.Name).Should().Equal("a.mp4", "c.mp4");
        tree.FindFiles(StorageTree.Root, 100, nameContains: "nothing-like-this").Should().BeEmpty();
        tree.FindFiles(StorageTree.Root, 1, minBytes: 1).Select(f => f.Name).Should().Equal("big.bin");
    }

    [Fact]
    public void Trees_built_by_hand_say_they_were_walked()
    {
        var tree = new StorageTree.Builder(@"C:").Build();
        tree.Method.Should().Be(StorageScanMethod.Walk);
        tree.FallbackReason.Should().BeNull();
    }

    // ---- duplicates ---------------------------------------------------------------------------

    [Fact]
    public async Task Duplicates_are_confirmed_by_content_not_just_size()
    {
        const int MB = 1024 * 1024;
        var a1 = Make("dup/a1.bin", 2 * MB, fill: 1);
        var a2 = Make("other/a2.bin", 2 * MB, fill: 1);
        var a3 = Make("a3.bin", 2 * MB, fill: 1);
        Make("same-size-different.bin", 2 * MB, fill: 2);
        // Same size, same first and last 64 KB, different middle: only the full hash tells.
        var mid = Make("mid.bin", 2 * MB, fill: 1);
        using (var fs = File.OpenWrite(mid)) { fs.Seek(MB, SeekOrigin.Begin); fs.WriteByte(9); }
        Make("small1.bin", 1000, fill: 3);
        Make("small2.bin", 1000, fill: 3);

        var tree = await Scan();
        var candidates = tree.DuplicateCandidates(StorageTree.Root);
        candidates.Should().HaveCount(5).And.NotContain(c => c.Path.EndsWith("small1.bin"));

        var result = await DuplicateFinder.FindAsync(candidates);
        result.Complete.Should().BeTrue();
        result.Groups.Should().ContainSingle();
        result.Groups[0].Paths.Should().BeEquivalentTo([a1, a2, a3]);
        result.Groups[0].Reclaimable.Should().Be(4L * MB);
        result.Reclaimable.Should().Be(4L * MB);
    }

    [Fact]
    public async Task Small_files_count_when_the_minimum_is_lowered()
    {
        Make("x/one.txt", 1000, fill: 3);
        Make("y/two.txt", 1000, fill: 3);
        Make("y/three.txt", 1000, fill: 4);
        var tree = await Scan();
        var result = await DuplicateFinder.FindAsync(tree.DuplicateCandidates(StorageTree.Root, minBytes: 1));
        result.Groups.Should().ContainSingle().Which.Paths.Should().HaveCount(2);
    }

    [Fact]
    public async Task Files_that_grew_after_the_scan_cannot_match_on_edges_alone()
    {
        Make("a.bin", 1000);
        Make("b.bin", 1000);
        var candidates = (await Scan()).DuplicateCandidates(StorageTree.Root, minBytes: 1);
        candidates.Should().HaveCount(2);

        Make("a.bin", 200_000);
        string b = Make("b.bin", 200_000);
        using (var file = File.OpenWrite(b))
        {
            file.Position = 100_000;
            file.WriteByte(0);
        }

        var result = await DuplicateFinder.FindAsync(candidates);
        result.Groups.Should().BeEmpty();
        result.Unreadable.Should().Be(2);
        result.BytesRead.Should().Be(0);
    }

    [Fact]
    public async Task Files_truncated_between_passes_do_not_claim_the_old_size_as_reclaimable()
    {
        string a = Make("a.bin", 200_000);
        string b = Make("b.bin", 200_000);
        var progress = new SyncProgress<DuplicateProgress>(_ =>
        {
            File.WriteAllBytes(a, Array.Empty<byte>());
            File.WriteAllBytes(b, Array.Empty<byte>());
        });
        var result = await DuplicateFinder.FindAsync([new(a, 200_000), new(b, 200_000)], progress);
        result.Groups.Should().BeEmpty();
        result.Unreadable.Should().Be(2);
        result.Reclaimable.Should().Be(0);
    }

    [Fact]
    public async Task Cancelled_duplicate_search_is_incomplete_even_without_matching_sizes()
    {
        var result = await DuplicateFinder.FindAsync([], ct: new CancellationToken(canceled: true));
        result.Complete.Should().BeFalse();
    }

    [Fact]
    public async Task Duplicate_search_can_be_stopped()
    {
        var c = Enumerable.Range(0, 4).Select(i => new DuplicateCandidate(Make($"d{i}.bin", 200_000, fill: 7), 200_000)).ToList();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await DuplicateFinder.FindAsync(c, ct: cts.Token);
        result.Complete.Should().BeFalse();
        result.Groups.Should().BeEmpty();
    }

    [Fact]
    public async Task A_vanished_candidate_is_counted_as_unreadable_not_thrown()
    {
        var a = Make("a.bin", 200_000, fill: 7);
        var b = Make("b.bin", 200_000, fill: 7);
        var result = await DuplicateFinder.FindAsync([new(a, 200_000), new(b, 200_000), new(Path.Combine(_root, "gone.bin"), 200_000)]);
        result.Unreadable.Should().Be(1);
        result.Groups.Should().ContainSingle().Which.Paths.Should().HaveCount(2);
    }

    [Fact]
    public void Cli_json_lists_children_types_and_duplicates_as_valid_json()
    {
        var b = new StorageTree.Builder(@"C:\Data");
        var when = new DateTime(2025, 1, 2, 3, 4, 0, DateTimeKind.Utc);
        var ids = b.SetContent(StorageTree.Root, [("Movies \"2024\"", when)], [("a.zip", 1000, when)]);
        b.SetContent(ids[0], [], [("film.mkv", 3000, when)]);
        var tree = b.Build();

        using var children = System.Text.Json.JsonDocument.Parse(PowerX.Cli.CliJson.StorageChildren(tree, StorageTree.Root, tree.Children(StorageTree.Root)));
        var items = children.RootElement.GetProperty("items");
        items[0].GetProperty("name").GetString().Should().Be("Movies \"2024\"");
        items[0].GetProperty("path").GetString().Should().Be(@"C:\Data\Movies ""2024""");
        items[0].GetProperty("percent").GetDouble().Should().Be(75);
        items[1].GetProperty("type").GetString().Should().Be("archives");
        children.RootElement.GetProperty("sizeBytes").GetInt64().Should().Be(4000);

        using var types = System.Text.Json.JsonDocument.Parse(PowerX.Cli.CliJson.StorageTypes(tree, tree.Categories(StorageTree.Root)));
        types.RootElement.GetProperty("types")[0].GetProperty("type").GetString().Should().Be("videos");

        var dup = new DuplicateResult([new DuplicateGroup(3000, [@"C:\a", @"C:\b"])], true, 0, 6000);
        using var dups = System.Text.Json.JsonDocument.Parse(PowerX.Cli.CliJson.StorageDuplicates(tree, dup, 10));
        dups.RootElement.GetProperty("reclaimableBytes").GetInt64().Should().Be(3000);
    }

    // ---- treemap -------------------------------------------------------------------------------

    [Fact]
    public void Treemap_areas_are_proportional_and_fill_the_bounds_without_overlap()
    {
        double[] values = [500, 250, 120, 80, 30, 15, 5, 0];
        var rects = TreemapLayout.Squarify(values, 10, 20, 400, 200);
        rects.Should().HaveCount(values.Length);
        double total = values.Sum();
        for (int i = 0; i < values.Length; i++)
        {
            rects[i].Area.Should().BeApproximately(400 * 200 * values[i] / total, 0.001);
            if (values[i] == 0) continue;
            rects[i].X.Should().BeGreaterThanOrEqualTo(10 - 1e-9);
            rects[i].Y.Should().BeGreaterThanOrEqualTo(20 - 1e-9);
            (rects[i].X + rects[i].Width).Should().BeLessThanOrEqualTo(410 + 1e-6);
            (rects[i].Y + rects[i].Height).Should().BeLessThanOrEqualTo(220 + 1e-6);
            for (int j = 0; j < i; j++)
            {
                double ox = Math.Min(rects[i].X + rects[i].Width, rects[j].X + rects[j].Width) - Math.Max(rects[i].X, rects[j].X);
                double oy = Math.Min(rects[i].Y + rects[i].Height, rects[j].Y + rects[j].Height) - Math.Max(rects[i].Y, rects[j].Y);
                (ox > 1e-6 && oy > 1e-6).Should().BeFalse($"rectangles {i} and {j} overlap");
            }
        }
        // Squarified: no sliver for the big ones.
        var big = rects[0];
        (Math.Max(big.Width, big.Height) / Math.Min(big.Width, big.Height)).Should().BeLessThan(3);
    }

    [Fact]
    public void Treemap_with_nothing_to_show_gives_empty_rectangles()
    {
        TreemapLayout.Squarify([], 0, 0, 100, 100).Should().BeEmpty();
        TreemapLayout.Squarify([0, 0], 0, 0, 100, 100).Should().OnlyContain(r => r.Area == 0);
        TreemapLayout.Squarify([5], 0, 0, 0, 100).Should().OnlyContain(r => r.Area == 0);
        TreemapLayout.Squarify([7], 0, 0, 30, 20).Single().Should().Be(new TreemapRect(0, 0, 30, 20));
    }

    // ---- safety -------------------------------------------------------------------------------

    [Fact]
    public void Protected_folders_cannot_be_sent_to_the_recycle_bin()
    {
        string win = Path.Combine(_root, "Windows"), pf = Path.Combine(_root, "Program Files");
        string users = Path.Combine(_root, "Users"), me = Path.Combine(users, "me"), docs = Path.Combine(me, "Documents");
        var folders = new ProtectedFolders([win, pf], [users, me, docs]);

        StorageSafety.WhyNotRemovable(win, folders).Should().NotBeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(win, "System32", "drivers"), folders).Should().NotBeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(pf, "App") + Path.DirectorySeparatorChar, folders).Should().NotBeNull();
        StorageSafety.WhyNotRemovable(me, folders).Should().NotBeNull();
        StorageSafety.WhyNotRemovable(docs + Path.DirectorySeparatorChar, folders).Should().NotBeNull();
        StorageSafety.WhyNotRemovable(Path.GetPathRoot(_root)!, folders).Should().Contain("root");

        StorageSafety.WhyNotRemovable(Path.Combine(docs, "old.iso"), folders).Should().BeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(me, "Videos", "x"), folders).Should().BeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(_root, "WindowsOld"), folders).Should().BeNull();   // a prefix is not a parent
        StorageSafety.WhyNotRemovable("", folders).Should().NotBeNull();
    }

    [Fact]
    public void Other_profiles_in_the_users_folder_are_protected_but_their_contents_are_not()
    {
        string users = Path.Combine(_root, "Users");
        var folders = new ProtectedFolders([], [users], [users]);
        StorageSafety.WhyNotRemovable(Path.Combine(users, "alice"), folders).Should().Contain("profile");
        StorageSafety.WhyNotRemovable(Path.Combine(users, "Public") + Path.DirectorySeparatorChar, folders).Should().NotBeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(users, "alice", "Downloads", "big.iso"), folders).Should().BeNull();
        StorageSafety.WhyNotRemovable(Path.Combine(_root, "UsersBackup"), folders).Should().BeNull();
    }

    [Fact]
    public void The_live_protected_list_includes_the_profile_and_never_permits_it()
    {
        var current = ProtectedFolders.Current();
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(profile)) return;
        StorageSafety.WhyNotRemovable(profile, current).Should().NotBeNull();
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
