using System.Collections.Concurrent;
using System.Collections.ObjectModel;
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
    /// <summary>The console keeps this much text (and drops the oldest lines past it), so it stays
    /// fast however long a tool runs.</summary>
    private const int MaxConsoleChars = 60_000;

    /// <summary>How a run is going, or how the last one ended: the console's status pill.</summary>
    public enum State { Idle, Running, Succeeded, Warnings, RestartNeeded, Failed, Stopped }

    /// <summary>How one job ended, kept for the life of the app so its row can show it.</summary>
    public sealed record JobResult(CommandRunner.JobOutcome Outcome, DateTime FinishedAt);

    /// <summary>One console line and how to colour it (classified once, when it arrives).</summary>
    public sealed record ConsoleLine(string Text, ConsoleLineKind Kind);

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

    /// <summary>Running, or how the last run ended (Idle before the first).</summary>
    public static State Current { get; private set; } = State.Idle;

    /// <summary>When the running (or last) run started and ended, for the elapsed time.</summary>
    public static DateTime? StartedAt { get; private set; }
    public static DateTime? FinishedAt { get; private set; }

    /// <summary>The job running now, inside a sequence like the recommended repair.</summary>
    public static string? CurrentJobTitle { get; private set; }

    /// <summary>The running tool's own percentage (DISM, SFC, chkdsk print one), or null while
    /// it has not said, for an indeterminate bar.</summary>
    public static double? Progress { get; private set; }

    /// <summary>How each job (and the recommended sequence, by its title) last ended in this run
    /// of PowerX.</summary>
    public static IReadOnlyDictionary<string, JobResult> LastResults => Results;
    private static readonly Dictionary<string, JobResult> Results = [];

    /// <summary>The console's lines. Changed only on the UI thread; a page that shows it must
    /// let go of it (ItemsSource = null) when it is navigated away from.</summary>
    public static ObservableCollection<ConsoleLine> Lines { get; } = [];

    /// <summary>The last run ended needing a restart to finish.</summary>
    public static bool RestartRecommended { get; private set; }

    /// <summary>The whole console as text, for Copy.</summary>
    public static string Output
    {
        get
        {
            var sb = new StringBuilder(_chars + Lines.Count * 2);
            foreach (var l in Lines) sb.AppendLine(l.Text);
            return sb.ToString();
        }
    }

    public static bool HasOutput => Lines.Count > 0;

    // Output arrives on the tools' reader threads. It is queued and moved into the console on a
    // timer, so a chatty tool (driverquery, DISM) cannot flood the dispatcher with one update
    // per line.
    private static readonly ConcurrentQueue<string> Pending = new();
    private static int _chars;
    private static DispatcherQueueTimer? _flush;
    private static CancellationTokenSource? _cts;

    /// <summary>Stop the running job. The only thing that cancels it.</summary>
    public static void Stop() => _cts?.Cancel();

    /// <summary>Empty the console (the run, if any, keeps going and keeps writing).</summary>
    public static void Clear()
    {
        while (Pending.TryDequeue(out _)) { }
        Lines.Clear();
        _chars = 0;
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
        StartedAt = started;
        FinishedAt = null;
        Current = State.Running;
        CurrentJobTitle = null;
        Progress = null;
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
                CurrentJobTitle = job.Title;
                Progress = null;
                Raise();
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
                Results[job.Title] = new JobResult(outcome, DateTime.Now);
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
            anyFailed = true;
            App.Log("RepairRun", ex);
            Line($"\nunexpected error: {ex.Message}");
        }
        finally
        {
            bool stopped = cts.IsCancellationRequested;
            Current = stopped ? State.Stopped
                : anyFailed ? State.Failed
                : RestartRecommended ? State.RestartNeeded
                : anyWarnings ? State.Warnings
                : State.Succeeded;
            FinishedAt = DateTime.Now;
            // A sequence gets a result of its own, for the card that starts it.
            if (jobs.Count > 1)
                Results[title] = new JobResult(Current switch
                {
                    State.Stopped => CommandRunner.JobOutcome.Cancelled,
                    State.Failed => CommandRunner.JobOutcome.Failed,
                    State.RestartNeeded => CommandRunner.JobOutcome.RestartRecommended,
                    State.Warnings => CommandRunner.JobOutcome.SucceededWithWarnings,
                    _ => CommandRunner.JobOutcome.Succeeded,
                }, FinishedAt.Value);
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
            CurrentJobTitle = null;
            Progress = null;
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
        while (Pending.TryDequeue(out var chunk))
        {
            // Some of PowerX's own lines carry a newline ("✔ completed\n"); the console holds one
            // line per entry.
            foreach (var text in chunk.Split('\n'))
                Append(text.TrimEnd('\r'));
        }

        // Past the cap the oldest lines go, a tenth of the cap at a time so a chatty tool does
        // not shift the whole list on every flush.
        if (_chars > MaxConsoleChars)
        {
            int target = MaxConsoleChars * 9 / 10;
            while (_chars > target && Lines.Count > 1)
            {
                _chars -= Lines[0].Text.Length + 1;
                Lines.RemoveAt(0);
            }
        }
        RaiseOutput();
    }

    private static void Append(string text)
    {
        // DISM and SFC redraw their progress with a carriage return, which arrives as one line
        // per update: hundreds of "[====  41.2%  ]" lines. The newest replaces the one before
        // it, like in a real console, and moves the progress bar.
        if (ConsoleLines.TryParseProgress(text, out var pct))
        {
            Progress = pct;
            if (Lines.Count > 0 && ConsoleLines.IsProgressLine(Lines[^1].Text))
            {
                _chars += text.Length - Lines[^1].Text.Length;
                Lines[^1] = new ConsoleLine(text, ConsoleLineKind.Muted);
                return;
            }
        }
        Lines.Add(new ConsoleLine(text, ConsoleLines.Classify(text)));
        _chars += text.Length + 1;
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
