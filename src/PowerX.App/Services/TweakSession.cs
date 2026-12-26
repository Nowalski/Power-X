using PowerX.Core.Tweaks;

namespace PowerX.App.Services;

/// <summary>
/// One tweak change at a time, across the app.
/// <para>
/// A profile apply or restore runs for seconds on a pool thread, and while it did, the
/// per-tweak switches, the other profile buttons and Settings' "Restore all PowerX tweaks"
/// stayed live. Two runs then wrote the same registry values in an unpredictable order and
/// recorded interleaved undo history. Every place that changes tweaks takes this first and
/// shows itself busy while another holds it. Used on the UI thread; <see cref="Changed"/> is
/// raised there.
/// </para>
/// </summary>
internal static class TweakSession
{
    /// <summary>Raised when a change starts or ends. A page that subscribes must unsubscribe
    /// when it is navigated away from, or this keeps it alive.</summary>
    public static event EventHandler? Changed;

    public static bool Busy { get; private set; }

    /// <summary>What is running, for a busy page to show ("Applying Balanced…").</summary>
    public static string? Activity { get; private set; }

    private static Task<IReadOnlyList<TweakStatus>>? _detecting;

    /// <summary>
    /// Every tweak's state, read off the UI thread (~100 tweaks, each a few registry or service
    /// reads). Callers that ask while a detection runs share it: Home and the Ctrl+K commands
    /// each ran their own on every visit. One begun before a change is never handed to a caller
    /// that asks after it, so states read back after a change are current.
    /// </summary>
    public static Task<IReadOnlyList<TweakStatus>> DetectAsync()
    {
        if (DemoData.Active) return Task.FromResult(DemoData.TweakStates());
        if (_detecting is { IsCompleted: false } running) return running;
        return _detecting = Task.Run(() => new TweakEngine(TweakCatalog.Default).GetAllStatus());
    }

    /// <summary>Take the session, or false if another change holds it.</summary>
    public static bool TryBegin(string activity)
    {
        if (Busy) return false;
        Busy = true;
        _detecting = null;
        Activity = activity;
        Raise();
        return true;
    }

    /// <summary>Update what the running change says it is doing.</summary>
    public static void Report(string activity)
    {
        if (!Busy) return;
        Activity = activity;
        Raise();
    }

    public static void End()
    {
        Busy = false;
        _detecting = null;
        Activity = null;
        Raise();
    }

    private static void Raise()
    {
        try { Changed?.Invoke(null, EventArgs.Empty); }
        catch (Exception ex) { App.Log("TweakSession", ex); }
    }
}
