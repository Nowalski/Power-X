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

    public static bool Running => _cts is not null;
    public static string CurrentName { get; private set; } = "";
    public static long CurrentFreed { get; private set; }
    public static long EstimatedTotal { get; private set; }
    /// <summary>The last finished run (also written to the cleanup history).</summary>
    public static CleanupRun? LastRun { get; private set; }

    /// <summary>Raised on the UI thread whenever progress or state changes.</summary>
    public static event EventHandler? Changed;

    public static void Stop() => _cts?.Cancel();

    /// <summary>Delete the picked targets one after another. Returns when the run ends.</summary>
    public static async Task RunAsync(IReadOnlyList<CleanupTarget> picked)
    {
        // Report-only locations (Windows.old, hibernation file, ...) are never deleted here.
        picked = picked.Where(t => !t.ReportOnly).ToList();
        if (_cts is not null || picked.Count == 0) return;
        var ui = DispatcherQueue.GetForCurrentThread();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        EstimatedTotal = picked.Sum(t => t.SizeBytes);
        CurrentFreed = 0;
        var items = new List<CleanupRunItem>();
        Raise();
        try
        {
            long done = 0;
            foreach (var t in picked)
            {
                if (ct.IsCancellationRequested) break;
                CurrentName = t.Name;
                long baseFreed = done;
                var progress = new Progress<long>(f => { CurrentFreed = baseFreed + f; Raise(); });
                long estimate = t.SizeBytes;
                CleanupOutcome r = DemoData.Active
                    ? await DemoClean(t, ct)
                    : await Task.Run(() => CleanupScanner.Clean(t, progress, ct));
                done += r.Freed;
                CurrentFreed = done;
                items.Add(new CleanupRunItem
                {
                    Id = t.Id, Name = t.Name, EstimatedBytes = estimate,
                    FreedBytes = r.Freed, Deleted = r.Deleted, Failed = r.Failed,
                    InUse = r.InUse, KeptRecent = r.KeptRecent, SkipReason = t.SkipReason,
                });
                Raise();
            }
        }
        catch (Exception ex)
        {
            App.Log("CleanupSession", ex);
        }
        finally
        {
            LastRun = new CleanupRun { When = DateTimeOffset.Now, Cancelled = ct.IsCancellationRequested, Items = items };
            CurrentName = "";
            // Written before the run reports that it ended, so the page's history card (which
            // reads the file at that moment) already includes it. Still "running" meanwhile, so
            // a second cleanup cannot start in between.
            if (!DemoData.Active)
            {
                var finished = LastRun;
                try { await Task.Run(() => CleanupInsights.Record(finished)); }
                catch (Exception ex) { App.Log("CleanupSession.History", ex); }
            }
            _cts.Dispose();
            _cts = null;
            Raise();
        }

        void Raise() => ui?.TryEnqueue(() => Changed?.Invoke(null, EventArgs.Empty));
    }

    /// <summary>Demo mode deletes nothing: it pretends most of the estimate went.</summary>
    private static async Task<CleanupOutcome> DemoClean(CleanupTarget t, CancellationToken ct)
    {
        try { await Task.Delay(600, ct); } catch (OperationCanceledException) { return new CleanupOutcome(0, 0, 0); }
        long freed = (long)(t.SizeBytes * 0.92);
        int inUse = t.FileCount / 12;
        return new CleanupOutcome(freed, t.FileCount - inUse, inUse) { InUse = inUse, KeptRecent = t.RecentKept };
    }
}
