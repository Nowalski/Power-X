using System.Collections.Concurrent;
using System.Text;
using Microsoft.UI.Dispatching;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Services;

/// <summary>
/// The Repair page's running job, kept for the life of the app.
/// <para>
/// RepairPage is a new page on every visit, and it used to own the job: leaving the page
/// cancelled it, which killed DISM or SFC half way through a repair, and stopped a multi-step job
/// between its steps (an adapter released and never renewed, Windows Update's services stopped
/// and never started again). This owns the cancellation, the console text, the job that is
/// running and how the last one ended; the page only shows that and re-attaches when it comes
/// back. Only Stop cancels.
/// </para>
/// One run at a time. Everything here is used on the UI thread, and both events are raised there.
/// </summary>
internal static class RepairSession
{
    private const int MaxConsoleChars = 60_000;

    /// <summary>Raised when the run starts or ends, or its status line changes. A page that
    /// subscribes must unsubscribe when it is navigated away from, or this keeps it alive.</summary>
    public static event EventHandler? Changed;

    /// <summary>Raised when new console text has been added (at most every 120 ms).</summary>
    public static event EventHandler? OutputChanged;

    public static bool Running { get; private set; }

    /// <summary>What the console header shows: the running (or last) job or sequence.</summary>
    public static string Title { get; private set; } = "Console";

    /// <summary>The single job started from its own Run button, so the page can mark that row;
    /// null for the recommended sequence.</summary>
    public static string? ActiveJobTitle { get; private set; }

    /// <summary>"Running since...", or how the last run ended.</summary>
    public static string Status { get; private set; } = "Idle";

    /// <summary>The last run ended needing a restart to finish.</summary>
    public static bool RestartRecommended { get; private set; }

    public static string Output => ConsoleLog.ToString();
    public static bool HasOutput => ConsoleLog.Length > 0;

    // Output arrives on the tools' reader threads. It is queued and moved into the console on a
    // timer, so a chatty tool (driverquery, DISM) cannot flood the dispatcher with one update
    // per line.
    private static readonly ConcurrentQueue<string> Pending = new();
    private static readonly StringBuilder ConsoleLog = new();
    private static DispatcherQueueTimer? _flush;
    private static CancellationTokenSource? _cts;

    /// <summary>Stop the running job. The only thing that cancels it.</summary>
    public static void Stop() => _cts?.Cancel();

    /// <summary>Empty the console (the run, if any, keeps going and keeps writing).</summary>
    public static void Clear()
    {
        while (Pending.TryDequeue(out _)) { }
        ConsoleLog.Clear();
        RaiseOutput();
    }

    /// <summary>
    /// Run <paramref name="jobs"/> in order. A job that fails does not stop the next one (the
    /// recommended repair runs SFC even if DISM could not reach Windows Update); Stop does.
    /// </summary>
    public static async Task RunAsync(string title, IReadOnlyList<CommandRunner.Job> jobs, string? activeJobTitle = null)
    {
        if (Running) return;
        Running = true;
        Title = title;
        ActiveJobTitle = activeJobTitle;
        RestartRecommended = false;
        var started = DateTime.Now;
        Status = $"Running since {started:t}";
        var cts = _cts = new CancellationTokenSource();
        StartFlushing();
        Raise();

        static void Line(string s) => Pending.Enqueue(s);

        string? reportToOpen = null;
        bool anyFailed = false, anyWarnings = false;
        try
        {
            foreach (var job in jobs)
            {
                Line($"══ {job.Title} ══");
                CommandRunner.JobRun run;
                try
                {
                    run = await CommandRunner.RunAsync(job, Line, cts.Token);
                }
                catch (Exception ex)
                {
                    App.Log("RepairRun", ex);
                    Line($"error: {ex.Message}");
                    run = new CommandRunner.JobRun(-1, null);
                }

                // A self-driving job reports -1 when it was stopped; that is not a failure.
                var outcome = run.Outcome == CommandRunner.JobOutcome.Failed && cts.IsCancellationRequested
                    ? CommandRunner.JobOutcome.Cancelled
                    : run.Outcome;
                Line(outcome switch
                {
                    CommandRunner.JobOutcome.Succeeded => "✔ completed\n",
                    CommandRunner.JobOutcome.RestartRecommended => "✔ completed. Restart Windows to finish.\n",
                    CommandRunner.JobOutcome.SucceededWithWarnings => "✔ completed with warnings, see above\n",
                    CommandRunner.JobOutcome.Cancelled => "■ stopped\n",
                    _ => $"✖ failed (exit code {run.ExitCode})\n",
                });
                anyFailed |= outcome == CommandRunner.JobOutcome.Failed;
                anyWarnings |= outcome == CommandRunner.JobOutcome.SucceededWithWarnings;
                RestartRecommended |= outcome == CommandRunner.JobOutcome.RestartRecommended;

                if (run.Succeeded && run.ReportPath is not null && File.Exists(run.ReportPath))
                    reportToOpen = run.ReportPath;
                if (cts.IsCancellationRequested) break;
            }
        }
        catch (Exception ex)
        {
            App.Log("RepairRun", ex);
            Line($"\nunexpected error: {ex.Message}");
        }
        finally
        {
            bool stopped = cts.IsCancellationRequested;
            Status = (stopped ? "Stopped"
                    : anyFailed ? "Finished with errors"
                    : RestartRecommended ? "Finished, restart recommended"
                    : anyWarnings ? "Finished with warnings"
                    : "Finished")
                + $" at {DateTime.Now:t}, took {Fmt.Duration(DateTime.Now - started)}";
            Flush();
            _flush?.Stop();
            _cts = null;
            cts.Dispose();
            Running = false;
            ActiveJobTitle = null;
            Raise();
        }

        if (reportToOpen is not null)
        {
            // Through the shell with the user's normal rights: Process.Start from here would open
            // the report's viewer (a browser, for the HTML reports) as administrator.
            var opened = PowerX.Core.Processes.ShellLauncher.Open(reportToOpen);
            if (!opened.Success)
            {
                App.Log("OpenReport", new InvalidOperationException(opened.Message));
                Line($"Could not open the report ({opened.Message}). It is at {reportToOpen}");
                Flush();
            }
        }
    }

    private static void StartFlushing()
    {
        if (_flush is null)
        {
            var ui = DispatcherQueue.GetForCurrentThread() ?? App.Window?.DispatcherQueue;
            if (ui is null) return;
            _flush = ui.CreateTimer();
            _flush.Interval = TimeSpan.FromMilliseconds(120);
            _flush.IsRepeating = true;
            _flush.Tick += (_, _) => Flush();
        }
        _flush.Start();
    }

    private static void Flush()
    {
        if (Pending.IsEmpty) return;
        while (Pending.TryDequeue(out var line)) ConsoleLog.Append(line).Append('\n');
        if (ConsoleLog.Length > MaxConsoleChars)
            ConsoleLog.Remove(0, ConsoleLog.Length - MaxConsoleChars);
        RaiseOutput();
    }

    private static void Raise()
    {
        // A page's handler failing must not take down the run.
        try { Changed?.Invoke(null, EventArgs.Empty); }
        catch (Exception ex) { App.Log("RepairSession", ex); }
    }

    private static void RaiseOutput()
    {
        try { OutputChanged?.Invoke(null, EventArgs.Empty); }
        catch (Exception ex) { App.Log("RepairSession", ex); }
    }
}
