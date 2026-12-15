using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class RepairCommand
{
    private const string Usage = "powerx repair [list]  |  powerx repair run <#> [--yes]";

    public static int Run(string[] args)
    {
        string sub = Cli.Sub(args);
        if (sub is "" or "list")
        {
            if (Cli.Check(CliArgs.Parse(args.Length == 0 ? args : args[1..]), "powerx repair list") is { } bad) return bad;
            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn("#");
            table.AddColumn("Category");
            table.AddColumn("Job");
            int i = 1;
            foreach (var j in CommandRunner.Jobs)
                table.AddRow((i++).ToString(), Markup.Escape(j.Category), Markup.Escape(j.Title) + (j.Destructive ? " [yellow](changes state)[/]" : ""));
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine("[grey]Run one with:[/] powerx repair run <#>");
            if (!PrivilegeCheck.IsElevated())
                AnsiConsole.MarkupLine("[grey]Most of these (SFC, DISM, network resets) need an elevated prompt.[/]");
            return ExitCodes.Ok;
        }

        if (sub != "run") return Cli.Usage($"unknown subcommand '{args[0]}'", Usage);

        var a = CliArgs.Parse(args[1..], flags: ["--yes"], maxPositionals: 1);
        if (Cli.Check(a, Usage) is { } badRun) return badRun;
        if (a.Positionals.Count == 0) return Cli.Usage("which job? Give its number from powerx repair list", Usage);
        if (!int.TryParse(a.Positionals[0], out int n) || n < 1 || n > CommandRunner.Jobs.Count)
            return Cli.Usage($"no repair job '{a.Positionals[0]}'; pick a number from 1 to {CommandRunner.Jobs.Count} (see powerx repair list)", Usage);

        var job = CommandRunner.Jobs[n - 1];
        if (job.Destructive && !a.Has("--yes"))
        {
            // Spectre's prompt throws on a redirected console; say what to do instead.
            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                Cli.Err.MarkupLineInterpolated($"[yellow]'{job.Title}' changes system state and needs confirmation.[/] In scripts, pass --yes.");
                return ExitCodes.Failed;
            }
            if (!AnsiConsole.Confirm($"'{Markup.Escape(job.Title)}' changes system state. Continue?", false))
            {
                AnsiConsole.MarkupLine("[grey]Cancelled. Nothing was run.[/]");
                return ExitCodes.Ok;
            }
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        AnsiConsole.MarkupLineInterpolated($"[teal]{job.Title}[/]\n");
        var run = CommandRunner.RunAsync(job, line => AnsiConsole.WriteLine(line), cts.Token).GetAwaiter().GetResult();
        // Report the job's outcome, not just its exit code: a DISM repair that needs a restart
        // or a job with warnings exits 0 but used to read as a plain "completed", and a
        // stopped job showed as "exit -1".
        AnsiConsole.MarkupLine(run.Outcome switch
        {
            CommandRunner.JobOutcome.Succeeded => "\n[green]✔ completed[/]",
            CommandRunner.JobOutcome.RestartRecommended => "\n[green]✔ completed[/] [yellow]restart Windows to finish[/]",
            CommandRunner.JobOutcome.SucceededWithWarnings => "\n[yellow]✔ completed with warnings[/] (see the output above)",
            CommandRunner.JobOutcome.Cancelled => "\n[yellow]■ stopped[/]",
            _ => $"\n[red]✖ failed (exit {run.ExitCode})[/]",
        });
        if (run.Outcome == CommandRunner.JobOutcome.Failed && !PrivilegeCheck.IsElevated())
            AnsiConsole.MarkupLine("[grey]This prompt is not elevated; most repair jobs need administrator rights.[/]");
        if (run.Succeeded && run.ReportPath is not null && File.Exists(run.ReportPath))
            AnsiConsole.MarkupLineInterpolated($"[grey]Report:[/] {run.ReportPath}");
        return run.Outcome switch
        {
            CommandRunner.JobOutcome.Cancelled => ExitCodes.Cancelled,
            _ when run.Succeeded => ExitCodes.Ok,
            _ => ExitCodes.Failed,
        };
    }
}
