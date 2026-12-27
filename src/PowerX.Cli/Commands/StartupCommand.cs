using PowerX.Core.Startup;
using Spectre.Console;

namespace PowerX.Cli.Commands;

/// <summary>
/// <c>powerx startup</c>: every autostart entry the Startup page shows, with its on/off state,
/// where it lives, the boot impact Windows measured for it, and a flag on entries whose program
/// no longer exists. Read-only: switching an entry off stays on the Startup page.
/// </summary>
internal static class StartupCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--broken", "--json"]);
        if (Cli.Check(a, "powerx startup [--broken] [--json]") is { } bad) return bad;
        bool brokenOnly = a.Has("--broken");
        var all = StartupProvider.Enumerate();
        var (boot, bootItems) = BootPerformance.Read();

        // PowerX switches a delayed entry off and starts it from a task, so "off" alone is not true.
        var delays = StartupDelay.ReadDelayed(all);
        var delayed = delays.Value?.Select(e => (e.Source, e.Name)).ToHashSet() ?? [];

        if (a.Has("--json"))
            return Cli.Json(CliJson.Startup(boot, (brokenOnly ? all.Where(e => e.Broken) : all)
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => (e, BootPerformance.MatchEntry(bootItems, e))),
                delays.HasValue ? e => delayed.Contains((e.Source, e.Name)) : null));

        if (boot is not null)
        {
            string line = $"[teal]Last boot[/] {Secs(boot.LastBootMs)} (until the desktop was usable {Secs(boot.MainPathMs)})";
            if (boot.AverageBootMs > 0) line += $", recent average {Secs(boot.AverageBootMs)}";
            if (boot.Degraded) line += "  [yellow]Windows flagged this boot as slower than usual[/]";
            AnsiConsole.MarkupLine(line);
        }

        var shown = (brokenOnly ? all.Where(e => e.Broken) : all)
            .OrderBy(e => e.Enabled ? 0 : 1)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (shown.Count == 0)
        {
            AnsiConsole.MarkupLine(brokenOnly
                ? "[green]No startup entry points at a missing program.[/]"
                : "[grey]No startup entries found.[/]");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("State");
        table.AddColumn("Name");
        table.AddColumn("Where");
        table.AddColumn("Boot impact");
        table.AddColumn("Note");
        foreach (var e in shown)
        {
            string state = e.IsRunOnce ? "[grey]once[/]" : e.Enabled ? "[green]on[/]" : "[grey]off[/]";
            string impact = BootPerformance.MatchEntry(bootItems, e) is { Impact: not StartupImpact.NotMeasured } b
                ? $"{Colour(b.Impact)} +{b.DegradationMs / 1000.0:0.0}s"
                : "";
            string note = e.Broken ? "[red]program missing[/]"
                : e.Unavailable ? "[yellow]drive or share not connected[/]"
                : delayed.Contains((e.Source, e.Name)) ? "[grey]delayed by PowerX, starts after sign-in[/]" : "";
            table.AddRow(state, Markup.Escape(Trunc(e.Name, 36)), Markup.Escape(e.SourceLabel), impact, note);
        }
        AnsiConsole.Write(table);

        int broken = all.Count(e => e.Broken);
        AnsiConsole.MarkupLine($"[grey]{all.Count} entries, {all.Count(e => e.Enabled)} on, {broken} pointing at a missing program."
            + " Switch one off, delay it or remove a broken one from the Startup page; switching off is reversible.[/]");
        if (!delays.HasValue)
            AnsiConsole.MarkupLine("[yellow]Startup delays could not be checked, so an entry shown as off may still start later.[/]");
        if (boot is null)
            AnsiConsole.MarkupLine("[grey]Boot times and per-entry impact come from a log that needs administrator rights.[/]");
        return 0;
    }

    private static string Colour(StartupImpact i) => i switch
    {
        StartupImpact.High => "[red]High[/]",
        StartupImpact.Medium => "[yellow]Medium[/]",
        _ => "[grey]Low[/]",
    };

    private static string Secs(int ms) => $"{ms / 1000.0:0.0} s";

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
