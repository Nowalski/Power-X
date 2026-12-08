using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class MemTestCommand
{
    public static int Run(string[] args)
    {
        long gb = 2;
        int passes = 2;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--gb") long.TryParse(args[i + 1], out gb);
            if (args[i] == "--passes") int.TryParse(args[i + 1], out passes);
        }
        passes = Math.Clamp(passes, 1, 20);   // what MemoryTest.Run runs, so "of N passes" is true
        gb = Math.Clamp(gb, 1, 1024);         // also keeps gb * 2^30 from overflowing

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
            return 2;
        }
        if (result.Passed)
            AnsiConsole.MarkupLineInterpolated($"[green]✔ No errors.[/] Tested {Format.Bytes((ulong)result.BytesTested)} · {result.PassesCompleted} passes · {result.Elapsed:mm\\:ss} · {result.AverageMBps / 1024:0.0} GB/s");
        else
            AnsiConsole.MarkupLineInterpolated($"[red]✖ {result.Errors.Count} error{(result.Errors.Count == 1 ? "" : "s")}.[/] This memory (or its overclock) is unstable. First at offset 0x{result.Errors[0].ByteOffset:X}.");
        return result.Passed ? 0 : 1;
    }
}
