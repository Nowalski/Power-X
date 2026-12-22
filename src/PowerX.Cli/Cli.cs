using Spectre.Console;

namespace PowerX.Cli;

/// <summary>A file PowerX names itself, in a folder any program of the user can write to.</summary>
internal static class DefaultFile
{
    /// <summary>
    /// Write to a new file and move it into place, so a link planted at the predictable name is
    /// replaced rather than followed by this (often elevated) process.
    /// </summary>
    public static void Write(string path, string text)
    {
        string tmp = PowerX.Core.Diagnostics.SafeFile.WriteNewTemp(path, text);
        try { File.Move(tmp, path, overwrite: true); }
        finally { File.Delete(tmp); }   // nothing there after a successful move
    }
}

/// <summary>Console helpers shared by the commands.</summary>
internal static class Cli
{
    /// <summary>
    /// Error output. Goes to stderr so a script that captures stdout (or parses --json) never
    /// gets an error message mixed into the data.
    /// </summary>
    public static IAnsiConsole Err { get; } = CreateErr();

    /// <summary>Line width for output that goes to a file or a pipe: wide enough that nothing wraps.</summary>
    public const int RedirectedWidth = 1000;

    /// <summary>Stretch a table to the terminal; in a file or a pipe it keeps its natural width.</summary>
    public static Table Fill(this Table table) => Console.IsOutputRedirected ? table : table.Expand();

    private static IAnsiConsole CreateErr()
    {
        // Spectre detects colour and width from stdout. When stderr is redirected to a file or
        // a pipe, write plain text with no escape codes and no wrapping at 80 columns.
        bool redirected = Console.IsErrorRedirected;
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(Console.Error),
            Ansi = redirected ? AnsiSupport.No : AnsiSupport.Detect,
            ColorSystem = redirected ? ColorSystemSupport.NoColors : ColorSystemSupport.Detect,
        });
        if (redirected) console.Profile.Width = RedirectedWidth;
        return console;
    }

    /// <summary>Print "error: message" and the usage line to stderr; returns <see cref="ExitCodes.Usage"/>.</summary>
    public static int Usage(string? message, string usage)
    {
        if (!string.IsNullOrEmpty(message))
            Err.MarkupLineInterpolated($"[red]error:[/] {message}");
        Err.MarkupLineInterpolated($"usage: [teal]{usage}[/]");
        return ExitCodes.Usage;
    }

    /// <summary>Parse failure for <paramref name="args"/>, or null when the arguments are fine.</summary>
    public static int? Check(CliArgs args, string usage) => args.Ok ? null : Usage(args.Error, usage);

    /// <summary>Write JSON to stdout exactly as built (no markup processing, no wrapping).</summary>
    public static int Json(string json)
    {
        Console.Out.WriteLine(json);
        return ExitCodes.Ok;
    }

    /// <summary>Say so when a list stopped at <paramref name="cap"/> of <paramref name="total"/> rows.</summary>
    public static void CapNote(int cap, int total, string hint)
    {
        if (PowerX.Core.Diagnostics.ListCap.Note(cap, total, hint) is { } note)
            AnsiConsole.MarkupLineInterpolated($"[grey]{note}[/]");
    }

    /// <summary>The subcommand word, lower-cased so "List" works like "list".</summary>
    public static string Sub(string[] args) => args.Length == 0 ? "" : args[0].ToLowerInvariant();
}
