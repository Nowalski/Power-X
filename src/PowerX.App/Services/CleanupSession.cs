using Microsoft.UI.Dispatching;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Services;

/// <summary>
/// The disk cleanup run, owned by the app rather than by the Cleanup page, so it keeps going (and
/// can still be stopped) when the user looks at another page, and its result is there when they
/// come back. Before this, leaving the page left the deletion running with no Stop button, and the
/// next visit offered a second Clean over the same folders. Only one run at a time. UI thread only,
/// except the deletion itself.
/// </summary>
public static class CleanupSession
{
    private static CancellationTokenSource? _cts;
    private static readonly List<CleanupRun> DemoRuns = [];

    public static bool Running => _cts is not null;
    /// <summary>Stop was pressed and the run is finishing the file it is on.</summary>
    public static bool Stopping { get; private set; }
    public static string CurrentName { get; private set; } = "";
    /// <summary>The location being cleaned, from 1, and how many there are.</summary>
    public static int CurrentIndex { get; private set; }
    public static int Count { get; private set; }
    public static long CurrentFreed { get; private set; }
    public static long EstimatedTotal { get; private set; }
    /// <summary>The last finished run (also written to the cleanup history).</summary>
    public static CleanupRun? LastRun { get; private set; }

    /// <summary>
    /// True from the end of a run until the Cleanup page has shown its result and the user
    /// closed it, so a run that ended while another page was open still gets its summary on
    /// the next visit (the page that started it is gone by then).
    /// </summary>
    public static bool ResultPending { get; private set; }

    public static void DismissResult() => ResultPending = false;

    /// <summary>Raised on the UI thread whenever progress or state changes.</summary>
    public static event EventHandler? Changed;

    public static void Stop()
    {
        if (_cts is null || Stopping) return;
        Stopping = true;
        _cts.Cancel();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Past runs, newest first: the history file, or in demo mode a made-up history plus
    /// this session's pretend runs.</summary>
    public static IReadOnlyList<CleanupRun> History(int max = 50) => DemoData.Active
        ? DemoRuns.AsEnumerable().Reverse().Concat(DemoData.CleanupHistory()).Take(max).ToList()
        : CleanupInsights.History(max: max);

    /// <summary>The system drive's size and free space (made up in demo mode, and it grows by what
    /// the pretend runs freed).</summary>
    public static DriveSpace? SystemDrive() => DemoData.Active
        ? DemoData.SystemDrive(DemoRuns.Sum(r => r.FreedBytes))
        : CleanupInsights.SystemDriveSpace();

    /// <summary>Delete the picked targets one after another. Returns when the run ends.</summary>
    public static async Task RunAsync(IReadOnlyList<CleanupTarget> picked)
    {
        // Report-only locations (Windows.old, hibernation file, ...) are never deleted here.
        picked = picked.Where(t => !t.ReportOnly).ToList();
        if (_cts is not null || picked.Count == 0) return;
        var ui = DispatcherQueue.GetForCurrentThread();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Stopping = false;
        ResultPending = false;
        EstimatedTotal = picked.Sum(t => t.SizeBytes);
        CurrentFreed = 0;
        CurrentIndex = 0;
        Count = picked.Count;
        var items = new List<CleanupRunItem>();
        long? freeBefore = null;
        Raise();
        try
        {
            freeBefore = (await Task.Run(() => SystemDrive()))?.FreeBytes;
            long done = 0;
            foreach (var t in picked)
            {
                if (ct.IsCancellationRequested) break;
                CurrentName = t.Name;
                CurrentIndex++;
                Raise();
                long baseFreed = done;
                var progress = new Progress<long>(f => { CurrentFreed = baseFreed + f; Raise(); });
                long estimate = t.SizeBytes;
                CleanupOutcome r = DemoData.Active
                    ? await DemoClean(t, ct)
                    : await Task.Run(() => CleanupScanner.Clean(t, progress, ct));
                done += r.Freed;
                CurrentFreed = done;
                items.Add(CleanupRunItem.From(t, estimate, r));
                Raise();
            }
        }
        catch (Exception ex)
        {
            App.Log("CleanupSession", ex);
        }
        finally
        {
            var run = new CleanupRun
            {
                When = DateTimeOffset.Now, Cancelled = ct.IsCancellationRequested, Items = items,
                FreeBefore = freeBefore,
            };
            CurrentName = "";
            // Written before the run reports that it ended, so the page's history card (which
            // reads the file at that moment) already includes it. Still "running" meanwhile, so
            // a second cleanup cannot start in between.
            if (DemoData.Active)
            {
                DemoRuns.Add(run);
                run = run with { FreeAfter = SystemDrive()?.FreeBytes };
                DemoRuns[^1] = run;
            }
            else
            {
                try
                {
                    long? after = (await Task.Run(() => SystemDrive()))?.FreeBytes;
                    run = run with { FreeAfter = after };
                    var finished = run;
                    await Task.Run(() => CleanupInsights.Record(finished));
                }
                catch (Exception ex) { App.Log("CleanupSession.History", ex); }
            }
            LastRun = run;
            ResultPending = items.Count > 0 || run.Cancelled;
            _cts.Dispose();
            _cts = null;
            Stopping = false;
            Raise();
        }

        void Raise() => ui?.TryEnqueue(() => Changed?.Invoke(null, EventArgs.Empty));
    }

    /// <summary>Demo mode deletes nothing: it pretends most of the estimate went, and that a few
    /// files were in use.</summary>
    private static async Task<CleanupOutcome> DemoClean(CleanupTarget t, CancellationToken ct)
    {
        try { await Task.Delay(600, ct); } catch (OperationCanceledException) { return new CleanupOutcome(0, 0, 0); }
        long freed = (long)(t.SizeBytes * 0.92);
        int inUse = t.FileCount / 12;
        var problems = Enumerable.Range(0, Math.Min(inUse, 3))
            .Select(i => new CleanupProblem($@"C:\Demo\{t.Id}\locked-{i + 1}.dat", CleanupProblemKind.InUse))
            .ToList();
        return new CleanupOutcome(freed, t.FileCount - inUse, inUse) { InUse = inUse, KeptRecent = t.RecentKept, Problems = problems };
    }
}
