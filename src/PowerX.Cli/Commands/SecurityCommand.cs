using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class SecurityCommand
{
    public static int Run(string[] args)
    {
        if (Cli.Sub(args) == "scan")
        {
            var sa = CliArgs.Parse(args[1..], flags: ["--full"]);
            if (Cli.Check(sa, "powerx security scan [--full]") is { } badScan) return badScan;
            bool full = sa.Has("--full");
            AnsiConsole.MarkupLine($"[grey]Launching a {(full ? "full" : "quick")} Microsoft Defender scan. Ctrl+C to stop.[/]");
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
            int code = Defender.RunScanAsync(full, AnsiConsole.WriteLine, cts.Token).GetAwaiter().GetResult();
            return cts.IsCancellationRequested ? ExitCodes.Cancelled : code == 0 ? ExitCodes.Ok : ExitCodes.Failed;
        }
        if (Cli.Check(CliArgs.Parse(args), "powerx security [scan [--full]]") is { } bad) return bad;

        var s = Defender.Status();
        AnsiConsole.MarkupLine("[teal]Microsoft Defender[/]");
        if (s.Detail is { } d) AnsiConsole.MarkupLineInterpolated($"[yellow]{d}[/]");
        // Without elevation Get-MpComputerStatus still answers, but the threat history and some
        // settings can come back empty; an empty history should not read as "all clear".
        bool elevated = PrivilegeCheck.IsElevated();

        var g = new Grid().AddColumn(new GridColumn().PadRight(3)).AddColumn();
        void Row(string k, string v) => g.AddRow($"[grey]{k}[/]", v);
        // When Defender could not be asked, every value below is a default, not a reading.
        string OnOff(bool b) => s.Mode == DefenderMode.NotAvailable ? "[grey]unknown[/]" : b ? "[green]on[/]" : "[red]off[/]";
        Row("Mode", Markup.Escape(s.ModeText));
        Row("Real-time protection", OnOff(s.RealTimeProtection));
        Row("Cloud protection", OnOff(s.CloudProtection));
        Row("Behavior monitoring", OnOff(s.BehaviorMonitor));
        Row("Tamper protection", OnOff(s.TamperProtection));
        Row("Network protection", OnOff(s.NetworkProtection));
        Row("PUA protection", Markup.Escape(s.PuaProtection));
        Row("Definitions", string.IsNullOrEmpty(s.SignatureVersion)
            ? "unknown"
            : $"{s.SignatureVersion}  ({s.SignatureAgeDays} day{(s.SignatureAgeDays == 1 ? "" : "s")} old" + (s.SignatureUpdated is { } su ? $", {su.LocalDateTime:g})" : ")"));
        if (s.LastQuickScan is { } q) Row("Last quick scan", q.LocalDateTime.ToString("g"));
        if (s.LastFullScan is { } f) Row("Last full scan", f.LocalDateTime.ToString("g"));
        if (s.ExclusionCount > 0) Row("Exclusions", $"{s.ExclusionCount} configured");
        AnsiConsole.Write(g);

        if (s.Unprotected)
            AnsiConsole.MarkupLine("\n[red]This machine has no active real-time antivirus. Turn Defender or another antivirus back on.[/]");

        var history = Defender.ReadThreatHistory(30);
        var threats = history.Value ?? [];
        AnsiConsole.MarkupLine($"\n[teal]Threat history[/]  [grey]({threats.Count} shown)[/]");
        if (!history.HasValue)
        {
            AnsiConsole.MarkupLineInterpolated($"[yellow]Could not be read: {history.Detail}[/]");
        }
        else if (threats.Count == 0)
        {
            AnsiConsole.MarkupLine(elevated
                ? "[grey]Nothing recorded. Defender has not reported any detections.[/]"
                : "[grey]Nothing recorded. Defender's threat history is only fully readable from an elevated prompt.[/]");
        }
        else
        {
            foreach (var t in threats)
            {
                string sevText = Markup.Escape(t.Severity);
                string sev = t.Severity switch { "Severe" or "High" => $"[red]{sevText}[/]", "Moderate" => $"[yellow]{sevText}[/]", _ => $"[grey]{sevText}[/]" };
                string state = t.State == DefenderThreatState.ActionFailed ? "[red]action failed[/]" : $"[grey]{t.State.ToString().ToLowerInvariant()}[/]";
                AnsiConsole.MarkupLine($"  {t.When.LocalDateTime:yyyy-MM-dd HH:mm}  {sev}  {Markup.Escape(t.Name)}  {state}"
                    + (t.Active ? "  [red](still active)[/]" : ""));
                if (t.Resource is { } r) AnsiConsole.MarkupLineInterpolated($"      [grey]{r}[/]");
            }
        }
        AnsiConsole.MarkupLine("\n[grey]PowerX is not an antivirus. This is Defender's own status and history.[/]");
        return 0;
    }
}
