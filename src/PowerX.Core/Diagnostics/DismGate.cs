namespace PowerX.Core.Diagnostics;

/// <summary>
/// One DISM at a time, across the whole app.
/// <para>
/// DISM can be started from three places: a Repair job, the Health check's deep scan and the
/// WinSxS analysis or cleanup. Two servicing operations on the online image at once make the
/// second fail with "another servicing operation is in progress" at best, and leave the user
/// with two half-finished repairs at worst. Every DISM launch goes through this gate; a second
/// request waits for the first (and says so) or, where waiting makes no sense, checks
/// <see cref="IsBusy"/> and reports it instead.
/// </para>
/// </summary>
public static class DismGate
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>A DISM operation started by PowerX is running right now.</summary>
    public static bool IsBusy => Gate.CurrentCount == 0;

    /// <summary>
    /// Wait for the gate. <paramref name="onWaiting"/> is called once, before waiting, only when
    /// another DISM operation holds it. Dispose the result to let the next one in.
    /// </summary>
    public static async Task<IDisposable> EnterAsync(Action? onWaiting, CancellationToken ct = default)
    {
        if (!Gate.Wait(0, CancellationToken.None))
        {
            onWaiting?.Invoke();
            await Gate.WaitAsync(ct).ConfigureAwait(false);
        }
        return new Releaser();
    }

    /// <summary>Take the gate only if it is free right now.</summary>
    public static IDisposable? TryEnter() => Gate.Wait(0) ? new Releaser() : null;

    private sealed class Releaser : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            // Released exactly once, even if a caller disposes twice.
            if (Interlocked.Exchange(ref _released, 1) == 0) Gate.Release();
        }
    }
}
