using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

/// <summary><c>powerx sleep</c>: what is keeping the PC awake, what may wake it, and what did.</summary>
internal static class SleepCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--json"], options: ["--days"]);
        int days = a.Int("--days", 14, 1, 365);
        if (Cli.Check(a, "powerx sleep [--days N] [--json]") is { } bad) return bad;

        var report = SleepWake.Collect(days);
        if (a.Has("--json")) return Cli.Json(CliJson.Sleep(report));

        AnsiConsole.MarkupLine("[teal]Keeping the PC awake now[/]");
        var blockers = report.SleepBlockers.ToList();
        if (!report.RequestsRead)
            AnsiConsole.MarkupLine("  [grey]Not readable without administrator rights.[/]");
        else if (blockers.Count == 0)
            AnsiConsole.MarkupLine("  [green]Nothing. Windows is free to sleep when it is idle.[/]");
        foreach (var r in blockers)
        {
            string reason = r.Reason is null ? "" : $"  [grey]{Markup.Escape(r.Reason)}[/]";
            AnsiConsole.MarkupLine($"  [yellow]{r.Category,-10}[/] {Markup.Escape(r.DisplayName)}{reason}");
        }

        AnsiConsole.MarkupLine("\n[teal]Wake timers[/]");
        // The notes at the end say why a part could not be read; "None" above them was a claim.
        const string unread = "  [grey]Could not be read (see below).[/]";
        if (report.WakeTimers.Count == 0)
            AnsiConsole.MarkupLine(!report.TimersRead ? unread : "  [grey]None armed.[/]");
        foreach (var t in report.WakeTimers)
        {
            string what = t.TaskPath is not null ? $"scheduled task {t.TaskPath}" : t.DisplayName;
            string when = t.Expires is null ? "" : $"  [grey]{Markup.Escape(t.Expires)}[/]";
            AnsiConsole.MarkupLine($"  {Markup.Escape(what)}{when}");
        }

        AnsiConsole.MarkupLine("\n[teal]Devices allowed to wake the PC[/]");
        if (report.WakeArmedDevices.Count == 0)
            AnsiConsole.MarkupLine(report.DevicesRead ? "  [grey]None.[/]" : unread);
        foreach (var d in report.WakeArmedDevices)
            AnsiConsole.MarkupLine($"  {Markup.Escape(d)}");

        AnsiConsole.MarkupLine($"\n[teal]Recent wakes[/] [grey](last {days} days)[/]");
        if (report.RecentWakes.Count == 0)
            AnsiConsole.MarkupLine(!report.WakesRead ? unread : "  [grey]No sleep or hibernation recorded.[/]");
        foreach (var w in report.RecentWakes)
        {
            string asleep = w.Asleep is { } s ? $"  [grey]after {Format.Duration(s)} asleep[/]" : "";
            string source = w.Source ?? "not recorded by Windows";
            AnsiConsole.MarkupLine($"  {w.WokeAt.LocalDateTime:g}  {Markup.Escape(source)}{asleep}");
        }

        if (report.MoreWakes)
            AnsiConsole.MarkupLine($"  [grey]Only the newest {report.RecentWakes.Count} are listed.[/]");

        foreach (var n in report.Notes)
            AnsiConsole.MarkupLine($"\n[grey]{Markup.Escape(n)}[/]");
        return ExitCodes.Ok;
    }
}
