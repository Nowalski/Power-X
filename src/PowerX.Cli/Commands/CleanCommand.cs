using System.Text.Json;
using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

/// <summary>
/// <c>powerx clean</c>: size the cleanup locations (grouped, with safety labels), list the
/// catalogue, and clean a chosen set (or the Recommended set) with a dry run and a confirmation.
/// Report-only locations (Windows.old, hibernation file, System Restore, ...) are sized and
/// explained, never deleted.
/// </summary>
internal static class CleanCommand
{
    private const string Usage =
        "powerx clean [--group temporary|windows|apps|browsers|developer|diagnostics|review] [--list] [--json]"
        + "  |  powerx clean --run recommended|<id,id,...> [--dry-run] [--yes]";

    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--list", "--json", "--dry-run", "--yes"], options: ["--group", "--run"]);
        if (Cli.Check(a, Usage) is { } bad) return bad;
        CleanupGroup? group = null;
        if (a.Value("--group") is { } g)
        {
            group = CleanupInsights.ParseGroup(g);
            if (group is null) return Cli.Usage($"unknown group '{g}'", Usage);
        }
        bool json = a.Has("--json"), list = a.Has("--list");
        string? run = a.Value("--run");
        if (run is not null && list) return Cli.Usage("--run and --list cannot be used together", Usage);
        if (a.Has("--dry-run") && run is null) return Cli.Usage("--dry-run goes with --run", Usage);
        if (a.Has("--yes") && run is null) return Cli.Usage("--yes goes with --run", Usage);

        var targets = CleanupScanner.BuildTargets().Where(t => group is null || t.Group == group).ToList();
        if (list)
            return json ? Cli.Json(ToJson(targets, measured: false)) : PrintCatalogue(targets);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        if (run is not null)
        {
            var sel = CleanupInsights.Select(targets, run);
            if (sel.Unknown.Count > 0) return Cli.Usage($"no cleanup location '{sel.Unknown[0]}'" + (group is null ? "" : " in that group") + " (see powerx clean --list)", Usage);
            if (sel.ReportOnly.Count > 0) return Cli.Usage($"'{sel.ReportOnly[0]}' is report-only; PowerX does not delete it (see its description in powerx clean --list)", Usage);
            targets = sel.Picked.ToList();
        }

        Scan(targets, json, cts.Token);
        if (cts.IsCancellationRequested) return ExitCodes.Cancelled;
        if (run is null)
        {
            if (json) return Cli.Json(ToJson(targets, measured: true));
            PrintScan(targets);
            return ExitCodes.Ok;
        }
        // A location that was skipped measures as 0 and drops out below; without this it read as
        // "Nothing to clean".
        if (!json)
            foreach (var t in targets.Where(t => t.Skipped && t.SizeBytes == 0))
                AnsiConsole.MarkupLineInterpolated($"[yellow]{t.Name}:[/] {t.SkipReason}");
        var skipped = targets.Where(t => t.Skipped && t.SizeBytes == 0).ToList();
        return Clean(targets.Where(t => t.SizeBytes > 0).ToList(), skipped, a.Has("--dry-run"), a.Has("--yes"), json, cts.Token);
    }

    private static void Scan(List<CleanupTarget> targets, bool quiet, CancellationToken ct)
    {
        var work = CleanupScanner.MeasureAllAsync(targets, ct: ct);
        if (quiet || Console.IsOutputRedirected) { work.GetAwaiter().GetResult(); return; }
        AnsiConsole.Status().Start($"Scanning {targets.Count} cleanup locations…", _ => work.GetAwaiter().GetResult());
    }

    private static string SizeText(CleanupTarget t) =>
        t.Id == "winsxs" ? "[grey]analyze in app[/]"
        : t.Skipped && t.SizeBytes == 0 ? "[yellow]skipped[/]"
        : t.SizeBytes == 0 ? "[grey]empty[/]"
        : Format.Bytes((ulong)t.SizeBytes);

    private static void PrintScan(List<CleanupTarget> targets)
    {
        bool elevated = PrivilegeCheck.IsElevated();
        foreach (var grp in targets.GroupBy(t => t.Group).OrderBy(x => x.Key))
        {
            long total = grp.Where(t => !t.ReportOnly).Sum(t => t.SizeBytes);
            var table = new Table().Border(TableBorder.Rounded)
                .Title($"[bold]{Markup.Escape(CleanupInsights.GroupName(grp.Key))}[/]" + (total > 0 ? $" [grey]{Format.Bytes((ulong)total)}[/]" : ""));
            table.AddColumn("id"); table.AddColumn("location");
            table.AddColumn(new TableColumn("files").RightAligned()); table.AddColumn(new TableColumn("size").RightAligned());
            table.AddColumn("safety"); table.AddColumn("rec.");
            foreach (var t in grp)
            {
                string name = Markup.Escape(t.Name)
                    + (t.NeedsAdmin && !elevated ? " [yellow](admin)[/]" : "")
                    + (t.Detail is { } d ? $"\n[grey]{Markup.Escape(d)}[/]" : "")
                    + (t.ReportOnly && t.Action is { } act ? $"\n[grey]{Markup.Escape(ActionHint(act))}[/]" : "");
                table.AddRow($"[grey]{t.Id}[/]", name, t.FileCount > 0 ? t.FileCount.ToString("N0") : "", SizeText(t),
                    Markup.Escape(CleanupInsights.SafetyLabel(t.Safety)), t.RecommendedDefault && !t.ReportOnly ? "[green]✓[/]" : "");
            }
            AnsiConsole.Write(table);
        }
        long all = targets.Where(t => !t.ReportOnly).Sum(t => t.SizeBytes);
        long rec = targets.Where(t => t.RecommendedDefault && !t.ReportOnly).Sum(t => t.SizeBytes);
        AnsiConsole.MarkupLineInterpolated($"[grey]Reclaimable:[/] {Format.Bytes((ulong)all)}   [grey]Recommended:[/] {Format.Bytes((ulong)rec)}");
        if (!elevated && targets.Any(t => t.NeedsAdmin))
            AnsiConsole.MarkupLine("[yellow]Not elevated:[/] locations marked (admin) may be under-counted and cannot be cleaned from this prompt.");
        AnsiConsole.MarkupLine("[grey]Clean with: powerx clean --run recommended  (or --run id,id; add --dry-run to preview)[/]");
    }

    private static string ActionHint(CleanupAction a) => a.Kind switch
    {
        CleanupActionKind.CopyCommand => "Command: " + a.Target,
        CleanupActionKind.Tool => "Tool: " + Path.GetFileName(a.Target) + (a.Arguments is { } x ? " " + x : ""),
        CleanupActionKind.Settings => "Settings: " + a.Target,
        CleanupActionKind.Folder => "Folder: " + a.Target,
        _ => "Component store: powerx repair, or the Cleanup page",
    };

    private static int PrintCatalogue(List<CleanupTarget> targets)
    {
        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("id"); table.AddColumn("group"); table.AddColumn("safety"); table.AddColumn("admin");
        table.AddColumn("rec."); table.AddColumn("what it deletes");
        foreach (var t in targets.OrderBy(t => t.Group))
            table.AddRow($"[grey]{t.Id}[/]", CleanupInsights.GroupKey(t.Group), Markup.Escape(CleanupInsights.SafetyLabel(t.Safety)),
                t.NeedsAdmin ? "yes" : "", t.RecommendedDefault && !t.ReportOnly ? "[green]✓[/]" : "",
                $"[bold]{Markup.Escape(t.Name)}[/]\n{Markup.Escape(t.Description)}");
        AnsiConsole.Write(table);
        return ExitCodes.Ok;
    }

    private static int Clean(List<CleanupTarget> picked, List<CleanupTarget> skipped, bool dryRun, bool yes, bool json, CancellationToken ct)
    {
        long total = picked.Sum(t => t.SizeBytes);
        if (picked.Count == 0)
        {
            if (json) return Cli.Json(RunJson(null, picked, skipped, dryRun));
            AnsiConsole.MarkupLine(skipped.Count == 0
                ? "[green]Nothing to clean in those locations.[/]" : "Nothing else to clean in those locations.");
            return ExitCodes.Ok;
        }
        if (!json)
        {
            foreach (var t in picked)
                AnsiConsole.MarkupLineInterpolated($"  {t.Name,-44} {Format.Bytes((ulong)t.SizeBytes),10}  [grey]{CleanupInsights.SafetyLabel(t.Safety)}[/]");
            AnsiConsole.MarkupLineInterpolated($"[bold]About {Format.Bytes((ulong)total)} in {picked.Count} location(s).[/] Files in use and files changed in the last 24 hours (temp) are left alone.");
            if (picked.Any(t => t.Safety == CleanupSafety.KeepUntilDiagnosed))
                AnsiConsole.MarkupLine("[yellow]This includes crash dumps or logs; Crash insights cannot explain a past crash once they are gone.[/]");
            if (picked.Any(t => t.Safety == CleanupSafety.CheckFirst))
                AnsiConsole.MarkupLine("[yellow]Windows upgrade leftovers: do not clean while an update is downloading or waiting for a restart.[/]");
            if (!PrivilegeCheck.IsElevated() && picked.Any(t => t.NeedsAdmin))
                AnsiConsole.MarkupLine("[yellow]Not elevated:[/] most files in the (admin) locations will be counted as protected and kept.");
        }
        if (dryRun)
        {
            if (json) return Cli.Json(RunJson(null, picked, skipped, dryRun: true));
            AnsiConsole.MarkupLine("[grey](dry-run; nothing was deleted)[/]");
            return ExitCodes.Ok;
        }
        if (!yes)
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected || json)
            {
                Cli.Err.MarkupLine("[yellow]This deletes files and needs confirmation. In scripts, check with --dry-run and pass --yes.[/]");
                return ExitCodes.Failed;
            }
            // Ctrl+C is caught (to stop a scan or clean tidily), so the prompt has to watch for it
            // too: Confirm() kept waiting for an answer as if nothing had been pressed.
            bool confirmed;
            try
            {
                confirmed = new ConfirmationPrompt("Delete these files permanently?") { DefaultValue = false }
                    .ShowAsync(AnsiConsole.Console, ct).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                AnsiConsole.MarkupLine("\n[grey]Stopped. Nothing was deleted.[/]");
                return ExitCodes.Cancelled;
            }
            if (!confirmed)
            {
                AnsiConsole.MarkupLine("[grey]Cancelled. Nothing was deleted.[/]");
                return ExitCodes.Ok;
            }
        }

        var items = new List<CleanupRunItem>();
        long? freeBefore = CleanupInsights.SystemDriveSpace()?.FreeBytes;
        foreach (var t in picked)
        {
            if (ct.IsCancellationRequested) break;
            long estimate = t.SizeBytes;
            var r = CleanupScanner.Clean(t, null, ct);
            items.Add(CleanupRunItem.From(t, estimate, r));
            if (!json)
            {
                string kept = r.Failed > 0 ? $", {r.Failed} kept" : "";
                if (t.SkipReason is { } why)
                    AnsiConsole.MarkupLineInterpolated($"  [yellow]![/] {t.Name}: freed {Format.Bytes((ulong)r.Freed)}{kept}. {why}");
                else
                    AnsiConsole.MarkupLineInterpolated($"  [green]✓[/] {t.Name}: freed {Format.Bytes((ulong)r.Freed)}{kept}");
            }
        }
        var run = new CleanupRun
        {
            When = DateTimeOffset.Now, Cancelled = ct.IsCancellationRequested, Items = items,
            FreeBefore = freeBefore, FreeAfter = CleanupInsights.SystemDriveSpace()?.FreeBytes,
        };
        CleanupInsights.Record(run);
        if (json) Cli.Json(RunJson(run, picked, skipped, dryRun: false));
        else AnsiConsole.MarkupLineInterpolated($"[bold]{(run.Cancelled ? "Stopped." : "Done.")}[/] {run.Summary()}");
        return run.Cancelled ? ExitCodes.Cancelled : ExitCodes.Ok;
    }

    private static void WriteTarget(Utf8JsonWriter w, CleanupTarget t, bool measured)
    {
        w.WriteStartObject();
        w.WriteString("id", t.Id);
        w.WriteString("name", t.Name);
        w.WriteString("group", CleanupInsights.GroupKey(t.Group));
        w.WriteString("safety", JsonNamingPolicy.CamelCase.ConvertName(t.Safety.ToString()));
        w.WriteString("safetyLabel", CleanupInsights.SafetyLabel(t.Safety));
        w.WriteBoolean("recommended", t.RecommendedDefault && !t.ReportOnly);
        w.WriteBoolean("reportOnly", t.ReportOnly);
        w.WriteBoolean("needsAdmin", t.NeedsAdmin);
        w.WriteString("description", t.Description);
        if (measured)
        {
            w.WriteNumber("sizeBytes", t.SizeBytes);
            w.WriteNumber("files", t.FileCount);
            w.WriteNumber("recentKept", t.RecentKept);
            w.WriteString("detail", t.Detail);
            w.WriteString("skipped", t.SkipReason);
        }
        if (t.Action is { } a)
        {
            w.WriteStartObject("action");
            w.WriteString("label", a.Label);
            w.WriteString("kind", JsonNamingPolicy.CamelCase.ConvertName(a.Kind.ToString()));
            w.WriteString("target", a.Target);
            w.WriteString("arguments", a.Arguments);
            w.WriteEndObject();
        }
        else w.WriteNull("action");
        w.WriteStartArray("paths");
        foreach (var p in t.Paths) w.WriteStringValue(p);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static string ToJson(List<CleanupTarget> targets, bool measured) => CliJson.Write(w =>
    {
        w.WriteStartObject();
        if (measured)
        {
            w.WriteNumber("reclaimableBytes", targets.Where(t => !t.ReportOnly).Sum(t => t.SizeBytes));
            w.WriteNumber("recommendedBytes", targets.Where(t => t.RecommendedDefault && !t.ReportOnly).Sum(t => t.SizeBytes));
        }
        w.WriteStartArray("locations");
        foreach (var t in targets) WriteTarget(w, t, measured);
        w.WriteEndArray();
        w.WriteEndObject();
    });

    private static string RunJson(CleanupRun? run, List<CleanupTarget> picked, List<CleanupTarget> skipped, bool dryRun) => CliJson.Write(w =>
    {
        w.WriteStartObject();
        w.WriteBoolean("dryRun", dryRun);
        w.WriteNumber("estimatedBytes", picked.Sum(t => t.SizeBytes));
        // Locations that were asked for but not looked into (their program is open, say). Without
        // them a script read "nothing there".
        w.WriteStartArray("skippedLocations");
        foreach (var t in skipped)
        {
            w.WriteStartObject();
            w.WriteString("id", t.Id);
            w.WriteString("reason", t.SkipReason);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (run is not null)
        {
            w.WriteBoolean("cancelled", run.Cancelled);
            w.WriteNumber("freedBytes", run.FreedBytes);
            w.WriteNumber("deleted", run.Deleted);
            w.WriteNumber("failed", run.Failed);
            w.WriteNumber("inUse", run.InUse);
            w.WriteNumber("keptRecent", run.KeptRecent);
            w.WriteStartArray("items");
            foreach (var i in run.Items)
            {
                w.WriteStartObject();
                w.WriteString("id", i.Id);
                w.WriteNumber("estimatedBytes", i.EstimatedBytes);
                w.WriteNumber("freedBytes", i.FreedBytes);
                w.WriteNumber("deleted", i.Deleted);
                w.WriteNumber("failed", i.Failed);
                w.WriteNumber("inUse", i.InUse);
                w.WriteNumber("keptRecent", i.KeptRecent);
                w.WriteString("skipped", i.SkipReason);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else
        {
            w.WriteStartArray("locations");
            foreach (var t in picked) WriteTarget(w, t, measured: true);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    });
}
