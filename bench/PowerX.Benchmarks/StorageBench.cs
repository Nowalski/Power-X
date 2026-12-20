using System.Diagnostics;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;

/// <summary>
/// `dotnet run -c Release --project bench/PowerX.Benchmarks -- --storage [folder]`: the Storage
/// explorer's one-pass scan against the old per-level FolderSizer. Without a folder it generates
/// a tree in the temp folder (40,000 files in 4,000 folders, four levels deep) and deletes it after.
/// Prints cold-ish timings (second run of each, so both see a warm cache), a three-level drill-down
/// (FolderSizer rescans each level, the tree answers from memory) and the tree's memory per file.
/// </summary>
internal static class StorageBench
{
    public static void Run(string? folder)
    {
        bool generated = folder is null;
        folder ??= Generate(Environment.GetEnvironmentVariable("POWERX_BENCH_SCALE") is { } sc && int.TryParse(sc, out int k) ? k : 1);
        try
        {
            // Warm the file system cache for both.
            StorageScan.RunAsync(folder).GetAwaiter().GetResult();
            FolderSizer.ScanAsync(folder).GetAwaiter().GetResult();

            var sw = Stopwatch.StartNew();
            var level = FolderSizer.ScanAsync(folder).GetAwaiter().GetResult();
            var oldOne = sw.Elapsed;
            // Drill into the largest child three times, rescanning each level as the old page did.
            string cur = folder;
            for (int i = 0; i < 3 && level.FirstOrDefault(e => e.IsDirectory) is { } next; i++)
            {
                cur = next.Path;
                level = FolderSizer.ScanAsync(cur).GetAwaiter().GetResult();
            }
            var oldDrill = sw.Elapsed;
            // ...and back Up to the root, rescanning each parent again.
            for (int i = 0; i < 3 && Path.GetDirectoryName(cur) is { } parent; i++)
            {
                cur = parent;
                FolderSizer.ScanAsync(cur).GetAwaiter().GetResult();
            }
            var oldUp = sw.Elapsed;

            for (int p = 1; p <= 16; p *= 2)
            {
                var t0 = Stopwatch.StartNew();
                StorageScan.RunAsync(folder, null, new StorageScanOptions { MaxParallelism = p }).GetAwaiter().GetResult();
                Console.WriteLine($"  StorageScan with {p,2} workers: {t0.Elapsed.TotalMilliseconds,6:N0} ms");
            }
            long before = GC.GetTotalAllocatedBytes(true);
            sw.Restart();
            var tree = StorageScan.RunAsync(folder).GetAwaiter().GetResult();
            var newScan = sw.Elapsed;
            int dir = StorageTree.Root;
            for (int i = 0; i < 3 && tree.Children(dir).FirstOrDefault(c => c.IsDirectory) is { } next; i++) dir = next.Index;
            for (int i = 0; i < 3 && tree.Parent(dir) >= 0; i++) { dir = tree.Parent(dir); tree.Children(dir); }
            tree.LargestFiles(StorageTree.Root, 100);
            tree.Categories(StorageTree.Root);
            var newAll = sw.Elapsed;
            long after = GC.GetTotalAllocatedBytes(true);
            GC.KeepAlive(tree);

            Console.WriteLine($"Folder: {folder}");
            Console.WriteLine($"Files {tree.FileCount:N0}, folders {tree.FolderCount:N0}, {tree.Folder(StorageTree.Root).Size / 1048576.0:N1} MB");
            Console.WriteLine($"FolderSizer, one level:                 {oldOne.TotalMilliseconds,8:N0} ms");
            Console.WriteLine($"FolderSizer, root + 3 drill-downs:      {oldDrill.TotalMilliseconds,8:N0} ms");
            Console.WriteLine($"FolderSizer, ... and 3 x Up again:      {oldUp.TotalMilliseconds,8:N0} ms");
            Console.WriteLine($"StorageScan, whole tree:                {newScan.TotalMilliseconds,8:N0} ms");
            Console.WriteLine($"StorageScan + 3 down, 3 up, top files, types:    {newAll.TotalMilliseconds,8:N0} ms");
            Console.WriteLine($"Tree: {tree.ApproximateBytes / 1048576.0:N1} MB held ({(double)tree.ApproximateBytes / Math.Max(1, tree.FileCount):N0} bytes per file); " +
                              $"{(after - before) / 1048576.0:N1} MB allocated in all by the scan and the queries");
        }
        finally
        {
            if (generated) try { Directory.Delete(folder, true); } catch { }
        }
    }

    private static string Generate(int scale)
    {
        string root = Directory.CreateTempSubdirectory("powerx-storage-bench-").FullName;
        var rnd = new Random(42);
        var buf = new byte[64 * 1024];
        int files = 0;
        for (int a = 0; a < 10; a++)
        for (int b = 0; b < 10; b++)
        for (int c = 0; c < 40 * scale; c++)
        {
            string dir = Path.Combine(root, $"level1-{a}", $"level2-{b}", $"leaf-folder-{c}");
            Directory.CreateDirectory(dir);
            for (int f = 0; f < 10; f++)
            {
                using var fs = File.Create(Path.Combine(dir, $"file-{files++:D6}.dat"));
                fs.Write(buf, 0, rnd.Next(0, 8) * 1024);
            }
        }
        return root;
    }
}
