using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class TweakCommand
{
    private static TweakEngine BuildEngine() => new(TweakCatalog.Default);

    /// <summary>A tweak by id, ignoring case, as every other name on the command line is.</summary>
    private static TweakDefinition? FindTweak(TweakEngine engine, string id) =>
        engine.Find(id) ?? engine.Catalog.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args)
    {
        const string usage = "powerx tweak list|show|apply|revert ...";
        if (args.Length == 0) return Cli.Usage(null, usage);
        var engine = BuildEngine();
        var rest = args[1..];
        return Cli.Sub(args) switch
        {
            "list" => List(engine, rest),
            "docs" => Cli.Check(CliArgs.Parse(rest), "powerx tweak docs") ?? Docs(engine),
            "show" => Show(engine, rest),
            "apply" => Execute(engine, rest, ChangeAction.Apply),
            "revert" => Execute(engine, rest, ChangeAction.Revert),
            _ => Cli.Usage($"unknown subcommand '{args[0]}'", usage),
        };
    }

    private static int List(TweakEngine engine, string[] args)
    {
        const string usage = "powerx tweak list [--category X] [--recommended]";
        var a = CliArgs.Parse(args, flags: ["--recommended"], options: ["--category"]);
        if (Cli.Check(a, usage) is { } bad) return bad;
        string? category = a.Value("--category");
        bool recommendedOnly = a.Has("--recommended");
        // A misspelt category used to print an empty table, which reads as "no tweaks".
        var categories = engine.Catalog.Select(t => t.Category).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (category is not null && !categories.Contains(category, StringComparer.OrdinalIgnoreCase))
            return Cli.Usage($"no tweak category '{category}'; categories: {string.Join(", ", categories)}", usage);
        var ctx = TweakContext.Detect();

        var table = new Table().Border(TableBorder.Rounded).Expand();
        table.AddColumn("ID");
        table.AddColumn("Name");
        table.AddColumn("Category");
        table.AddColumn("Risk");
        table.AddColumn("State");
        table.AddColumn("Rec");

        foreach (var s in engine.GetAllStatus(ctx).OrderBy(s => s.Definition.Category).ThenBy(s => s.Definition.Id))
        {
            var d = s.Definition;
            if (category is not null && !d.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) continue;
            if (recommendedOnly && !d.Recommended) continue;
            table.AddRow(
                $"[grey]{d.Id}[/]",
                Markup.Escape(d.Name),
                d.Category,
                RiskMarkup(d.Risk),
                StateMarkup(s.State),
                d.Recommended ? "[green]✓[/]" : "");
        }
        AnsiConsole.Write(table);
        if (!ctx.IsElevated)
        {
            // Machine-wide (HKLM policy) tweaks refuse to apply without elevation, so say how many.
            int admin = engine.Catalog.Count(t => t.Privilege == PrivilegeLevel.Administrator);
            AnsiConsole.MarkupLine(admin == 0
                ? "[grey]All current tweaks are per-user (HKCU) and need no elevation.[/]"
                : $"[grey]{admin} tweak{(admin == 1 ? "" : "s")} change machine-wide settings and need an elevated prompt to apply or revert; the rest are per-user.[/]");
        }
        return 0;
    }

    private static int Show(TweakEngine engine, string[] args)
    {
        const string usage = "powerx tweak show <id>";
        var a = CliArgs.Parse(args, maxPositionals: 1);
        if (Cli.Check(a, usage) is { } bad) return bad;
        if (a.Positionals.Count == 0) return Cli.Usage("which tweak? Give its id (see powerx tweak list)", usage);
        string wanted = a.Positionals[0];
        var status = FindTweak(engine, wanted) is { } def ? engine.GetStatus(def.Id) : null;
        if (status is null) { Cli.Err.MarkupLineInterpolated($"[red]no such tweak:[/] {wanted}"); return ExitCodes.Failed; }
        var d = status.Definition;

        var g = new Grid();
        g.AddColumn(new GridColumn().PadRight(2));
        g.AddColumn();
        g.AddRow("[grey]ID[/]", d.Id);
        g.AddRow("[grey]Category[/]", d.Category);
        g.AddRow("[grey]Risk[/]", RiskMarkup(d.Risk));
        g.AddRow("[grey]Recommended[/]", d.Recommended ? "[green]yes[/]" : "no");
        g.AddRow("[grey]Restart[/]", d.Restart == RestartScope.None ? "none" : d.Restart.Label());
        g.AddRow("[grey]State[/]", StateMarkup(status.State));
        g.AddRow("[grey]What it does[/]", Markup.Escape(d.WhatItDoes));
        g.AddRow("[grey]Why[/]", Markup.Escape(d.WhyYouMightWant));
        g.AddRow("[grey]Downside[/]", Markup.Escape(d.Downside));
        if (d.MinBuild > 0 || d.MaxBuild > 0)
            g.AddRow("[grey]Builds[/]", $"{(d.MinBuild > 0 ? d.MinBuild : 0)} to {(d.MaxBuild > 0 ? d.MaxBuild : "latest")}");
        foreach (var e in d.Sources)
            g.AddRow("[grey]Source[/]", Markup.Escape(e.Summary) + (e.Url is null ? "" : $"  [blue]{e.Url}[/]"));

        AnsiConsole.Write(new Panel(g).Header($"[teal]{Markup.Escape(d.Name)}[/]").Border(BoxBorder.Rounded));
        return 0;
    }

    private static int Execute(TweakEngine engine, string[] args, ChangeAction action)
    {
        string usage = $"powerx tweak {action.ToString().ToLowerInvariant()} <id> [--dry-run]";
        var a = CliArgs.Parse(args, flags: ["--dry-run"], maxPositionals: 1);
        if (Cli.Check(a, usage) is { } bad) return bad;
        if (a.Positionals.Count == 0) return Cli.Usage("which tweak? Give its id (see powerx tweak list)", usage);
        var def = FindTweak(engine, a.Positionals[0]);
        if (def is null) { Cli.Err.MarkupLineInterpolated($"[red]no such tweak:[/] {a.Positionals[0]}"); return ExitCodes.Failed; }

        bool dryRun = a.Has("--dry-run");
        var ctx = TweakContext.Detect() with { DryRun = dryRun };

        var rec = engine.Execute(def.Id, action, ctx);
        var verb = action == ChangeAction.Apply ? "Apply" : "Revert";
        string id = Markup.Escape(def.Id);
        if (rec.Success)
        {
            string change = rec.PreviousState == rec.ResultingState
                ? $"[yellow]no change[/] (already {rec.ResultingState})"
                : $"[green]{rec.PreviousState} → {rec.ResultingState}[/]";
            string suffix = dryRun ? "  [grey](dry-run)[/]" : "";
            AnsiConsole.MarkupLine($"{verb} {id}: {change}{suffix}");
            if (def.Restart != RestartScope.None && rec.PreviousState != rec.ResultingState)
                AnsiConsole.MarkupLine($"[yellow]restart required:[/] {def.Restart.Label()}");
            // A dry run skips the elevation check, so without this it promised a change that the
            // real run, from this same prompt, refuses.
            if (dryRun && !ctx.IsElevated && def.Privilege == PrivilegeLevel.Administrator && rec.PreviousState != rec.ResultingState)
                AnsiConsole.MarkupLine("[yellow]This tweak changes a machine-wide setting:[/] the real run needs an elevated prompt.");
            return 0;
        }

        AnsiConsole.MarkupLine($"[red]{verb} {id} failed:[/] {Markup.Escape(rec.Message ?? "")}");
        return ExitCodes.Failed;
    }

    /// <summary>Emit the tweak reference as Markdown (docs/TWEAK_CATALOG.md is generated from this).</summary>
    private static int Docs(TweakEngine engine)
    {
        var w = Console.Out;
        w.WriteLine("# Tweak catalog\n");
        w.WriteLine("> Generated from `TweakCatalog` by `powerx tweak docs`. Do not edit by hand.\n");
        foreach (var g in engine.Catalog.GroupBy(t => t.Category).OrderBy(g => g.Key))
        {
            w.WriteLine($"## {g.Key}\n");
            foreach (var d in g.OrderBy(t => t.Id))
            {
                w.WriteLine($"### `{d.Id}`: {d.Name}\n");
                w.WriteLine($"- **What it does:** {d.WhatItDoes}");
                w.WriteLine($"- **Why you might want it:** {d.WhyYouMightWant}");
                w.WriteLine($"- **Downside:** {d.Downside}");
                w.WriteLine($"- **Risk:** {d.Risk}{(d.Recommended ? " · **Recommended**" : "")}");
                w.WriteLine($"- **Restart:** {(d.Restart == RestartScope.None ? "none" : d.Restart.ToString())}");
                w.WriteLine($"- **Privilege:** {d.Privilege}");
                string builds = d.MinBuild == 0 && d.MaxBuild == 0
                    ? "all supported builds"
                    : $"{(d.MinBuild == 0 ? "≤" : d.MinBuild + " ≤")} build {(d.MaxBuild == 0 ? "" : "≤ " + d.MaxBuild)}".Trim();
                w.WriteLine($"- **Compatibility:** {builds}");
                foreach (var e in d.Sources)
                    w.WriteLine($"- **Source:** {e.Summary}{(e.Url is null ? "" : $" (<{e.Url}>)")}");
                w.WriteLine();
            }
        }
        return 0;
    }

    private static string RiskMarkup(TweakRisk r) => r switch
    {
        TweakRisk.Low => "[green]Low[/]",
        TweakRisk.Moderate => "[yellow]Moderate[/]",
        TweakRisk.Advanced => "[orange1]Advanced[/]",
        TweakRisk.SecurityTradeoff => "[red]Security trade-off[/]",
        TweakRisk.Destructive => "[red]Destructive[/]",
        _ => r.ToString(),
    };

    private static string StateMarkup(TweakState s) => s switch
    {
        TweakState.Applied => "[green]Applied[/]",
        TweakState.Default => "[grey]Default[/]",
        TweakState.Custom => "[yellow]Custom[/]",
        TweakState.NotApplicable => "[grey]n/a[/]",
        _ => "[grey]?[/]",
    };
}
