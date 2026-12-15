using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class MemTestCommand
{
    public static int Run(string[] args)
    {
        // A value that is missing, not a number or out of range is an error, not a silent
        // default: "--gb 8GB" used to test 1 GB and report success. The ranges are what
        // MemoryTest.Run runs (so "of N passes" is true) and keep gb * 2^30 from overflowing.
        var a = CliArgs.Parse(args, options: ["--gb", "--passes"]);
        long gb = a.Int("--gb", 2, 1, 1024);
        int passes = a.Int("--passes", 2, 1, 20);
        if (Cli.Check(a, "powerx memtest [--gb N] [--passes N]") is { } bad) return bad;

        long bytes = gb * 1024 * 1024 * 1024;
        long safe = MemoryTest.SafeMaxBytes();
        if (bytes > safe)
        {
            bytes = safe;
            AnsiConsole.MarkupLineInterpolated($"[yellow]Capped to {Format.Bytes((ulong)safe)} of free memory.[/]");
        }

        using var cts = new CancellationTokenSource();
        System.Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        MemoryTestResult? result = null;
        AnsiConsole.Progress()
            .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new SpinnerColumn())
            .Start(ctx =>
            {
                var task = ctx.AddTask("Memory test");
                var progress = new Progress<MemoryTestProgress>(p =>
                {
                    task.Value = p.Percent;
                    task.Description = p.Pass == 0
                        ? $"[grey]{p.Phase}[/]"
                        : $"Pass {p.Pass}/{p.TotalPasses} · {p.Phase} · {p.MegabytesPerSecond / 1024:0.0} GB/s";
                });
                result = MemoryTest.Run(bytes, passes, progress, cts.Token);
                task.Value = 100;
            });

        if (result is null) return 1;
        AnsiConsole.WriteLine();
        if (result.BytesTested == 0 && !result.Cancelled)
        {
            // Free memory ran out before even one block could be allocated: nothing was tested,
            // which used to be reported as "No errors".
            AnsiConsole.MarkupLine("[yellow]Not enough free memory to run the test.[/] Close some programs and try again.");
            return 1;
        }
        if (result.Passed && result.Cancelled)
        {
            // Stopped (Ctrl+C) with no error found so far: that is not a pass.
            AnsiConsole.MarkupLineInterpolated($"[yellow]■ Stopped after {result.PassesCompleted} of {passes} passes.[/] No errors in what was tested, but the test did not finish.");
            return ExitCodes.Cancelled;
        }
        if (result.Passed)
            AnsiConsole.MarkupLineInterpolated($"[green]✔ No errors.[/] Tested {Format.Bytes((ulong)result.BytesTested)} · {result.PassesCompleted} passes · {Format.Duration(result.Elapsed)} · {result.AverageMBps / 1024:0.0} GB/s");
        else
            AnsiConsole.MarkupLineInterpolated($"[red]✖ {result.Errors.Count} error{(result.Errors.Count == 1 ? "" : "s")}.[/] This memory (or its overclock) is unstable. First at offset 0x{result.Errors[0].ByteOffset:X}.");
        return result.Passed ? 0 : 1;
    }
}
