using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

/// <summary><c>powerx locks</c>: the programs that have a file, or a file in a folder, open. Read-only.</summary>
internal static class LocksCommand
{
    private const string Usage = "powerx locks <file or folder> [--json]";

    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--json"], maxPositionals: 1);
        if (Cli.Check(a, Usage) is { } bad) return bad;
        if (a.Positionals.Count == 0) return Cli.Usage("give a file or a folder", Usage);

        string path = Typed(a.Positionals[0]);
        // A command line has a current folder, so a name on its own means a file in it.
        if (path.Length > 0 && !path.StartsWith(@"\\", StringComparison.Ordinal)) path = Path.GetFullPath(path);
        var result = FileLocks.Find(path);
        if (result.Value is not { } report)
        {
            Cli.Err.MarkupLineInterpolated($"[red]error:[/] {result.Detail}");
            return ExitCodes.Failed;
        }
        if (a.Has("--json")) return Cli.Json(CliJson.Locks(report));

        if (report.Holders.Count == 0)
        {
            AnsiConsole.MarkupLineInterpolated($"Windows names no program using {report.Path}.");
        }
        else
        {
            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn(new TableColumn("PID").RightAligned());
            table.AddColumn("Program");
            table.AddColumn("Service");
            foreach (var h in report.Holders)
                table.AddRow(h.Pid.ToString(), Markup.Escape(h.Name), Markup.Escape(h.Service ?? ""));
            AnsiConsole.Write(table);
        }
        string note = (report.IsFolder ? $"{report.Checked:N0} file{(report.Checked == 1 ? "" : "s")} checked. " : "")
            + (report.Capped ? $"The folder holds more than {FileLocks.MaxFiles:N0} files, and the rest were not checked. " : "")
            + (report.FoldersNotOpened > 0 ? $"{report.FoldersNotOpened:N0} folder{(report.FoldersNotOpened == 1 ? "" : "s")} inside could not be opened, and nothing in {(report.FoldersNotOpened == 1 ? "it" : "them")} was checked. " : "")
            + (report.NotChecked > 0 ? $"Windows gave no answer for {report.NotChecked:N0} file{(report.NotChecked == 1 ? "" : "s")}. " : "")
            + "A program that only has a folder open, and drivers, are not listed.";
        AnsiConsole.MarkupLineInterpolated($"[grey]{note}[/]");
        return ExitCodes.Ok;
    }

    /// <summary>The path as meant: a bare "D:" is the drive, not the folder last used on it.</summary>
    internal static string Typed(string arg) => CliArgs.FolderPath(FileLocks.Clean(arg));
}
