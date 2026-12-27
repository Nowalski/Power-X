using Spectre.Console;

namespace PowerX.Cli;

internal static class Help
{
    /// <summary>The exit codes as Help prints them, one row per <see cref="ExitCodes"/> constant.</summary>
    internal static readonly (int Code, string Meaning)[] ExitCodeTable =
    [
        (ExitCodes.Ok, "success"),
        (ExitCodes.Failed, "the command failed, or what you asked for was not found"),
        (ExitCodes.Usage, "usage error: unknown command or option, missing or invalid value"),
        (ExitCodes.Cancelled, "stopped with Ctrl+C before it finished (clean, memtest, repair, security scan, storage)"),
    ];

    public static void Print()
    {
        AnsiConsole.Write(new FigletText("PowerX").Color(Color.Teal));
        AnsiConsole.MarkupLine("[grey]Windows Control Center CLI[/]\n");
        var grid = new Grid();
        grid.AddColumn(new GridColumn().PadRight(4));
        grid.AddColumn();
        void Row(string a, string b) => grid.AddRow(new Markup($"[teal]{Markup.Escape(a)}[/]"), new Markup(Markup.Escape(b)));
        Row("powerx status", "System overview + live CPU, memory, disk, GPU and network sample  [--json]");
        Row("powerx scan", "Scan tweak state and surface recommendations");
        Row("powerx process list", "List processes  [--sort cpu|mem|io|name] [--top N] [--tree] [--json]");
        Row("powerx tweak list", "All tweaks with current state  [--category X] [--recommended]");
        Row("powerx tweak show <id>", "Full explanation of one tweak");
        Row("powerx tweak apply <id>", "Apply a tweak  [--dry-run]");
        Row("powerx tweak revert <id>", "Revert a tweak to the Windows default  [--dry-run]");
        Row("powerx profile list", "Built-in profiles (Recommended, Privacy, Potato mode, …)");
        Row("powerx profile show <id>", "What a profile changes and current state");
        Row("powerx profile apply <id>", "Apply a profile  [--dry-run] [--yes] [--restore-point]");
        Row("powerx clean", "Size the cleanup locations by group  [--group G] [--list] [--json]");
        Row("powerx clean --run <ids>", "Clean locations, or 'recommended'  [--dry-run] [--yes] [--json]");
        Row("powerx repair list", "List the repair / diagnostic jobs");
        Row("powerx repair run <#>", "Run one repair job, streaming its output  [--yes to skip the prompt]");
        Row("powerx memtest", "User-space RAM test  [--gb N] [--passes N]");
        Row("powerx crashes", "Recent crashes / hangs / bugchecks  [--since 7d|2w|48h] [--machine] [--dumps] [show <id>]");
        Row("powerx security", "Microsoft Defender status and threat history  (scan [--full])");
        Row("powerx hash <file>", "SHA-256 of a file, checked against the CIRCL hash database");
        Row("powerx report", "Write a system report for support  [--out PATH] [--no-redact] [--print]");
        Row("powerx changes", "What changed between the last two daily snapshots  [--snapshot to take one now]");
        Row("powerx reboot", "Whether a restart is pending, and why  [--json]");
        Row("powerx reliability", "Restarts, crashes, failed updates and the stability index  [--days N]");
        Row("powerx battery", "Battery wear, cycle count and runtime");
        Row("powerx sleep", "What keeps the PC awake, the wake timers and devices that can wake it, and what woke it recently  [--days N] [--json]");
        Row("powerx temps", "Every temperature reading Windows exposes (ACPI thermal zones, disk sensors)");
        Row("powerx storage [scan] [path]", "Scan a folder or drive once (default: your user folder) and list what is in it, largest first; a whole NTFS drive is read from its file table when elevated  [--top N] [--files | --types | --old DAYS | --duplicates] [--min-mb N, with --files, --old or --duplicates] [--walk] [--json]");
        Row("powerx startup", "Every autostart entry with its state and measured boot impact  [--broken] [--json]");
        Row("powerx autoruns", "Autostart locations malware hides in: Winlogon Shell/Userinit, IFEO debuggers, AppInit/AppCert DLLs, legacy load=  [--json]");
        Row("powerx drivers", "Driver inventory with an age flag  [--old] [--json]");
        Row("powerx tasks", "Scheduled tasks with a curated stance  [--telemetry | --reviewed] [--json]");
        Row("powerx firewall", "Firewall status and broad inbound rules  [--all]");
        Row("powerx hosts", "Hosts-file entries that redirect well-known sites or block security tools and Windows Update  [--all]");
        Row("powerx locks <path>", "Which programs have a file, or a file in a folder, open  [--json]");
        Row("powerx ports", "Listening ports, the program behind each, and which are reachable from the network  [--exposed] [--tcp | --udp] [--json]");
        Row("powerx events", "Recent event-log errors, grouped and explained  [--24h | --7d | --30d] [--warnings] [--json]");
        Row("powerx config export|import", "Save or apply a shareable tweak setup  (import --apply [--include-security-tradeoffs])");
        Row("powerx doctor", "Scan the PC and list what is worth doing, most impactful first  [--deep] [--json]");
        Row("powerx update", "Check the public repo for a newer version  [--download to fetch and verify the installer]");
        Row("powerx history", "Change history timeline  [--revertable]");
        Row("powerx version", "Print the CLI version");
        AnsiConsole.Write(grid);

        AnsiConsole.MarkupLine("\n[grey]Options and subcommands are case-insensitive; --name=value works too. Add --help to any command for this list.[/]");
        AnsiConsole.MarkupLine("[grey]--json writes plain JSON to stdout; usage errors go to stderr, so they never mix with it.[/]");
        AnsiConsole.MarkupLine("\n[teal]Exit codes[/]");
        var codes = new Grid();
        codes.AddColumn(new GridColumn().PadRight(4));
        codes.AddColumn();
        foreach (var (code, meaning) in ExitCodeTable)
            codes.AddRow(new Markup($"[teal]{code}[/]"), new Markup(Markup.Escape(meaning)));
        AnsiConsole.Write(codes);
    }
}
