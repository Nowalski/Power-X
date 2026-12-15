using PowerX.Core.Processes;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class ProcessCommand
{
    private const string Usage = "powerx process list [--sort cpu|mem|io|name] [--top N] [--tree] [--json]";

    public static int Run(string[] args)
    {
        if (Cli.Sub(args) != "list")
            return Cli.Usage(args.Length == 0 ? null : $"unknown subcommand '{args[0]}'", Usage);

        var a = CliArgs.Parse(args[1..], flags: ["--tree", "--json"], options: ["--sort", "--top"]);
        // An unknown --sort used to fall back to CPU and a bad --top to 20 without a word.
        string sort = a.Choice("--sort", "cpu", "cpu", "mem", "io", "name");
        int top = a.Int("--top", 20, 1, 100_000);
        bool tree = a.Has("--tree");
        bool json = a.Has("--json");
        if (tree && json) return Cli.Usage("--tree and --json cannot be used together (the JSON has parentPid)", Usage);
        if (Cli.Check(a, Usage) is { } bad) return bad;

        var provider = new ProcessProvider();
        provider.Enumerate();                 // prime for CPU deltas
        Thread.Sleep(1000);
        var snap = provider.Enumerate();

        var ranked = snap.Processes.Where(p => p.Pid > 0);
        ranked = sort switch
        {
            "mem" => ranked.OrderByDescending(p => p.WorkingSetBytes),
            "io" => ranked.OrderByDescending(p => p.IoBytesPerSec),
            "name" => ranked.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => ranked.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.WorkingSetBytes),
        };

        if (json) return Cli.Json(CliJson.Processes(snap, ranked.Take(top), sort));

        AnsiConsole.MarkupLineInterpolated(
            $"[grey]{snap.TotalProcesses} processes · {snap.TotalThreads} threads · sampled {snap.Timestamp.LocalDateTime:HH:mm:ss}[/]");

        if (tree)
        {
            RenderTree(snap);
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded).Expand();
        table.AddColumn(new TableColumn("PID").RightAligned());
        table.AddColumn("Name");
        table.AddColumn(new TableColumn("CPU").RightAligned());
        table.AddColumn(new TableColumn("Working set").RightAligned());
        table.AddColumn(new TableColumn("Private").RightAligned());
        table.AddColumn(new TableColumn("I/O").RightAligned());
        table.AddColumn(new TableColumn("Thr").RightAligned());
        table.AddColumn(new TableColumn("Hnd").RightAligned());

        foreach (var p in ranked.Take(top))
        {
            table.AddRow(
                p.Pid.ToString(),
                Markup.Escape(p.Name),
                Format.Heat(p.CpuPercent),
                Format.Bytes(p.WorkingSetBytes),
                Format.Bytes(p.PrivateBytes),
                Format.Rate(p.IoBytesPerSec),
                p.ThreadCount.ToString(),
                p.HandleCount.ToString());
        }
        AnsiConsole.Write(table);
        return 0;
    }

    private static void RenderTree(ProcessSnapshot snap)
    {
        var byParent = ProcessProvider.BuildTree(snap);
        var root = new Tree("[teal]Processes[/]");
        foreach (var p in (byParent.GetValueOrDefault(-1) ?? []).OrderByDescending(p => p.CpuPercent).Take(15))
        {
            AddNode(root.AddNode(Label(p)), p.Pid, byParent, 0);
        }
        AnsiConsole.Write(root);

        static void AddNode(TreeNode node, int pid, IReadOnlyDictionary<int, List<ProcessInfo>> map, int depth)
        {
            if (depth > 6 || !map.TryGetValue(pid, out var kids)) return;
            foreach (var k in kids.OrderByDescending(k => k.CpuPercent))
            {
                AddNode(node.AddNode(Label(k)), k.Pid, map, depth + 1);
            }
        }

        static string Label(ProcessInfo p) =>
            $"{Markup.Escape(p.Name)} [grey]({p.Pid})[/]  {p.CpuPercent:0.0}%  {Format.Bytes(p.WorkingSetBytes)}";
    }
}
