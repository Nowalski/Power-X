using PowerX.Core.Diagnostics;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class ProfileCommand
{
    private static TweakEngine BuildEngine() => new(TweakCatalog.Default);

    public static int Run(string[] args)
    {
        const string usage = "powerx profile list|show|apply ...";
        if (args.Length == 0) return Cli.Usage(null, usage);
        var rest = args[1..];
        return Cli.Sub(args) switch
        {
            "list" => Cli.Check(CliArgs.Parse(rest), "powerx profile list") ?? List(),
            "show" => Show(rest),
            "apply" => Apply(rest),
            _ => Cli.Usage($"unknown subcommand '{args[0]}'", usage),
        };
    }

    private static int List()
    {
        var table = new Table().Border(TableBorder.Rounded).Fill();
        table.AddColumn("ID");
        table.AddColumn("Name");
        table.AddColumn("Tone");
        table.AddColumn("Tweaks");
        table.AddColumn("Description");
        foreach (var p in Profiles.All)
            table.AddRow(
                $"[grey]{p.Id}[/]",
                Markup.Escape(p.Name),
                p.Tone.ToString(),
                p.Tone == ProfileTone.Restore ? "—" : p.TweakIds.Count.ToString(),
                Markup.Escape(p.Description));
        AnsiConsole.Write(table);
        return 0;
    }

    private static int Show(string[] args)
    {
        const string usage = "powerx profile show <id>";
        var a = CliArgs.Parse(args, maxPositionals: 1);
        if (Cli.Check(a, usage) is { } bad) return bad;
        if (a.Positionals.Count == 0) return Cli.Usage("which profile? Give its id (see powerx profile list)", usage);
        var p = FindProfile(a.Positionals[0]);
        if (p is null) { Cli.Err.MarkupLineInterpolated($"[red]no such profile:[/] {a.Positionals[0]}"); return ExitCodes.Failed; }
        var engine = BuildEngine();

        AnsiConsole.Write(new Panel(Markup.Escape(p.Description)).Header($"[teal]{Markup.Escape(p.Name)}[/]").Border(BoxBorder.Rounded));
        if (p.Tone == ProfileTone.Restore)
        {
            AnsiConsole.MarkupLine("[grey]Reverts every tweak PowerX has applied that is still on, as recorded in the change history.[/]");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Tweak");
        table.AddColumn("State");
        foreach (var id in p.TweakIds)
        {
            var s = engine.GetStatus(id);
            table.AddRow(Markup.Escape(s.Definition.Name), s.State.ToString());
        }
        AnsiConsole.Write(table);
        return 0;
    }

    private static int Apply(string[] args)
    {
        const string usage = "powerx profile apply <id> [--dry-run] [--yes] [--restore-point]";
        var a = CliArgs.Parse(args, flags: ["--dry-run", "--yes", "--restore-point"], maxPositionals: 1);
        if (Cli.Check(a, usage) is { } bad) return bad;
        if (a.Positionals.Count == 0) return Cli.Usage("which profile? Give its id (see powerx profile list)", usage);
        var p = FindProfile(a.Positionals[0]);
        if (p is null) { Cli.Err.MarkupLineInterpolated($"[red]no such profile:[/] {a.Positionals[0]}"); return ExitCodes.Failed; }

        bool dryRun = a.Has("--dry-run");
        bool assumeYes = a.Has("--yes");
        bool restore = p.Tone == ProfileTone.Restore;
        var detected = TweakContext.Detect();
        var engine = BuildEngine();
        var action = restore ? ChangeAction.Revert : ChangeAction.Apply;

        // Restore undoes only what PowerX applied (from the change history), not every tweak that
        // happens to read as Applied: one Windows or a policy already set is not PowerX's to undo.
        IReadOnlyList<string> ids = restore ? engine.RestoreTargets(detected) : p.TweakIds;
        // Every built-in profile has a tweak that only Windows 11 knows. On Windows 10 its preview
        // failed, and that stopped the whole profile.
        (ids, var skipped) = engine.SplitByBuild(ids, detected);

        if (ids.Count == 0)
        {
            AnsiConsole.MarkupLine(restore
                ? "[grey]Nothing to restore: no tweak PowerX applied is still on.[/]"
                : skipped.Count > 0 ? "[grey]Nothing in this profile applies to this version of Windows.[/]"
                : "[grey]Profile has no tweaks.[/]");
            return 0;
        }

        AnsiConsole.MarkupLine($"[bold]Preview: {Markup.Escape(p.Name)}[/]");
        var preview = engine.ApplyMany(ids, action, detected with { DryRun = true });
        foreach (var r in preview.Records)
        {
            var change = r.PreviousState == r.ResultingState
                ? $"[yellow]already configured[/] ({r.ResultingState})"
                : $"[green]{r.PreviousState} -> {r.ResultingState}[/]";
            var mark = r.Success ? change : $"[red]failed:[/] {Markup.Escape(r.Message ?? "")}";
            AnsiConsole.MarkupLine($"  {Markup.Escape(r.TweakName)}: {mark}");
        }
        foreach (var id in skipped)
            AnsiConsole.MarkupLine($"  {Markup.Escape(engine.Find(id)!.Name)}: [grey]skipped, not available on this version of Windows[/]");
        AnsiConsole.MarkupLine($"\n[teal]{preview.Succeeded} would change[/], {preview.AlreadyConfigured} already set, " +
                               (preview.Failed > 0 ? $"[red]{preview.Failed} failed[/]" : "0 failed"));
        if (preview.Failed > 0)
        {
            AnsiConsole.MarkupLine("[red]The preview could not be completed, so nothing was changed.[/]");
            return 1;
        }
        // A dry run previews admin-only tweaks even without elevation, so the preview above can
        // show "0 failed" for changes the real run would refuse. Stop here instead of applying
        // the per-user half of the profile and failing the rest.
        if (!detected.IsElevated)
        {
            int needAdmin = preview.Records.Count(r => r.Success && r.PreviousState != r.ResultingState
                && engine.Find(r.TweakId)?.Privilege == PrivilegeLevel.Administrator);
            if (needAdmin > 0)
            {
                AnsiConsole.MarkupLine($"[yellow]{needAdmin} of these change{(needAdmin == 1 ? "s" : "")} machine-wide settings and need administrator rights.[/] Run this from an elevated prompt.");
                if (!dryRun)
                {
                    AnsiConsole.MarkupLine("[grey]Nothing was changed.[/]");
                    return 1;
                }
            }
        }
        if (dryRun)
        {
            AnsiConsole.MarkupLine("[grey](dry-run; no changes made)[/]");
            return 0;
        }

        if (!assumeYes)
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                Cli.Err.MarkupLine("[yellow]This command needs confirmation. In scripts, review the plan and pass --yes to apply it.[/]");
                return 1;
            }
            if (!AnsiConsole.Confirm($"Apply the {Markup.Escape(p.Name)} profile?", defaultValue: false))
            {
                AnsiConsole.MarkupLine("[grey]Cancelled. Nothing was changed.[/]");
                return 0;
            }
        }

        if (a.Has("--restore-point"))
        {
            var rp = SystemRestore.Create($"PowerX before {p.Name}");
            AnsiConsole.MarkupLine(rp.Success
                ? "[green]restore point created[/]" + (rp.Message is { } more ? $" [grey]{Markup.Escape(more)}[/]" : "")
                : $"[yellow]restore point skipped:[/] {Markup.Escape(rp.Message ?? "")}");
        }

        var result = engine.ApplyMany(ids, action, detected);
        foreach (var r in result.Records)
        {
            var change = r.PreviousState == r.ResultingState
                ? $"[yellow]no change[/] ({r.ResultingState})"
                : $"[green]{r.PreviousState} → {r.ResultingState}[/]";
            var mark = r.Success ? change : $"[red]failed:[/] {Markup.Escape(r.Message ?? "")}";
            AnsiConsole.MarkupLine($"  {Markup.Escape(r.TweakName)}: {mark}");
        }

        AnsiConsole.MarkupLine($"\n[teal]{result.Succeeded} changed[/], {result.AlreadyConfigured} already set, " +
                               (result.Failed > 0 ? $"[red]{result.Failed} failed[/]" : "0 failed") +
                               (dryRun ? "  [grey](dry-run)[/]" : ""));
        if (result.Restart.Any)
        {
            var scopes = new List<string>();
            if (result.Restart.Explorer) scopes.Add("Explorer restart");
            if (result.Restart.SignOut) scopes.Add("sign out");
            if (result.Restart.Reboot) scopes.Add("reboot");
            if (result.Restart.Application) scopes.Add("restart of the affected app");
            AnsiConsole.MarkupLine($"[yellow]to take full effect:[/] {string.Join(", ", scopes)}");
        }
        return result.Failed > 0 ? 1 : 0;
    }

    /// <summary>A profile by id, ignoring case ("Privacy" finds "privacy").</summary>
    private static OptimizationProfile? FindProfile(string id) =>
        Profiles.Get(id) ?? Profiles.All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}
