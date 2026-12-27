using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class RebootCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--json"]);
        if (Cli.Check(a, "powerx reboot [--json]") is { } bad) return bad;
        var status = PendingReboot.Check();
        if (a.Has("--json")) return Cli.Json(CliJson.Reboot(status));
        if (!status.Pending)
        {
            AnsiConsole.MarkupLine("[green]No restart is pending.[/]");
            return 0;
        }
        AnsiConsole.MarkupLine("[yellow]A restart is pending:[/]");
        foreach (var r in status.Reasons)
            AnsiConsole.MarkupLine($"  [grey]-[/] {Markup.Escape(r)}");
        return 0;
    }
}

internal static class ReliabilityCommand
{
    public static int Run(string[] args)
    {
        // "--days abc" or a missing value used to report 30 days without saying so.
        var a = CliArgs.Parse(args, options: ["--days"]);
        int days = a.Int("--days", 30, 1, 365);
        if (Cli.Check(a, "powerx reliability [--days N]") is { } bad) return bad;
        var summary = ReliabilityHistory.Collect(days);
        // Plain text, not markup: the report is meant to be copied into a support chat as it is.
        Console.WriteLine(ReliabilityHistory.FormatReport(summary));
        return 0;
    }
}

internal static class BatteryCommand
{
    public static int Run(string[] args)
    {
        if (Cli.Check(CliArgs.Parse(args), "powerx battery") is { } bad) return bad;
        var info = BatteryHealth.ReadAsync().GetAwaiter().GetResult();
        if (!info.HasBattery)
        {
            AnsiConsole.MarkupLine("[grey]No battery on this machine.[/]");
            return 0;
        }

        AnsiConsole.MarkupLine($"[teal]Charge[/]      {info.ChargePercent}%  "
            + (info.OnAcPower ? (info.Charging ? "(charging)" : "(plugged in)") : "(on battery)"));
        if (info.EstimatedRuntime is { } rt)
            AnsiConsole.MarkupLine($"[teal]Estimated[/]  {(int)rt.TotalHours}h {rt.Minutes}m left");
        if (info.DesignCapacityMwh > 0)
        {
            AnsiConsole.MarkupLine($"[teal]Capacity[/]   {info.FullChargeCapacityMwh:N0} mWh of {info.DesignCapacityMwh:N0} mWh design");
            AnsiConsole.MarkupLine($"[teal]Wear[/]       {info.WearPercent}%  ([grey]{info.Health}[/])");
        }
        if (info.CycleCount > 0)
            AnsiConsole.MarkupLine($"[teal]Cycles[/]     {info.CycleCount}");
        if (info.Error is not null)
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(info.Error)}[/]");
        return 0;
    }
}

internal static class TempsCommand
{
    public static int Run(string[] args)
    {
        if (Cli.Check(CliArgs.Parse(args), "powerx temps") is { } bad) return bad;
        var report = ThermalInfo.Read();
        if (report.Readings.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey]Nothing readable on this machine.[/]");
        }
        else
        {
            foreach (var r in report.Readings)
            {
                string colour = ThermalReadings.Level(r.Category, r.Detail ?? "", r.TemperatureC) switch { "Hot" => "red", "Warm" => "yellow", _ => "teal" };
                string detail = string.IsNullOrEmpty(r.Detail) ? "" : $" [grey]({Markup.Escape(r.Detail)})[/]";
                AnsiConsole.MarkupLine($"[{colour}]{r.TemperatureC,5:0.0} C[/]  {Markup.Escape(r.Name)}{detail}");
            }
        }
        if (!report.AcpiThermalZoneSupported)
            AnsiConsole.MarkupLine("[grey]No CPU/system sensor on this machine. Windows exposes that only when the motherboard firmware reports it (mainly laptops).[/]");
        return 0;
    }
}

internal static class StorageCommand
{
    private const string Usage =
        "powerx storage [scan] [path] [--top N] [--files | --types | --old DAYS | --duplicates] [--min-mb N] [--walk] [--json]";

    public static int Run(string[] args)
    {
        // "scan" is optional: "powerx storage C:\" and "powerx storage scan C:\" are the same.
        if (args.Length > 0 && args[0].Equals("scan", StringComparison.OrdinalIgnoreCase)) args = args[1..];
        var a = CliArgs.Parse(args, flags: ["--files", "--types", "--duplicates", "--walk", "--json"],
                              options: ["--top", "--old", "--min-mb"], maxPositionals: 1);
        a.OneOf("--files", "--types", "--duplicates");
        a.OnlyWith("--min-mb", "--files", "--old", "--duplicates");
        int top = a.Int("--top", 30, 1, 10_000);
        int oldDays = a.Days("--old", 365, 36_500);
        int minMb = a.Int("--min-mb", a.Has("--duplicates") ? 1 : 0, 0, 1_000_000);
        if (Cli.Check(a, Usage) is { } bad) return bad;
        if (a.Value("--old") is not null && (a.Has("--files") || a.Has("--types") || a.Has("--duplicates")))
            return Cli.Usage("--old cannot be used with --files, --types or --duplicates", Usage);

        string path = a.Positionals.Count > 0
            ? CliArgs.FolderPath(a.Positionals[0])
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Directory.Exists(path))
        {
            Cli.Err.MarkupLineInterpolated($"[red]Not a folder:[/] {path}");
            return ExitCodes.Failed;
        }
        bool json = a.Has("--json");
        // The live status line only on a terminal: redirected, Spectre's status swallowed the table.
        bool quiet = json || Console.IsOutputRedirected;

        // A whole NTFS drive is read from its master file table when elevated (much faster);
        // --walk forces the folder-by-folder scan.
        var options = new StorageScanOptions { Method = a.Has("--walk") ? StorageScanMethod.Walk : StorageScanMethod.Auto };

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            StorageTree tree = quiet
                ? StorageScan.RunAsync(path, options: options, ct: cts.Token).GetAwaiter().GetResult()
                : AnsiConsole.Status().Start($"Scanning {Markup.Escape(path)} ...", ctx =>
                    StorageScan.RunAsync(path, new SyncProgress<StorageScanProgress>(p =>
                        ctx.Status($"Scanning {Markup.Escape(Shorten(p.CurrentFolder))}  [grey]{p.Files:N0} files, {Markup.Escape(Bytes(p.Bytes))}[/]")),
                        options, cts.Token).GetAwaiter().GetResult());
            var root = tree.Folder(StorageTree.Root);

            if (a.Has("--duplicates"))
            {
                var candidates = tree.DuplicateCandidates(StorageTree.Root, Math.Max(1, (long)minMb * 1024 * 1024));
                var result = quiet
                    ? DuplicateFinder.FindAsync(candidates, ct: cts.Token).GetAwaiter().GetResult()
                    : AnsiConsole.Status().Start("Comparing files ...", ctx =>
                        DuplicateFinder.FindAsync(candidates, new SyncProgress<DuplicateProgress>(p =>
                            ctx.Status($"{Markup.Escape(p.Stage)}  [grey]{p.FilesDone:N0} of {p.FilesTotal:N0}[/]")), ct: cts.Token).GetAwaiter().GetResult());
                if (json) return Done(Cli.Json(CliJson.StorageDuplicates(tree, result, top)));
                if (!result.Complete || !tree.Complete)
                    AnsiConsole.MarkupLine("[yellow]Search stopped early. Only confirmed matches are shown.[/]");
                else if (result.Groups.Count == 0 && result.Unreadable == 0 && tree.DeniedFolders == 0)
                    AnsiConsole.MarkupLine("[green]No duplicate files found.[/]");
                foreach (var g in result.Groups.Take(top))
                {
                    AnsiConsole.MarkupLineInterpolated($"[teal]{Bytes(g.Size)}[/] x {g.Paths.Count}  [grey](frees {Bytes(g.Reclaimable)})[/]");
                    foreach (var p in g.Paths) AnsiConsole.MarkupLineInterpolated($"   {Rel(path, p)}");
                }
                AnsiConsole.MarkupLineInterpolated($"[grey]{result.Groups.Count} group(s); {Bytes(result.Reclaimable)} could be freed by keeping one copy of each.[/]");
                if (tree.DeniedFolders > 0) AnsiConsole.MarkupLineInterpolated($"[yellow]{tree.DeniedFolders:N0} folder(s) could not be read.[/]");
                if (result.Unreadable > 0) AnsiConsole.MarkupLineInterpolated($"[yellow]Skipped {result.Unreadable:N0} file(s) that changed size or could not be read.[/]");
                return Done(result.Complete ? 0 : ExitCodes.Cancelled);
            }

            if (a.Has("--types"))
            {
                var cats = tree.Categories(StorageTree.Root);
                if (json) return Done(Cli.Json(CliJson.StorageTypes(tree, cats.Take(top))));
                var t = new Table().Border(TableBorder.Rounded);
                t.AddColumn("Size"); t.AddColumn("Share"); t.AddColumn("Files"); t.AddColumn("Type");
                foreach (var c in cats.Take(top))
                    t.AddRow(Markup.Escape(Bytes(c.Bytes)), $"{Share(c.Bytes, root.Size),5:0.0}%", c.Files.ToString("N0"), Markup.Escape(c.Label));
                AnsiConsole.Write(t);
                return Done(Footer(tree));
            }

            if (a.Has("--files") || a.Value("--old") is not null)
            {
                bool old = a.Value("--old") is not null;
                var files = old
                    ? tree.OldFiles(StorageTree.Root, oldDays, (long)minMb * 1024 * 1024, top)
                    // Largest first, so filtering the top ones loses none that are big enough.
                    : tree.LargestFiles(StorageTree.Root, top).Where(f => f.Size >= (long)minMb * 1024 * 1024).ToList();
                if (json) return Done(Cli.Json(CliJson.StorageFiles(tree, files, old ? oldDays : null)));
                var t = new Table().Border(TableBorder.Rounded);
                t.AddColumn("Size"); t.AddColumn("Modified"); t.AddColumn("File");
                foreach (var f in files)
                    t.AddRow(Markup.Escape(Bytes(f.Size)), f.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd"), Markup.Escape(Rel(path, tree.PathOf(f))));
                AnsiConsole.Write(t);
                if (old) AnsiConsole.MarkupLineInterpolated($"[grey]Files not modified for {oldDays} day{(oldDays == 1 ? "" : "s")}, largest first.[/]");
                return Done(Footer(tree));
            }

            var children = tree.Children(StorageTree.Root);
            if (json) return Done(Cli.Json(CliJson.StorageChildren(tree, StorageTree.Root, children.Take(top))));
            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn("Size"); table.AddColumn("Share"); table.AddColumn("Files"); table.AddColumn("Name");
            foreach (var e in children.Take(top))
                table.AddRow(
                    Markup.Escape(Bytes(e.Size)),
                    $"{Share(e.Size, root.Size),5:0.0}%",
                    e.IsDirectory ? e.Files.ToString("N0") : "",
                    (e.IsDirectory ? "[teal]" : "[grey]") + Markup.Escape(e.Name) + "[/]"
                        + (e.OnlineOnly > 0 ? $" [grey](+{Markup.Escape(Bytes(e.OnlineOnly))} online-only)[/]" : "")
                        + (e.Denied ? " [yellow](access denied)[/]" : ""));
            AnsiConsole.Write(table);
            return Done(Footer(tree));
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }

        int Done(int code) => cts.IsCancellationRequested && code == 0 ? ExitCodes.Cancelled : code;
    }

    private static int Footer(StorageTree tree)
    {
        var root = tree.Folder(StorageTree.Root);
        // Which folder these figures are for: with no path it is the user folder, and nothing else said so.
        AnsiConsole.MarkupLineInterpolated($"[grey]Folder:[/] {tree.RootPath}");
        AnsiConsole.MarkupLineInterpolated(
            $"[grey]Total:[/] {Bytes(root.Size)} ({Bytes(root.Allocated)} on disk) in {root.Files:N0} files and {root.Folders:N0} folders, scanned in {tree.Elapsed.TotalSeconds:0.0} s");
        AnsiConsole.MarkupLine(tree.Method == StorageScanMethod.Mft
            ? "[grey]Method: fast scan (read from the drive's NTFS master file table).[/]"
            : "[grey]Method: folder by folder[/]" + (tree.FallbackReason is { } why ? $"[grey] ({Markup.Escape(why)})[/]" : ""));
        if (root.OnlineOnly > 0) AnsiConsole.MarkupLineInterpolated($"[grey]Plus {Bytes(root.OnlineOnly)} of online-only cloud files, which take no space here.[/]");
        if (tree.DeniedFolders > 0) AnsiConsole.MarkupLineInterpolated($"[grey]{tree.DeniedFolders:N0} folder(s) could not be read; run as administrator to include them.[/]");
        if (!tree.Complete) AnsiConsole.MarkupLine("[yellow]Stopped before the end: these are the figures so far.[/]");
        return 0;
    }

    private static double Share(long part, long whole) => whole <= 0 ? 0 : 100.0 * part / whole;

    private static string Rel(string root, string path)
    {
        string r = Path.GetRelativePath(root, path);
        return r.StartsWith("..", StringComparison.Ordinal) ? path : r;
    }

    private static string Shorten(string p) => p.Length <= 60 ? p : "..." + p[^57..];

    private static string Bytes(long b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {u[i]}";
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

internal static class ChangesCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--snapshot"]);
        if (Cli.Check(a, "powerx changes [--snapshot]") is { } bad) return bad;
        if (a.Has("--snapshot"))
        {
            SystemSnapshot.Save(SystemSnapshot.Capture());
            AnsiConsole.MarkupLine("[green]Snapshot saved.[/]");
            return 0;
        }

        var list = SystemSnapshot.List();
        if (list.Count == 0)
        {
            SystemSnapshot.Save(SystemSnapshot.Capture());
            AnsiConsole.MarkupLine("[grey]Took a first snapshot. Run this again later to see what changed.[/]");
            return 0;
        }
        if (list.Count == 1)
        {
            AnsiConsole.MarkupLine("[grey]Only one snapshot so far. Run 'powerx changes --snapshot' after a change, or wait for the daily one.[/]");
            return 0;
        }

        var newer = SystemSnapshot.Load(list[0].Path);
        var older = SystemSnapshot.Load(list[^1].Path);
        for (int i = 1; i < list.Count; i++)
            if (list[0].When - list[i].When >= TimeSpan.FromHours(20)) { older = SystemSnapshot.Load(list[i].Path); break; }

        if (newer is null || older is null) { AnsiConsole.MarkupLine("[red]Could not read the snapshots.[/]"); return 1; }

        var diff = SystemSnapshot.Diff(older, newer);
        AnsiConsole.MarkupLineInterpolated(
            $"[grey]Comparing[/] {older.TakenAt.LocalDateTime:yyyy-MM-dd HH:mm} [grey]->[/] {newer.TakenAt.LocalDateTime:yyyy-MM-dd HH:mm}");
        // What one snapshot could not read was never compared, so it must not count as unchanged.
        if (diff.NotCompared.Count > 0)
            AnsiConsole.MarkupLineInterpolated(
                $"[yellow]Not compared, because one of the snapshots could not read them, or not all of them (some need administrator rights):[/] {string.Join(", ", diff.NotCompared)}");
        if (!diff.Any)
        {
            AnsiConsole.MarkupLine(diff.NotCompared.Count > 0
                ? "No changes in what could be compared."
                : "[green]No configuration changes.[/]");
            return 0;
        }
        foreach (var g in diff.Changes.GroupBy(c => c.Category))
        {
            AnsiConsole.MarkupLine($"\n[teal]{g.Key}[/]");
            foreach (var c in g)
            {
                string mark = c.Kind switch
                {
                    ChangeKind.Added => "[green]+[/]",
                    ChangeKind.Removed => "[red]-[/]",
                    _ => "[yellow]~[/]",
                };
                string detail = c.Kind switch
                {
                    ChangeKind.Added => Markup.Escape(c.After ?? ""),
                    ChangeKind.Removed => "gone (was " + Markup.Escape(c.Before ?? "") + ")",
                    _ => Markup.Escape(c.Before ?? "") + " [grey]->[/] " + Markup.Escape(c.After ?? ""),
                };
                AnsiConsole.MarkupLine($"  {mark} {Markup.Escape(c.Label)}  [grey]{detail}[/]");
            }
        }
        return 0;
    }
}
