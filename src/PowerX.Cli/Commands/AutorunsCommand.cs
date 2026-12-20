using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using Spectre.Console;

namespace PowerX.Cli.Commands;

/// <summary>
/// <c>powerx autoruns</c>: the autostart locations malware hides in that the Startup page does not
/// list (Winlogon Shell and Userinit, Image File Execution Options debuggers, AppInit_DLLs,
/// AppCertDlls, the legacy load/run values). Read-only: PowerX never changes these keys.
/// </summary>
internal static class AutorunsCommand
{
    private const string Usage = "powerx autoruns [--json]";

    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--json"]);
        if (Cli.Check(a, Usage) is { } bad) return bad;

        var report = AutostartHijacks.Read();
        if (a.Has("--json")) return Cli.Json(CliJson.Autoruns(report));

        if (report.Findings.Count == 0)
            AnsiConsole.MarkupLine("[green]Every checked autostart location holds the Windows default.[/]");
        foreach (var f in report.Findings)
        {
            string mark = f.Severity switch
            {
                RecommendationImpact.High => "[red]![/]",
                RecommendationImpact.Medium => "[yellow]![/]",
                _ => "[grey]-[/]",
            };
            AnsiConsole.MarkupLine($"{mark} {Markup.Escape(f.Title)}");
            AnsiConsole.MarkupLine($"    [grey]{Markup.Escape(f.Location)}  {Markup.Escape(f.ValueName)} = {Markup.Escape(f.Value)}[/]");
            AnsiConsole.MarkupLine($"    {Markup.Escape(f.Explanation)}");
        }
        foreach (var e in report.Errors)
            AnsiConsole.MarkupLine($"[yellow]Could not read[/] {Markup.Escape(e)}");
        AnsiConsole.MarkupLine($"[grey]{report.Checked.Count} locations checked. Regular startup entries: powerx startup. PowerX never changes these keys.[/]");
        return ExitCodes.Ok;
    }
}
