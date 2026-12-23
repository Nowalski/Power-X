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
        if (snap.Processes.Count == 0)
        {
            // This command is a process itself: no processes means Windows did not answer.
            Cli.Err.MarkupLine("[red]error:[/] Windows did not give the process list.");
            return ExitCodes.Failed;
        }

        var ranked = Rank(snap.Processes.Where(p => p.Pid > 0), sort);

        if (json) return Cli.Json(CliJson.Processes(snap, ranked.Take(top), sort));

        AnsiConsole.MarkupLineInterpolated(
            $"[grey]{snap.TotalProcesses} processes · {snap.TotalThreads} threads · sampled {snap.Timestamp.LocalDateTime:HH:mm:ss}[/]");

        if (tree)
        {
            // --top counts the programs at the top of the tree. It stopped at 15 of them whatever was
            // asked for, always by CPU, without saying that any were left out.
            RenderTree(snap, sort, a.Value("--top") is null ? int.MaxValue : top);
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded).Fill();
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

    internal static IEnumerable<ProcessInfo> Rank(IEnumerable<ProcessInfo> processes, string sort) => sort switch
    {
        "mem" => processes.OrderByDescending(p => p.WorkingSetBytes),
        "io" => processes.OrderByDescending(p => p.IoBytesPerSec),
        "name" => processes.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        _ => processes.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.WorkingSetBytes),
    };

    /// <summary>What starts the tree: every process whose parent is gone, without Windows' idle
    /// "process", which stood at the top with the CPU time nobody used.</summary>
    internal static IReadOnlyDictionary<int, List<ProcessInfo>> TreeOf(ProcessSnapshot snap) =>
        ProcessProvider.BuildTree(snap with { Processes = snap.Processes.Where(p => p.Pid > 0).ToList() });

    private static void RenderTree(ProcessSnapshot snap, string sort, int top)
    {
        var byParent = TreeOf(snap);
        var roots = Rank(byParent.GetValueOrDefault(-1) ?? [], sort).ToList();
        var root = new Tree("[teal]Processes[/]");
        var seen = new HashSet<int>();
        foreach (var p in roots.Take(top)) AddNode(root.AddNode(Label(p)), p.Pid);
        AnsiConsole.Write(root);
        Cli.CapNote(top, roots.Count, "Raise --top for more.");

        void AddNode(TreeNode node, int pid)
        {
            // Each process once: with a reused ID two can name each other as parent.
            if (!seen.Add(pid) || !byParent.TryGetValue(pid, out var kids)) return;
            foreach (var k in Rank(kids, sort)) AddNode(node.AddNode(Label(k)), k.Pid);
        }

        static string Label(ProcessInfo p) =>
            $"{Markup.Escape(p.Name)} [grey]({p.Pid})[/]  {p.CpuPercent:0.0}%  {Format.Bytes(p.WorkingSetBytes)}";
    }
}
