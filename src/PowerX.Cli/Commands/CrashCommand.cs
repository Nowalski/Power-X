using PowerX.Core.Diagnostics.Crash;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class CrashCommand
{
    private const int Cap = 60;

    public static int Run(string[] args)
    {
        const string usage = "powerx crashes [--since 7d|2w|48h] [--dumps] [--machine]  |  powerx crashes show <id> [--since ...]";
        var a = CliArgs.Parse(args, flags: ["--dumps", "--machine"], options: ["--since"], maxPositionals: 2);
        // "--since abc" or "--since" with no value used to mean 30 days without a word.
        int days = a.Days("--since", 30, 3650);
        if (Cli.Check(a, usage) is { } bad) return bad;
        string? showId = null;
        if (a.Positionals.Count > 0)
        {
            if (!a.Positionals[0].Equals("show", StringComparison.OrdinalIgnoreCase))
                return Cli.Usage($"unexpected argument '{a.Positionals[0]}'", usage);
            if (a.Positionals.Count < 2) return Cli.Usage("which crash? Give the id from the list", usage);
            showId = a.Positionals[1];
        }
        var window = TimeSpan.FromDays(days);
        bool dumps = a.Has("--dumps");
        bool machine = a.Has("--machine") || dumps;

        var opt = new CrashScanner.ScanOptions
        {
            Window = window,
            ReadDumps = dumps,
            IncludeMachineStore = machine,
            Max = Cap + 1,   // one more than is shown, to know that there are more
        };

        List<CrashInsight> all;
        IReadOnlyList<string> unreadable;
        try { var scan = CrashScanner.ScanWithGaps(opt); all = scan.Insights.ToList(); unreadable = scan.Unreadable; }
        catch (Exception ex)
        {
            Cli.Err.MarkupLineInterpolated($"[red]crash scan failed:[/] {ex.Message}");
            return ExitCodes.Failed;
        }
        // The machine-wide report store and the dump files are admin-only: say so rather than
        // let a short list read as "that is everything".
        if (machine && !PowerX.Core.Diagnostics.PrivilegeCheck.IsElevated())
            Cli.Err.MarkupLine("[yellow]Not elevated:[/] machine-wide crash reports and dump files need an administrator prompt, so some may be missing.");
        if (unreadable.Count > 0)
            Cli.Err.MarkupLineInterpolated($"[yellow]Could not read:[/] {string.Join(", ", unreadable)}. Crashes recorded there are missing below.");
        if (showId is not null)
        {
            var one = all.FirstOrDefault(i => i.Id.Equals(showId, StringComparison.OrdinalIgnoreCase));
            if (one is null) { Cli.Err.MarkupLine($"[yellow]No crash with id[/] {Markup.Escape(showId)} [yellow]in the last {window.Days} days.[/]"); return ExitCodes.Failed; }
            PrintDetail(one);
            return 0;
        }

        if (all.Count == 0)
        {
            if (unreadable.Count > 0) return ExitCodes.Failed;   // not a clean bill of health
            AnsiConsole.MarkupLineInterpolated($"[green]No crashes, hangs or bugchecks recorded in the last {window.Days} days.[/]");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("id"); table.AddColumn("when"); table.AddColumn("what");
        table.AddColumn("confidence"); table.AddColumn("likely cause");
        foreach (var i in all.Take(Cap))
            table.AddRow(
                $"[grey]{i.Id}[/]",
                i.When.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                Markup.Escape(Truncate(i.Subject, 34)) + KindTag(i.Kind),
                ConfColor(i.Confidence),
                Markup.Escape(Truncate(i.Culprit ?? (i.LikelyCauses.Count > 0 ? i.LikelyCauses[0] : "-"), 46)));
        AnsiConsole.Write(table);
        if (all.Count > Cap)
            AnsiConsole.MarkupLine($"[grey]Only the newest {Cap} are shown. Use a shorter --since to look at fewer days.[/]");
        AnsiConsole.MarkupLine("[grey]Details:[/] powerx crashes show <id>   ·   [grey]add[/] --dumps [grey](needs admin)[/]  --since 7d");
        return 0;
    }

    private static void PrintDetail(CrashInsight i)
    {
        AnsiConsole.MarkupLine($"\n[teal]{Markup.Escape(i.Subject)}[/]  [grey]{i.Kind} · {i.When.LocalDateTime:F}[/]");
        AnsiConsole.MarkupLine($"[grey]source:[/] {Markup.Escape(i.Source)}   [grey]confidence:[/] {ConfColor(i.Confidence)}");

        Section("Observed facts", i.Facts);
        Section(i.LikelyCauses.Count == 1 ? "Likely cause" : "Likely causes", i.LikelyCauses);
        Section("What you can try", i.Remediation);
        Section("Still missing", i.Missing);

        if (i.ArtifactPath is { } p)
            AnsiConsole.MarkupLine($"\n[grey]Report:[/] {Markup.Escape(p)}");
        AnsiConsole.MarkupLine("[grey]PowerX does not download symbols, open dumps in a debugger, or upload anything.[/]");
    }

    private static void Section(string title, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;
        AnsiConsole.MarkupLine($"\n[bold]{title}[/]");
        foreach (var l in lines)
            AnsiConsole.MarkupLine($"  {(l.StartsWith("  ") ? "" : "· ")}{Markup.Escape(l)}");
    }

    private static string KindTag(CrashKind k) => k switch
    {
        CrashKind.Bugcheck => " [red](BSOD)[/]",
        CrashKind.AppHang => " [yellow](hang)[/]",
        CrashKind.ManagedException => " [grey](.NET)[/]",
        _ => "",
    };

    private static string ConfColor(CrashConfidence c) => c switch
    {
        CrashConfidence.High => "[green]high[/]",
        CrashConfidence.Moderate => "[yellow]moderate[/]",
        CrashConfidence.Low => "[grey]low[/]",
        _ => "[grey]insufficient[/]",
    };

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
