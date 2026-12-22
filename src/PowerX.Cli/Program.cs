using PowerX.Cli;
using PowerX.Cli.Commands;
using Spectre.Console;

// Box-drawing and other glyphs Spectre emits are UTF-8; the default Windows console
// codepage mangles them. Best-effort — harmless if the console rejects it.
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (Exception) { /* redirected / unsupported */ }

// Output sent to a file or a pipe is plain text: no colour escape codes in a saved report or a
// grep. (Spectre decides from the terminal type, and Git Bash's TERM made it emit them.)
if (Console.IsOutputRedirected)
{
    AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
    {
        Ansi = AnsiSupport.No,
        ColorSystem = ColorSystemSupport.NoColors,
        Out = new AnsiConsoleOutput(Console.Out),
    });
    // No terminal means no width, and Spectre then guesses one (80 columns, or whatever console the
    // shell happens to have) and wraps or cuts paths, hashes and table cells to it. As for stderr.
    AnsiConsole.Console.Profile.Width = Cli.RedirectedWidth;
}

if (args.Length == 0 || CliArgs.IsHelp(args[0]) || args[0].Equals("help", StringComparison.OrdinalIgnoreCase))
{
    Help.Print();
    return ExitCodes.Ok;
}

// "powerx <command> --help" prints help rather than running the command (or failing on an
// option the command does not know). Not after "--", which ends the options.
if (CliArgs.WantsHelp(args.Skip(1)))
{
    Help.Print();
    return ExitCodes.Ok;
}

try
{
    var rest = args.Skip(1).ToArray();
    return args[0].ToLowerInvariant() switch
    {
        "status" => StatusCommand.Run(rest),
        "scan" => ScanCommand.Run(rest),
        "process" or "proc" => ProcessCommand.Run(rest),
        "tweak" => TweakCommand.Run(rest),
        "profile" => ProfileCommand.Run(rest),
        "clean" or "cleanup" => CleanCommand.Run(rest),
        "repair" => RepairCommand.Run(rest),
        "memtest" => MemTestCommand.Run(rest),
        "crashes" or "crash" => CrashCommand.Run(rest),
        "security" or "defender" => SecurityCommand.Run(rest),
        "hash" => HashCommand.Run(rest),
        "report" => ReportCommand.Run(rest),
        "update" => UpdateCommand.Run(rest),
        "history" => HistoryCommand.Run(rest),
        "changes" or "changed" => ChangesCommand.Run(rest),
        "reboot" or "pending-reboot" => RebootCommand.Run(rest),
        "reliability" or "stability" => ReliabilityCommand.Run(rest),
        "battery" => BatteryCommand.Run(rest),
        "sleep" or "wake" => SleepCommand.Run(rest),
        "temps" => TempsCommand.Run(rest),
        "storage" or "du" => StorageCommand.Run(rest),
        "startup" => StartupCommand.Run(rest),
        "autoruns" => AutorunsCommand.Run(rest),
        "drivers" => DriversCommand.Run(rest),
        "tasks" => TasksCommand.Run(rest),
        "firewall" => FirewallCommand.Run(rest),
        "hosts" => HostsCommand.Run(rest),
        "events" => EventsCommand.Run(rest),
        "config" => ConfigCommand.Run(rest),
        "doctor" or "health" => DoctorCommand.Run(rest),
        "locks" or "inuse" => LocksCommand.Run(rest),
        "ports" or "listening" => PortsCommand.Run(rest),
        "version" or "--version" or "-v" => Version(rest),
        _ => Unknown(args[0]),
    };
}
catch (Exception ex)
{
    // Commands report the failures they expect; this is the backstop for the rest, so the
    // user sees one clear line (on stderr) instead of a stack trace.
    Cli.Err.MarkupLineInterpolated($"[red]error:[/] {ex.Message}");
    return ExitCodes.Failed;
}

static int Version(string[] rest)
{
    if (Cli.Check(CliArgs.Parse(rest), "powerx version") is { } bad) return bad;
    // Major.minor.patch, as the update check and the release notes write it (not "0.1.29.0").
    var v = typeof(Program).Assembly.GetName().Version;
    AnsiConsole.WriteLine($"PowerX CLI {(v is null ? "unknown" : v.ToString(3))}");
    return ExitCodes.Ok;
}

static int Unknown(string cmd)
{
    Cli.Err.MarkupLineInterpolated($"[red]unknown command:[/] {cmd}");
    Cli.Err.MarkupLine("Run [teal]powerx help[/] for the list of commands.");
    return ExitCodes.Usage;
}

internal sealed partial class Program;
