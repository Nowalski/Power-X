using PowerX.Core.Diagnostics;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class HashCommand
{
    public static int Run(string[] args)
    {
        const string usage = "powerx hash <file path | sha256>";
        var a = CliArgs.Parse(args, maxPositionals: 1);
        if (Cli.Check(a, usage) is { } bad) return bad;
        if (a.Positionals.Count == 0) return Cli.Usage("give a file path or a SHA-256", usage);

        string arg = a.Positionals[0];
        string sha256;

        if (arg.Length == 64 && arg.All(Uri.IsHexDigit))
        {
            sha256 = arg.ToLowerInvariant();
        }
        else if (File.Exists(arg))
        {
            try { sha256 = HashLookup.Sha256FileAsync(arg).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                Cli.Err.MarkupLineInterpolated($"[red]Could not read {arg}:[/] {ex.Message}");
                return ExitCodes.Failed;
            }
            AnsiConsole.MarkupLineInterpolated($"[grey]SHA-256[/]  {sha256}");
        }
        else
        {
            Cli.Err.MarkupLineInterpolated($"[red]Not a file or a SHA-256 hash:[/] {arg}");
            return ExitCodes.Failed;
        }

        var r = HashLookup.CheckAsync(sha256).GetAwaiter().GetResult();
        bool lookupFailed = r.Error is not null && !r.Found;
        if (r.Error is { } e && !r.Found)
            AnsiConsole.MarkupLineInterpolated($"[yellow]{r.Summary}[/] ({e})");
        else if (r.KnownMalicious)
            AnsiConsole.MarkupLineInterpolated($"[red]{r.Summary}[/]");
        else
            AnsiConsole.MarkupLineInterpolated($"[grey]CIRCL hashlookup:[/] {r.Summary}");

        AnsiConsole.MarkupLine("[grey]Only the hash was sent, over HTTPS, to hashlookup.circl.lu. PowerX is not an antivirus.[/]");
        // A lookup that never got an answer is not a result: scripts must be able to tell.
        return lookupFailed ? 1 : 0;
    }
}
