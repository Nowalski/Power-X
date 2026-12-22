using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace PowerX.Core.Diagnostics;

public sealed record ComponentStoreInfo
{
    public long ActualSizeBytes { get; init; }
    public long SharedWithWindowsBytes { get; init; }
    public long BackupsAndDisabledBytes { get; init; }
    public long CacheAndTempBytes { get; init; }
    public int ReclaimablePackages { get; init; }
    public bool CleanupRecommended { get; init; }
    public DateTimeOffset? LastCleanup { get; init; }
    public string? Error { get; init; }

    /// <summary>A rough upper bound on what a component cleanup could return.</summary>
    public long PotentialSavingsBytes => BackupsAndDisabledBytes + CacheAndTempBytes;
}

/// <summary>
/// Reads the WinSxS component-store size breakdown via
/// <c>DISM /Online /Cleanup-Image /AnalyzeComponentStore</c>, and can run the Microsoft-recommended
/// <c>/StartComponentCleanup</c>. It never runs <c>/ResetBase</c> (which permanently blocks
/// uninstalling installed updates). Needs administrator rights; the analyze pass can take a minute.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ComponentStore
{
    public static Task<ComponentStoreInfo> AnalyzeAsync(CancellationToken ct = default) => AnalyzeAsync(null, ct);

    /// <param name="progress">DISM's own percentage (0 to 100) each time its progress bar moves.
    /// Nothing is reported before DISM draws its first bar, which can take a while.</param>
    public static Task<ComponentStoreInfo> AnalyzeAsync(IProgress<double>? progress, CancellationToken ct = default) =>
        AnalyzeAsync(progress, null, ct);

    /// <param name="onWaiting">Called once if another DISM operation is running and this one has
    /// to wait for it (see <see cref="DismGate"/>).</param>
    public static async Task<ComponentStoreInfo> AnalyzeAsync(IProgress<double>? progress, Action? onWaiting, CancellationToken ct = default)
    {
        // Waiting for another DISM (a 30 minute RestoreHealth, say) is not this analysis
        // stalling, so the wait comes before the time limit starts.
        using var turn = await DismGate.EnterAsync(onWaiting, ct);

        // DISM analyze usually takes under a minute but has been known to stall; cap it so the
        // caller's button never gets stuck disabled.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        try
        {
            var (code, output) = await RunDismAsync("/English /Online /Cleanup-Image /AnalyzeComponentStore", null, progress, timeout.Token);
            var info = Parse(output);
            if (code != 0 && info.ActualSizeBytes == 0)
                return new ComponentStoreInfo
                {
                    Error = DismError(output) ?? $"DISM exited with code {code}. Administrator rights are required.",
                };
            return info;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            return new ComponentStoreInfo { Error = "The analysis took too long and was stopped." };
        }
        catch (Exception ex)
        {
            return new ComponentStoreInfo { Error = ex.Message };
        }
    }

    private static string? DismError(string output)
    {
        foreach (var line in output.Split('\n').Reverse())
        {
            var t = line.Trim();
            if (t.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("elevated permissions", StringComparison.OrdinalIgnoreCase))
                return t;
        }
        return null;
    }

    /// <summary>Run <c>/StartComponentCleanup</c>, streaming DISM's output lines. Reversible in the
    /// sense that it only removes superseded components; installed updates stay uninstallable.</summary>
    public static Task<int> StartCleanupAsync(Action<string> onLine, CancellationToken ct = default) =>
        StartCleanupAsync(onLine, null, ct);

    /// <summary>As above; with <paramref name="progress"/>, DISM's progress bar goes there as a
    /// percentage instead of arriving as one "[=====  20.0%  ]" line per step.</summary>
    public static async Task<int> StartCleanupAsync(Action<string> onLine, IProgress<double>? progress, CancellationToken ct = default)
    {
        IDisposable turn;
        try
        {
            turn = await DismGate.EnterAsync(() => onLine("Waiting for another DISM operation to finish…"), ct);
        }
        catch (OperationCanceledException)
        {
            onLine("Cleanup cancelled before it started.");
            return -1;
        }

        using (turn)
        try
        {
            var (code, _) = await RunDismAsync("/English /Online /Cleanup-Image /StartComponentCleanup", onLine, progress, ct);
            onLine(CleanupResultLine(code));
            return CleanupFinished(code) ? 0 : code;
        }
        catch (OperationCanceledException)
        {
            // DISM is ended at once (its whole process tree), not asked to wind down. Whatever it
            // had already removed stays removed; the rest is left for the next cleanup.
            onLine("Cleanup stopped. DISM was ended; what it had already cleaned up stays cleaned, the rest is left for next time.");
            return -1;
        }
        catch (Exception ex)
        {
            onLine("Could not run the cleanup: " + ex.Message);
            return -1;
        }
    }

    /// <summary>DISM did the cleanup: 0, or 3010 ("done, restart required"), which used to be shown
    /// as "DISM exited with code 3010" and left the analysis on the page as if nothing had changed.</summary>
    internal static bool CleanupFinished(int code) => code is 0 or 3010;

    internal static string CleanupResultLine(int code) => code switch
    {
        0 => "Component cleanup finished.",
        3010 => "Component cleanup finished. Restart Windows to complete it.",
        _ => $"DISM exited with code {code}.",
    };

    internal static ComponentStoreInfo Parse(string text)
    {
        long Size(string label)
        {
            // Digit groups may be split by a space, no-break space or apostrophe ("1 234,5", "1'234.5").
            var m = Regex.Match(text, Regex.Escape(label) + @"\s*:\s*(\d(?:[\d.,'\u00A0\u202F ]*\d)?)\s*(KB|MB|GB|TB|B)\b",
                RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            if (!TryParseSize(m.Groups[1].Value, out var n)) return 0;
            return (long)(n * m.Groups[2].Value.ToUpperInvariant() switch
            {
                "TB" => 1024L * 1024 * 1024 * 1024,
                "GB" => 1024L * 1024 * 1024,
                "MB" => 1024L * 1024,
                "KB" => 1024L,
                _ => 1L,
            });
        }

        int packages = 0;
        var pm = Regex.Match(text, @"Number of Reclaimable Packages\s*:\s*(\d+)", RegexOptions.IgnoreCase);
        if (pm.Success) int.TryParse(pm.Groups[1].Value, out packages);

        bool recommended = Regex.IsMatch(text, @"Component Store Cleanup Recommended\s*:\s*Yes", RegexOptions.IgnoreCase);

        DateTimeOffset? lastCleanup = null;
        var dm = Regex.Match(text, @"Date of Last Cleanup\s*:\s*(.+)");
        // DISM prints "2026-09-01 10:22:13". Invariant first: the current culture reads that year
        // in its own calendar (Thai Buddhist, for one) and put the last cleanup centuries back.
        if (dm.Success)
        {
            string raw = dm.Groups[1].Value.Trim();
            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d)
                || DateTimeOffset.TryParse(raw, out d))
                lastCleanup = d;
        }

        return new ComponentStoreInfo
        {
            ActualSizeBytes = Size("Actual Size of Component Store"),
            SharedWithWindowsBytes = Size("Shared with Windows"),
            BackupsAndDisabledBytes = Size("Backups and Disabled Features"),
            CacheAndTempBytes = Size("Cache and Temporary Data"),
            ReclaimablePackages = packages,
            CleanupRecommended = recommended,
            LastCleanup = lastCleanup,
        };
    }

    /// <summary>
    /// A DISM size such as "7.95", "7,95" or "1,234.5". /English makes the labels English but
    /// the numbers can still follow the regional format, where the comma is the decimal mark.
    /// <para>
    /// With both marks, the last one is the decimal mark. With one mark used once, DISM's two
    /// decimals tell them apart: one or two digits after it is a decimal ("7,95"), exactly three
    /// is digit grouping ("1,000" is a thousand, not 1.0). A mark used more than once is grouping.
    /// </para>
    /// </summary>
    internal static bool TryParseSize(string raw, out double value)
    {
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
            if (c is not (' ' or '\u00A0' or '\u202F' or '\'')) sb.Append(c);
        string s = sb.ToString().TrimEnd('.', ',');
        int dot = s.LastIndexOf('.'), comma = s.LastIndexOf(',');
        if (dot >= 0 && comma >= 0)
            s = dot > comma ? s.Replace(",", "") : s.Replace(".", "").Replace(',', '.');   // 1,234.5 | 1.234,5
        else if (dot >= 0 || comma >= 0)
        {
            char mark = dot >= 0 ? '.' : ',';
            int at = Math.Max(dot, comma);
            bool once = s.IndexOf(mark) == at;
            bool grouping = !once || s.Length - at - 1 == 3;                                   // 1,234,567 | 1,000
            s = grouping ? s.Replace(mark.ToString(), "") : s.Replace(mark, '.');              // 7,95 | 7.95
        }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    // DISM's progress bar: "[=====                      20.0%                           ]". The
    // number can carry a decimal comma in some regional formats, as the sizes can (TryParseSize).
    private static readonly Regex ProgressBar = new(@"\[[=\s]*(\d{1,3}(?:[.,]\d+)?)\s*%[=\s]*\]?",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// DISM's percentage in <paramref name="text"/>, or null when it holds no progress bar. DISM
    /// redraws the bar after a carriage return with no newline. The reader behind
    /// <see cref="Process.OutputDataReceived"/> ends a line at a lone '\r' as well as at '\n', so
    /// each redraw normally arrives on its own; when several arrive in one string anyway (read
    /// some other way, or split differently), the last one is the current value.
    /// </summary>
    internal static double? ParseProgress(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('%') < 0) return null;
        var matches = ProgressBar.Matches(text);
        if (matches.Count == 0) return null;
        string number = matches[^1].Groups[1].Value.Replace(',', '.');
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct)
            ? Math.Clamp(pct, 0, 100)
            : null;
    }

    private static async Task<(int Code, string Output)> RunDismAsync(
        string args, Action<string>? onLine, IProgress<double>? progress, CancellationToken ct)
    {
        using var p = new Process
        {
            // By full path, so Windows never searches PowerX's folder or the current directory first.
            StartInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "dism.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                // DISM writes in the OEM code page of its hidden console (see ConsoleOutput).
                StandardOutputEncoding = ConsoleOutput.OemEncoding,
                StandardErrorEncoding = ConsoleOutput.OemEncoding,
            },
            EnableRaisingEvents = true,
        };
        var sb = new System.Text.StringBuilder();
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            string text = e.Data.Replace("\0", "");
            if (progress is not null && ParseProgress(text) is { } pct)
            {
                // Shown as a percentage, not as a line per redraw. Anything else that shared the
                // string with the bar is kept.
                progress.Report(pct);
                text = ProgressBar.Replace(text, "");
                if (text.Trim().Length == 0) return;
            }
            lock (sb) sb.AppendLine(text);
            if (onLine is not null && text.Trim().Length > 0) onLine(text.Trim());
        };
        // stdout and stderr are drained on separate threads; StringBuilder is not thread-safe.
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lock (sb) sb.AppendLine(e.Data); };

        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        p.WaitForExit();   // parameterless: lets the async output handlers finish flushing
        lock (sb) return (p.ExitCode, sb.ToString());
    }
}
