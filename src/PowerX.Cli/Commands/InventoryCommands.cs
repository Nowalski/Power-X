using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using PowerX.Core.Transactions;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class DriversCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--old", "--json"]);
        if (Cli.Check(a, "powerx drivers [--old] [--json]") is { } bad) return bad;
        bool oldOnly = a.Has("--old");
        var read = DriverInventory.ReadWithStatus();
        if (!read.HasValue)
        {
            Cli.Err.MarkupLineInterpolated($"[red]Could not read the drivers:[/] {read.Detail}");
            return ExitCodes.Failed;
        }
        if (read.Detail is { } gap) Cli.Err.MarkupLineInterpolated($"[yellow]{gap}[/]");
        var all = read.Value!;
        var shown = oldOnly ? all.Where(d => d.Age is DriverAge.Old or DriverAge.VeryOld).ToList() : all.ToList();
        if (a.Has("--json")) return Cli.Json(CliJson.Drivers(shown));

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Device");
        table.AddColumn("Vendor");
        table.AddColumn("Version");
        table.AddColumn("Date");
        table.AddColumn("Flag");
        int cap = oldOnly ? 200 : 80;
        foreach (var d in shown.Take(cap))
        {
            string flag = d.Age switch
            {
                DriverAge.VeryOld => $"[red]{d.AgeYears}y old[/]",
                DriverAge.Old => $"[yellow]{d.AgeYears}y old[/]",
                _ => "",
            };
            // Beside the age, not only when there is none: an old driver never said it was unsigned.
            if (d.Unsigned) flag = flag.Length == 0 ? "[red]unsigned[/]" : "[red]unsigned[/], " + flag;
            table.AddRow(Markup.Escape(Trunc(d.Device, 44)), Markup.Escape(Trunc(d.Provider, 22)),
                Markup.Escape(d.Version), d.Date?.ToString("yyyy-MM") ?? "?", flag);
        }
        AnsiConsole.Write(table);
        Cli.CapNote(cap, shown.Count, "Add --json for all of them.");
        AnsiConsole.MarkupLine($"[grey]{all.Count} drivers, {all.Count(d => d.Age is DriverAge.Old or DriverAge.VeryOld)} three years old or more. PowerX never installs a driver.[/]");
        return 0;
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}

internal static class TasksCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--telemetry", "--reviewed", "--json"]);
        a.OneOf("--telemetry", "--reviewed");
        if (Cli.Check(a, "powerx tasks [--telemetry | --reviewed] [--json]") is { } bad) return bad;
        var all = TaskInventory.Enumerate();
        if (all.Count == 0)
        {
            // Every Windows has scheduled tasks, so none means they could not be read.
            Cli.Err.MarkupLine("[red]error:[/] Windows' Task Scheduler did not give the list of tasks.");
            return ExitCodes.Failed;
        }
        string? only = a.Has("--telemetry") ? "telemetry"
            : a.Has("--reviewed") ? "reviewed" : null;

        var shown = only switch
        {
            "telemetry" => all.Where(t => t.Stance == TaskStance.Telemetry).ToList(),
            "reviewed" => all.Where(t => t.Stance != TaskStance.Unreviewed).ToList(),
            _ => all.ToList(),
        };
        if (a.Has("--json"))
            return Cli.Json(CliJson.Tasks(shown.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase)));

        foreach (var g in shown.GroupBy(t => t.Stance).OrderBy(g => g.Key))
        {
            AnsiConsole.MarkupLine($"\n[teal]{g.Key}[/]");
            foreach (var t in g.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
            {
                string state = t.Enabled ? "[green]on [/]" : "[grey]off[/]";
                AnsiConsole.MarkupLine($"  {state} {Markup.Escape(t.Path)}");
                if (!string.IsNullOrWhiteSpace(t.StanceNote))
                    AnsiConsole.MarkupLine($"      [grey]{Markup.Escape(t.StanceNote)}[/]");
            }
        }
        AnsiConsole.MarkupLine($"\n[grey]{all.Count} tasks. Disable one from the Scheduled tasks page (reversible).[/]");
        return 0;
    }
}

internal static class FirewallCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--all"]);
        if (Cli.Check(a, "powerx firewall [--all]") is { } bad) return bad;
        var state = FirewallRules.ProfileState();
        string On(bool b) => !state.Known ? "[grey]unknown[/]" : b ? "[green]on[/]" : "[red]off[/]";
        AnsiConsole.MarkupLine($"[teal]Firewall[/]  domain {On(state.DomainOn)}  private {On(state.PrivateOn)}  public {On(state.PublicOn)}");

        var read = FirewallRules.ReadRules();
        if (!read.HasValue)
        {
            Cli.Err.MarkupLineInterpolated($"[red]Could not read the firewall rules:[/] {read.Detail}");
            return ExitCodes.Failed;
        }
        if (read.Detail is { } gap) Cli.Err.MarkupLineInterpolated($"[yellow]{gap}[/]");
        var rules = read.Value!;
        var review = rules.Where(r => r.WorthReviewing).ToList();
        if (review.Count > 0)
        {
            AnsiConsole.MarkupLine($"\n[yellow]{review.Count} broad inbound-allow rule{(review.Count == 1 ? "" : "s")} worth a look:[/]");
            foreach (var r in review)
                AnsiConsole.MarkupLine($"  [grey]-[/] {Markup.Escape(r.DisplayName)}  ({Markup.Escape(r.Protocol)} {Markup.Escape(r.LocalPorts)})");
        }

        if (!a.Has("--all"))
        {
            AnsiConsole.MarkupLine($"\n[grey]{rules.Count} rules total. Add --all to list them, or use the Firewall page.[/]");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Dir"); table.AddColumn("Action"); table.AddColumn("Enabled"); table.AddColumn("Name"); table.AddColumn("Program");
        foreach (var r in rules)   // --all means all: this stopped at 400 without saying so
            table.AddRow(r.Direction == FwDirection.In ? "in" : "out",
                r.Action == FwAction.Allow ? "allow" : "block",
                r.Enabled ? "yes" : "no",
                Markup.Escape(r.DisplayName.Length > 40 ? r.DisplayName[..39] + "…" : r.DisplayName),
                Markup.Escape(string.IsNullOrEmpty(r.Program) ? "-" : System.IO.Path.GetFileName(r.Program)));
        AnsiConsole.Write(table);
        return 0;
    }
}

internal static class EventsCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--24h", "--7d", "--30d", "--warnings", "--json"]);
        // "--24h --30d" used to silently mean 30 days.
        a.OneOf("--24h", "--7d", "--30d");
        if (Cli.Check(a, "powerx events [--24h | --7d | --30d] [--warnings] [--json]") is { } bad) return bad;
        var window = a.Has("--30d") ? TimeSpan.FromDays(30)
            : a.Has("--24h") ? TimeSpan.FromHours(24) : TimeSpan.FromDays(7);
        bool warnings = a.Has("--warnings");

        var reading = EventLogBrowser.ReadWithGaps(window, warnings);
        var groups = reading.Groups;
        if (reading.Note is { } missing) Cli.Err.MarkupLineInterpolated($"[yellow]{missing}[/]");
        if (a.Has("--json"))
        {
            int code = Cli.Json(CliJson.Events(window, warnings, groups, reading.Unreadable, reading.Capped));
            // As without --json: an empty list from logs nobody could read is not a success.
            return groups.Count == 0 && reading.Note is not null ? ExitCodes.Failed : code;
        }
        if (groups.Count == 0)
        {
            if (reading.Note is not null) return ExitCodes.Failed;
            AnsiConsole.MarkupLine("[green]Nothing logged in this window.[/]");
            return 0;
        }
        foreach (var g in groups.Take(40))
        {
            string lvl = g.Level switch
            {
                EventLevel2.Critical => "[red]CRIT[/]",
                EventLevel2.Error => "[red]ERR [/]",
                _ => "[yellow]WARN[/]",
            };
            AnsiConsole.MarkupLine($"{lvl} [grey]x{g.Count,-4}[/] {Markup.Escape(g.Provider)} [grey]id {g.EventId} ({Markup.Escape(g.Log)})[/]");
            string note = g.Explanation ?? g.SampleMessage;
            if (!string.IsNullOrWhiteSpace(note))
                AnsiConsole.MarkupLine($"      [grey]{Markup.Escape(note.Length > 160 ? note[..159] + "…" : note)}[/]");
        }
        Cli.CapNote(40, groups.Count, "Add --json for all of them.");
        return 0;
    }
}

internal static class ConfigCommand
{
    public static int Run(string[] args)
    {
        const string usage = "powerx config export [path]  |  powerx config import <path> [--apply] [--include-security-tradeoffs]";
        string sub = Cli.Sub(args);
        if (sub == "export")
        {
            // "config export --force" used to write a file literally named "--force".
            var a = CliArgs.Parse(args[1..], maxPositionals: 1);
            if (Cli.Check(a, "powerx config export [path]") is { } bad) return bad;
            string path = a.Positionals.Count > 0 ? a.Positionals[0] : $"powerx-setup-{DateTime.Now:yyyy-MM-dd}.json";
            var bundle = ConfigBundleService.Export();
            try
            {
                SafeFile.ReplaceText(path, ConfigBundleService.ToJson(bundle));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Cli.Err.MarkupLineInterpolated($"[red]Could not write {path}:[/] {ex.Message}");
                return ExitCodes.Failed;
            }
            AnsiConsole.MarkupLine($"[green]Exported[/] {bundle.AppliedTweaks.Count} tweak{(bundle.AppliedTweaks.Count == 1 ? "" : "s")} to {Markup.Escape(path)}");
            return 0;
        }
        if (sub == "import")
        {
            var a = CliArgs.Parse(args[1..], flags: ["--apply", "--include-security-tradeoffs"], maxPositionals: 1);
            if (Cli.Check(a, "powerx config import <path> [--apply] [--include-security-tradeoffs]") is { } bad) return bad;
            if (a.Positionals.Count == 0) return Cli.Usage("which file? Give the path of a setup file", "powerx config import <path> [--apply] [--include-security-tradeoffs]");
            string file = a.Positionals[0];
            if (!File.Exists(file)) { Cli.Err.MarkupLineInterpolated($"[red]File not found:[/] {file}"); return ExitCodes.Failed; }
            var bundle = ConfigBundleService.FromJson(File.ReadAllText(file));
            if (bundle is null) { Cli.Err.MarkupLineInterpolated($"[red]Not a PowerX setup file:[/] {file}"); return ExitCodes.Failed; }

            var plan = ConfigBundleService.Plan(bundle, []);
            if (bundle.RemovedApps.Count > 0)
                AnsiConsole.MarkupLine("[yellow]Only tweaks are imported. Review app removals on the Debloat page in PowerX.[/]");
            // Tweaks that lower a security protection or are hard to undo are never applied by a
            // plain --apply: a setup file can come from anyone, so they need their own flag.
            bool includeRisky = a.Has("--include-security-tradeoffs");
            AnsiConsole.MarkupLine($"[teal]Would apply[/] {plan.TweaksToApply.Count} tweak{(plan.TweaksToApply.Count == 1 ? "" : "s")}; {plan.TweaksAlreadyApplied.Count} already applied.");
            foreach (var t in plan.TweaksToApply) AnsiConsole.MarkupLine($"  [green]+[/] {Markup.Escape(t.Label)}");
            if (plan.RiskyTweaks.Count > 0)
            {
                AnsiConsole.MarkupLine(includeRisky
                    ? $"[red]Would also apply[/] {plan.RiskyTweaks.Count} that lower a security protection or are hard to undo (--include-security-tradeoffs):"
                    : $"[yellow]Skipping[/] {plan.RiskyTweaks.Count} that lower a security protection or are hard to undo (add --include-security-tradeoffs to apply them):");
                foreach (var t in plan.RiskyTweaks) AnsiConsole.MarkupLine($"  [red]![/] {Markup.Escape(t.Label)}");
            }
            foreach (var w in plan.Warnings) AnsiConsole.MarkupLine($"  [yellow]{Markup.Escape(w)}[/]");

            if (!a.Has("--apply"))
            {
                AnsiConsole.MarkupLine("[grey]Add --apply to apply the tweaks.[/]");
                return 0;
            }
            var result = ConfigBundleService.ApplyTweaks(plan, includeRisky);
            // A count alone does not say what was left undone, or why.
            foreach (var r in result.Records.Where(r => !r.Success))
                Cli.Err.MarkupLineInterpolated($"  [red]failed:[/] {r.TweakName}: {r.Message}");
            AnsiConsole.MarkupLine($"[green]{result.Succeeded} applied[/], {result.AlreadyConfigured} already set, {result.Failed} failed.");
            return result.Failed > 0 ? 1 : 0;
        }

        return Cli.Usage(args.Length == 0 ? null : $"unknown subcommand '{args[0]}'", usage);
    }
}
