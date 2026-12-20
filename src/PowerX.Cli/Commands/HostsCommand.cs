using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

/// <summary><c>powerx hosts</c>: what the hosts file redirects or blocks, and the lines worth a look.</summary>
internal static class HostsCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--all"]);
        if (Cli.Check(a, "powerx hosts [--all]") is { } bad) return bad;

        var report = HostsFile.Read();
        if (!report.Readable)
        {
            Cli.Err.MarkupLineInterpolated($"[red]error:[/] the hosts file could not be read ({report.Error})");
            return ExitCodes.Failed;
        }

        AnsiConsole.MarkupLine($"[teal]{Markup.Escape(report.Path)}[/]");
        AnsiConsole.MarkupLine($"  {report.Entries.Count} entr{(report.Entries.Count == 1 ? "y" : "ies")}: "
            + $"{report.Blocked} blocked, {report.Redirected} sent to another address");

        if (report.Findings.Count == 0)
            AnsiConsole.MarkupLine("  [green]Nothing worth a look: no well-known site is redirected and nothing blocks security tools or Windows Update.[/]");
        foreach (var f in report.Findings)
        {
            string colour = f.Kind == HostsFindingKind.UpdatesBlocked ? "yellow" : "red";
            AnsiConsole.MarkupLine($"  [{colour}]![/] {Markup.Escape(HostsFile.Describe(f))}");
        }

        if (a.Has("--all") && report.Entries.Count > 0)
        {
            AnsiConsole.WriteLine();
            foreach (var e in report.Entries)
                AnsiConsole.MarkupLine($"  [grey]{e.Line,5}[/]  {Markup.Escape(e.Address),-16} {Markup.Escape(e.Host)}");
        }
        return ExitCodes.Ok;
    }
}
