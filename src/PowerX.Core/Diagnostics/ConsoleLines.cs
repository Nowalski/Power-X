using System.Globalization;
using System.Text.RegularExpressions;

namespace PowerX.Core.Diagnostics;

/// <summary>What a console line is, for colouring it in the Repair console.</summary>
public enum ConsoleLineKind { Normal, Header, Command, Success, Warning, Error, Muted }

/// <summary>
/// Reads the lines the repair tools print: how far along the tool says it is, and whether a line
/// is a heading, an error or a warning. Pure text work, so the page only draws the result.
/// </summary>
public static partial class ConsoleLines
{
    // DISM, redirected: "[=====                      10.0%                          ]", one per \r
    // update. The decimal separator follows the Windows language.
    [GeneratedRegex(@"^\s*\[[=\s]*?(\d{1,3}(?:[.,]\d+)?)\s?%[=\s]*\]\s*$")]
    private static partial Regex DismBar();

    // chkdsk /scan: "Progress: 3584 of 3584 done; Stage: 100%; Total:  41%; ETA:   0:00:07 ..".
    // Stage restarts at 0 for every stage, so only Total is a progress.
    [GeneratedRegex(@"\bTotal:\s*(\d{1,3})\s?%", RegexOptions.IgnoreCase)]
    private static partial Regex ChkdskTotal();

    // SFC: "Verification 45% complete." In other languages the words change ("Überprüfung
    // 45 % abgeschlossen."), the shape does not: words, a percentage, words.
    [GeneratedRegex(@"^\s*\p{L}[\p{L}\s]{0,40}?\s(\d{1,3})\s?%\s*\p{L}[\p{L}\s]{0,40}\.?\s*$")]
    private static partial Regex SfcVerification();

    /// <summary>
    /// The percentage a tool reports on <paramref name="line"/>: DISM's progress bar, SFC's
    /// "Verification N% complete." or chkdsk's "Total: N%". False for any other line, so a line of
    /// output that merely mentions a percentage does not move the progress bar.
    /// </summary>
    public static bool TryParseProgress(string? line, out double percent)
    {
        percent = 0;
        if (string.IsNullOrWhiteSpace(line) || line.Length > 200 || !line.Contains('%')) return false;

        var m = DismBar().Match(line);
        if (!m.Success) m = ChkdskTotal().Match(line);
        if (!m.Success) m = SfcVerification().Match(line);
        if (!m.Success) return false;

        if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
            return false;
        percent = Math.Clamp(p, 0, 100);
        return true;
    }

    /// <summary>True for a line that only reports progress, which the console replaces in place
    /// instead of stacking hundreds of near-identical lines.</summary>
    public static bool IsProgressLine(string? line) => TryParseProgress(line, out _);

    // "0 errors" on its own: "10 errors" holds the same letters and was shown as a success.
    [GeneratedRegex(@"(?<![\d.,])0 errors?\b")]
    private static partial Regex ZeroErrors();

    private static readonly string[] ErrorWords =
        ["error:", "failed", "failure", "could not", "couldn't", "cannot", "can't", "access is denied", "unable to", "not recognized"];

    private static readonly string[] NotErrors =
        ["no error", "without error", "no integrity violations", "did not find any", "found no problems", "no problems", "no component store corruption"];

    private static readonly string[] WarningWords =
        ["warning", "restart windows", "restart your computer", "reboot", "found corrupt files", "is repairable", "skipping"];

    /// <summary>
    /// How to colour <paramref name="line"/>. PowerX's own markers come first (the job heading,
    /// a step's command line, the ✔/✖/■ result), then the tools' own words. Every kind keeps its
    /// text, so colour is never the only thing that says a line is an error.
    /// </summary>
    public static ConsoleLineKind Classify(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return ConsoleLineKind.Normal;
        var t = line.TrimStart();

        if (t.StartsWith("══", StringComparison.Ordinal)) return ConsoleLineKind.Header;
        if (t.StartsWith("> ", StringComparison.Ordinal)) return ConsoleLineKind.Command;
        if (t.StartsWith('✔')) return t.Contains("warning", StringComparison.OrdinalIgnoreCase) || t.Contains("restart", StringComparison.OrdinalIgnoreCase)
            ? ConsoleLineKind.Warning : ConsoleLineKind.Success;
        if (t.StartsWith('✖')) return ConsoleLineKind.Error;
        if (t.StartsWith('■') || t.Equals("cancelled", StringComparison.OrdinalIgnoreCase)) return ConsoleLineKind.Muted;
        if (IsProgressLine(t)) return ConsoleLineKind.Muted;

        var lower = t.ToLowerInvariant();
        bool benign = NotErrors.Any(lower.Contains) || ZeroErrors().IsMatch(lower);
        if (!benign && (lower.StartsWith("error", StringComparison.Ordinal) || lower.StartsWith("fatal", StringComparison.Ordinal)
                        || ErrorWords.Any(lower.Contains)))
            return ConsoleLineKind.Error;
        if (!benign && WarningWords.Any(lower.Contains)) return ConsoleLineKind.Warning;
        if (benign) return ConsoleLineKind.Success;
        return ConsoleLineKind.Normal;
    }
}
