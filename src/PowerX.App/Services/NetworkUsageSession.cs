using PowerX.Core.Telemetry;

namespace PowerX.App.Services;

/// <summary>
/// The one per-process network ETW session of the app, shared and counted.
/// <para>
/// The kernel session has one name per process, and NetworkPage used to start its own on every visit and
/// dispose it on a pool thread when leaving. Coming back quickly started the new page's session
/// first and then ran the old page's dispose, which stopped the session by that same name: the
/// new page's per-process list stayed empty. Closing the window while on the Network page also
/// skipped the page's cleanup and left the kernel session running after PowerX had gone.
/// </para>
/// Pages <see cref="AcquireAsync"/> it and <see cref="Release"/> it; whether a session should
/// exist is worked out from the current count under one lock, so a late stop can never undo a
/// newer start. <see cref="Shutdown"/> stops it for good when the window closes.
/// </summary>
internal static class NetworkUsageSession
{
    private static readonly object Sync = new();
    private static int _users;
    private static bool _shutdown;
    private static NetworkUsageEtw? _etw;

    /// <summary>Count a user and make sure the session runs. Null when it cannot start (no
    /// administrator rights, say).</summary>
    public static Task<NetworkUsageEtw?> AcquireAsync()
    {
        lock (Sync) _users++;
        return Task.Run(Reconcile);
    }

    /// <summary>For a user already counted whose session was stopped from outside: a new one.</summary>
    public static Task<NetworkUsageEtw?> RenewAsync() => Task.Run(Reconcile);

    /// <summary>Drop a user; the session stops when nobody is left.</summary>
    public static void Release()
    {
        lock (Sync) _users = Math.Max(0, _users - 1);
        _ = Task.Run(Reconcile);
    }

    /// <summary>Stop the session now and never start it again. Called when the window closes.</summary>
    public static void Shutdown()
    {
        lock (Sync)
        {
            _shutdown = true;
            _users = 0;
        }
        Reconcile();
    }

    private static NetworkUsageEtw? Reconcile()
    {
        lock (Sync)
        {
            try
            {
                if (_users > 0 && !_shutdown)
                {
                    if (_etw is { Running: false } ended)
                    {
                        // Stopped from outside: start a new one instead of handing out a dead one.
                        _etw = null;
                        ended.Dispose();
                    }
                    if (_etw is null)
                    {
                        var etw = new NetworkUsageEtw();
                        if (etw.Start()) _etw = etw;
                        else etw.Dispose();
                    }
                    return _etw;
                }

                _etw?.Dispose();
                _etw = null;
                return null;
            }
            catch (Exception ex)
            {
                App.Log("NetworkUsageSession", ex);
                return _etw;
            }
        }
    }
}
