using System.Text;
using Microsoft.UI.Dispatching;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Services;

/// <summary>
/// The Defender scan started from the Security page, kept for the life of the app.
/// <para>
/// The page used to own the scan and cancel it when you looked at another page, so a full scan
/// (often an hour or more) was thrown away by a click on the navigation. This owns the scan, its
/// output and whether it is running; the page re-attaches on every visit. Only Stop cancels.
/// </para>
/// Everything here is used on the UI thread, and <see cref="Changed"/> is raised there.
/// </summary>
internal static class DefenderScanSession
{
    private const int MaxOutputChars = 40_000;

    /// <summary>Raised on the UI thread whenever the state or the output changes. A page that
    /// subscribes must unsubscribe when it is navigated away from, or this keeps it alive.</summary>
    public static event EventHandler? Changed;

    /// <summary>Raised once when a scan ends, so the page can re-read "last scan" and history.</summary>
    public static event EventHandler? Finished;

    public static bool Running { get; private set; }
    public static bool Full { get; private set; }

    private static readonly StringBuilder Log = new();
    public static string Output => Log.ToString();
    public static bool HasOutput => Log.Length > 0;

    private static CancellationTokenSource? _cts;

    public static void Stop() => _cts?.Cancel();

    /// <summary>Start a scan unless one is already running.</summary>
    public static async void Start(bool full)
    {
        if (Running || DemoData.RefuseChanges()) return;
        Running = true;
        Full = full;
        Log.Clear();
        var cts = _cts = new CancellationTokenSource();
        Raise(Changed);

        var ui = DispatcherQueue.GetForCurrentThread();
        void Line(string s)
        {
            // MpCmdRun's lines arrive on a reader thread; the log is only touched on the UI thread.
            if (ui is null || ui.HasThreadAccess) Append(s);
            else ui.TryEnqueue(() => Append(s));
        }

        try
        {
            await Defender.RunScanAsync(full, Line, cts.Token);
        }
        catch (Exception ex)
        {
            App.Log("Defender.Scan", ex);
            Line("error: " + ex.Message);
        }
        finally
        {
            _cts = null;
            cts.Dispose();
            Running = false;
            Raise(Changed);
            Raise(Finished);
        }
    }

    private static void Append(string line)
    {
        Log.Append(line).Append('\n');
        if (Log.Length > MaxOutputChars) Log.Remove(0, Log.Length - MaxOutputChars);
        Raise(Changed);
    }

    private static void Raise(EventHandler? handler)
    {
        // A page's handler failing must not take down the scan (Start is async void).
        try { handler?.Invoke(null, EventArgs.Empty); }
        catch (Exception ex) { App.Log("DefenderScanSession", ex); }
    }
}
