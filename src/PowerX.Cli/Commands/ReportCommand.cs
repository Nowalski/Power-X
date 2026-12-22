using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class ReportCommand
{
    public static int Run(string[] args)
    {
        const string usage = "powerx report [--out PATH] [--no-redact] [--print]";
        var a = CliArgs.Parse(args, flags: ["--no-redact", "--print"], options: ["--out"]);
        // "--out" with no path used to fall through to a file on the Desktop.
        if (Cli.Check(a, usage) is { } bad) return bad;
        string? outPath = a.Value("--out");
        if (a.Has("--print") && outPath is not null)
            return Cli.Usage("--print and --out cannot be used together (print to the console, or write a file)", usage);
        var opt = new ReportOptions { Redact = !a.Has("--no-redact") };

        string md;
        try { md = SystemReport.BuildMarkdown(opt); }
        catch (Exception ex)
        {
            Cli.Err.MarkupLineInterpolated($"[red]Could not build the report:[/] {ex.Message}");
            return ExitCodes.Failed;
        }

        if (a.Has("--print"))
        {
            Console.Out.Write(md);
            return 0;
        }

        bool defaultName = outPath is null;
        outPath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"PowerX-report-{DateTime.Now:yyyy-MM-dd-HHmm}.md");

        try
        {
            if (defaultName) DefaultFile.Write(outPath, md);
            else File.WriteAllText(outPath, md);
        }
        catch (Exception ex)
        {
            Cli.Err.MarkupLineInterpolated($"[red]Could not write {outPath}:[/] {ex.Message}");
            return ExitCodes.Failed;
        }

        AnsiConsole.MarkupLineInterpolated($"[green]Report written:[/] {outPath}");
        if (opt.Redact)
            AnsiConsole.MarkupLine("[grey]User name, machine name and MAC addresses are redacted. Use --no-redact for the full report.[/]");
        return 0;
    }
}
