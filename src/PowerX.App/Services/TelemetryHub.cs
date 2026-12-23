using System.Diagnostics;
using Microsoft.UI.Dispatching;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;

namespace PowerX.App.Services;

/// <summary>
/// One process-wide sampler. Runs for the lifetime of the app so history stays warm — a page
/// that navigates in gets a full graph immediately. The expensive Win32 / PDH / WMI calls run on
/// a background loop; only the cheap commit (store results, push history, raise <see cref="Updated"/>)
/// is marshalled to the UI thread, so sampling never stutters the UI. Default cadence is
/// <see cref="Interval"/> (1 s), backing off to <see cref="BackgroundInterval"/> when the window
/// is hidden. Nothing queries Windows faster than this.
/// </summary>
public sealed class TelemetryHub
{
    public const int HistoryCapacity = 300;

    public static TelemetryHub Instance { get; } = new();

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan BackgroundInterval { get; set; } = TimeSpan.FromSeconds(5);

    private readonly CpuMetricsProvider _cpu = new();
    private readonly MemoryMetricsProvider _mem = new();
    private readonly ProcessProvider _proc = new();
    // Made on the sampling loop, not here: opening the GPU PDH query expands the \GPU Engine(*)
    // wildcard and collects it once, which can take tens of milliseconds or more, and this
    // constructor runs on the UI thread while the main window is being built. Only the loop
    // thread touches it after that.
    private GpuMetricsProvider? _gpu;
    private DiskMetricsProvider? _disk;   // made and used on the loop only, like _gpu
    private readonly NetworkMetricsProvider _net = new();

    private DispatcherQueue? _ui;
    private CancellationTokenSource? _loop;
    private volatile bool _active = true;
    private bool _visible = true;

    /// <summary>Whether the window can be seen. While hidden the hub keeps sampling (more slowly when
    /// Active is off) so history stays complete, but it does not raise Updated: nobody can see the
    /// page, and redrawing charts and lists for a minimised window was most of PowerX's background
    /// CPU. On restore the pages catch up at once with the latest sample. UI thread only.</summary>
    public bool Visible
    {
        get => _visible;
        set
        {
            bool wake = value && !_visible;
            _visible = value;
            if (wake && LastCpu is not null) RaiseUpdated();
        }
    }

    public ProviderResult<CpuMetrics>? LastCpu { get; private set; }
    public ProviderResult<MemoryMetrics>? LastMemory { get; private set; }
    public ProcessSnapshot? LastProcesses { get; private set; }
    public ProviderResult<GpuMetrics>? LastGpu { get; private set; }
    public ProviderResult<NetworkMetrics>? LastNetwork { get; private set; }
    public ProviderResult<DiskMetrics>? LastDisk { get; private set; }

    // Warm history — filled every tick, read by charts on navigate so they open full.
    public MetricRing CpuHistory { get; } = new(HistoryCapacity);
    public MetricRing MemHistory { get; } = new(HistoryCapacity);
    public MetricRing GpuHistory { get; } = new(HistoryCapacity);
    /// <summary>Active time of the busiest disk.</summary>
    public MetricRing DiskHistory { get; } = new(HistoryCapacity);
    public MetricRing DiskReadHistory { get; } = new(HistoryCapacity);
    public MetricRing DiskWriteHistory { get; } = new(HistoryCapacity);
    public MetricRing NetDownHistory { get; } = new(HistoryCapacity);
    public MetricRing NetUpHistory { get; } = new(HistoryCapacity);

    // The last hour, averaged into 10-second buckets, for the charts' "Last hour" view. The rings
    // above hold HistoryCapacity samples, which is only 10 minutes at the default 2 s cadence.
    public const int HourBuckets = 360;
    // A property, not a static readonly field: Instance is initialised first (it is declared
    // above), and its constructor would read a field that is still zero.
    public static TimeSpan HourBucket => TimeSpan.FromSeconds(10);
    public BucketedRing CpuHour { get; } = new(HourBuckets, HourBucket);
    public BucketedRing MemHour { get; } = new(HourBuckets, HourBucket);
    public BucketedRing GpuHour { get; } = new(HourBuckets, HourBucket);
    public BucketedRing DiskHour { get; } = new(HourBuckets, HourBucket);
    public BucketedRing DiskReadHour { get; } = new(HourBuckets, HourBucket);
    public BucketedRing DiskWriteHour { get; } = new(HourBuckets, HourBucket);
    public BucketedRing NetDownHour { get; } = new(HourBuckets, HourBucket);
    public BucketedRing NetUpHour { get; } = new(HourBuckets, HourBucket);

    // Minimum, average and peak since PowerX started (or since the user pressed Reset).
    public SessionStats CpuSession { get; } = new();
    public SessionStats MemSession { get; } = new();
    public SessionStats GpuSession { get; } = new();
    public SessionStats DiskSession { get; } = new();
    public SessionStats NetDownSession { get; } = new();
    public SessionStats NetUpSession { get; } = new();

    /// <summary>Which programs were busy in the last hour, for "what was that spike?".</summary>
    public ActivityHistory Activity { get; } = new(HourBuckets, HourBucket);

    // Active time per physical disk, by its number, for the Disk page's cards.
    private readonly Dictionary<long, MetricRing> _diskHistory = [];
    private readonly Dictionary<long, int> _diskMissing = [];   // samples in a row without that disk
    public MetricRing? DiskHistoryOf(int number) => _diskHistory.GetValueOrDefault(number);

    /// <summary>Start the session statistics over. Runs on the UI thread, like Commit.</summary>
    public void ResetSession()
    {
        var now = DateTimeOffset.Now;
        CpuSession.Reset(now); MemSession.Reset(now); GpuSession.Reset(now); DiskSession.Reset(now);
        NetDownSession.Reset(now); NetUpSession.Reset(now);
        foreach (var s in _gpuAdapterSession.Values) s.Reset(now);
    }

    private static long NowTicks => Environment.TickCount64 * TimeSpan.TicksPerMillisecond;

    // One history ring per GPU (keyed by LUID) for the GPU page's per-adapter view — the single
    // GpuHistory above only ever tracked the blended-across-every-GPU number.
    private readonly Dictionary<long, MetricRing> _gpuAdapterHistory = [];
    public IReadOnlyDictionary<long, MetricRing> GpuAdapterHistory => _gpuAdapterHistory;

    // The hour view and the session figures per GPU, so the page with one GPU picked does not show
    // that GPU's load beside figures that cover all of them.
    private readonly Dictionary<long, BucketedRing> _gpuAdapterHour = [];
    public IReadOnlyDictionary<long, BucketedRing> GpuAdapterHour => _gpuAdapterHour;
    private readonly Dictionary<long, SessionStats> _gpuAdapterSession = [];
    public IReadOnlyDictionary<long, SessionStats> GpuAdapterSession => _gpuAdapterSession;

    private static T Entry<T>(Dictionary<long, T> map, long luid, Func<T> make) =>
        map.TryGetValue(luid, out var v) ? v : map[luid] = make();

    /// <summary>The GPUs as the provider knows them now. Not cached here: the provider reads the
    /// list again when a driver update or GPU reset changes an adapter's LUID.</summary>
    public IReadOnlyList<GpuAdapter> GpuAdapters => GpuMetricsProvider.QueryAdapters();

    /// <summary>Changes whenever <see cref="GpuAdapters"/> does; the GPU page rebuilds its
    /// picker and cards when it sees a new value.</summary>
    public int GpuAdaptersVersion => GpuMetricsProvider.AdaptersVersion;

    public CpuInfo CpuInfo { get; } = DemoData.Active ? DemoData.CpuSpec : SafeCpuInfo();

    private Task<MemoryHardware>? _memHardware;
    public Task<MemoryHardware> GetMemoryHardwareAsync() => _memHardware ??= Task.Run(MemoryHardware.Query);

    private static CpuInfo SafeCpuInfo()
    {
        try { return CpuInfo.Query(); }
        catch { return null!; }
    }

    public event EventHandler? Updated;

    public bool Active
    {
        get => _active;
        set => _active = value;
    }

    /// <summary>Start the sampler. Called once from the main window; safe to call again.</summary>
    public void Start()
    {
        if (_loop is not null) return;
        _ui = DispatcherQueue.GetForCurrentThread();
        if (DemoData.Active)
        {
            try { if (_mem.Sample().Value is { } m) DemoData.RealTotalRam = m.TotalPhysical; } catch { /* keep the default */ }
            SeedDemoHistory();
        }
        _loop = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAsync(_loop.Token));
    }

    private Task? _loopTask;

    private void SeedDemoHistory()
    {
        long nowMs = Environment.TickCount64;
        for (long t = -HistoryCapacity; t < 0; t++)
        {
            long atMs = nowMs + (long)(t * Interval.TotalMilliseconds);
            CpuHistory.Add(DemoData.Cpu(t).TotalUsagePercent, atMs);
            MemHistory.Add(DemoData.Memory(t).UsedPercent, atMs);
            var g = DemoData.Gpu(t, GpuAdapters);
            GpuHistory.Add(g.UtilizationPercent, atMs);
            // Per-GPU rings too, or a demo GPU page with one adapter picked opens on a flat line.
            foreach (var au in g.Adapters)
                Entry(_gpuAdapterHistory, au.Luid, () => new MetricRing(HistoryCapacity)).Add(au.UtilizationPercent, atMs);
            var d = DemoData.Disk(t);
            DiskHistory.Add(d.ActivePercent, atMs);
            DiskReadHistory.Add(d.ReadBytesPerSec, atMs);
            DiskWriteHistory.Add(d.WriteBytesPerSec, atMs);
            foreach (var u in d.Disks) Entry(_diskHistory, u.Number, () => new MetricRing(HistoryCapacity)).Add(u.ActivePercent, atMs);
            var n = DemoData.Network(t);
            NetDownHistory.Add(n.TotalReceiveBytesPerSec, atMs);
            NetUpHistory.Add(n.TotalSendBytesPerSec, atMs);
        }
        // An hour of demo history too, so the "Last hour" view is not empty in screenshots.
        long now = NowTicks;
        for (long t = -HourBuckets * 10; t < 0; t += 2)
        {
            long at = now + t * TimeSpan.TicksPerSecond;
            CpuHour.Add(DemoData.Cpu(t).TotalUsagePercent, at);
            MemHour.Add(DemoData.Memory(t).UsedPercent, at);
            var g = DemoData.Gpu(t, GpuAdapters);
            GpuHour.Add(g.UtilizationPercent, at);
            foreach (var au in g.Adapters)
                Entry(_gpuAdapterHour, au.Luid, () => new BucketedRing(HourBuckets, HourBucket)).Add(au.UtilizationPercent, at);
            var d = DemoData.Disk(t);
            DiskHour.Add(d.ActivePercent, at);
            DiskReadHour.Add(d.ReadBytesPerSec, at);
            DiskWriteHour.Add(d.WriteBytesPerSec, at);
            if (t % 10 == 0) Activity.Add(DemoData.Processes(t) with { Timestamp = DateTimeOffset.Now.AddSeconds(t) }, at);
            var n = DemoData.Network(t);
            NetDownHour.Add(n.TotalReceiveBytesPerSec, at);
            NetUpHour.Add(n.TotalSendBytesPerSec, at);
        }
    }

    /// <summary>Stop sampling and release the GPU PDH query. Called when the main window closes.</summary>
    public void Shutdown()
    {
        if (_loop is null)
        {
            // Never started, so nothing can be sampling (and the GPU query was never opened).
            try { _gpu?.Dispose(); _disk?.Dispose(); } catch { /* exiting */ }
            return;
        }
        // The loop disposes the GPU query itself, in RunAsync's finally, after its last sample.
        // Disposing it here, while a sample could still be inside PDH on the pool thread, freed
        // the query under that call. Wait a little for the loop to finish so the close happens
        // before the process goes; if a sample is slow, the loop still closes it when it returns.
        _loop.Cancel();
        try { _loopTask?.Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception) { /* the loop logs its own failures */ }
    }

    /// <summary>Subscribe to per-tick updates; the returned token unsubscribes. Fires once immediately.</summary>
    public IDisposable Subscribe(EventHandler handler)
    {
        Updated += handler;
        if (LastCpu is not null) handler(this, EventArgs.Empty);
        return new Unsub(this, handler);
    }

    private static readonly TimeSpan FirstSampleAfter = TimeSpan.FromMilliseconds(400);

    private int _tick;

    /// <summary>Samples that threw (background loop only).</summary>
    private int _sampleFailures;

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            try { _gpu = new GpuMetricsProvider(); }
            catch (Exception ex) { PowerX.App.App.Log("TelemetryHub.Gpu", ex); }
            try { _disk = new DiskMetricsProvider(); }
            catch (Exception ex) { PowerX.App.App.Log("TelemetryHub.Disk", ex); }
            Prime();
            // Rates need some time between two readings. The first sample used to follow within
            // milliseconds, so its CPU figure was mostly the granularity of Windows' counters (0%
            // or a false 100%) and its network rate always 0. That sample also fills the charts and
            // starts the session's minimum and peak, where the false value stayed until a reset.
            if (!DemoData.Active)
            {
                try { await Task.Delay(FirstSampleAfter, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }

            // Track real elapsed time for the hidden cadence. Counting one-second wakes against
            // Interval made the background rate depend on the foreground setting (for example,
            // 2 s foreground / 5 s background sampled every 3 s).
            long lastSampleTimestamp = 0;

            while (!ct.IsCancellationRequested)
            {
                bool active = _active;
                TimeSpan backgroundInterval = BackgroundInterval > TimeSpan.Zero
                    ? BackgroundInterval
                    : TimeSpan.FromSeconds(1);
                TimeSpan backgroundElapsed = lastSampleTimestamp == 0
                    ? backgroundInterval
                    : Stopwatch.GetElapsedTime(lastSampleTimestamp);
                if (active || backgroundElapsed >= backgroundInterval)
                {
                    // After sleep the readings from before it are no use: start again as at launch.
                    if (lastSampleTimestamp != 0 && !DemoData.Active
                        && SamplingGap.IsGap(Stopwatch.GetElapsedTime(lastSampleTimestamp), Interval, backgroundInterval))
                    {
                        Prime();
                        try { await Task.Delay(FirstSampleAfter, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                    }
                    lastSampleTimestamp = Stopwatch.GetTimestamp();
                    // One failed sample (a provider throwing on a transient Windows error) used to
                    // leave this loop for good, and every live chart and list in the app froze
                    // until PowerX was restarted. Skip that sample and keep going; log only the
                    // first few, so a fault that repeats every tick cannot fill the crash log.
                    try { SampleOnce(); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (++_sampleFailures <= 3) PowerX.App.App.Log("TelemetryHub.Sample", ex);
                    }
                }

                TimeSpan delay = active
                    ? Interval
                    : Min(TimeSpan.FromSeconds(1), Max(TimeSpan.Zero, backgroundInterval - Stopwatch.GetElapsedTime(lastSampleTimestamp)));
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
        catch (Exception ex)
        {
            PowerX.App.App.Log("TelemetryHub", ex);
        }
        finally
        {
            // On this thread, after the last SampleOnce has returned: nothing else uses the query.
            try { _gpu?.Dispose(); _disk?.Dispose(); } catch { /* exiting */ }
        }
    }

    /// <summary>Take the first of the two readings every rate needs.</summary>
    private void Prime()
    {
        // A failure here, at start, ended the loop before its first sample and with it every live
        // figure until PowerX was restarted. The regular samples have their own guard.
        try
        {
            _cpu.Sample();
            _net.Sample();
            _gpu?.Sample();
            _disk?.Sample();
            _proc.Enumerate();
        }
        catch (Exception ex) { PowerX.App.App.Log("TelemetryHub.Prime", ex); }
    }

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left <= right ? left : right;
    private static TimeSpan Max(TimeSpan left, TimeSpan right) => left >= right ? left : right;

    /// <summary>Runs on the background loop thread. Does the costly sampling, then hands the
    /// results to the UI thread to commit.</summary>
    private void SampleOnce()
    {
        _tick++;

        if (DemoData.Active)
        {
            var dcpu = ProviderResult<CpuMetrics>.Ok(DemoData.Cpu(_tick));
            var dmem = ProviderResult<MemoryMetrics>.Ok(DemoData.Memory(_tick));
            var dproc = DemoData.Processes(_tick);
            var dgpu = ProviderResult<GpuMetrics>.Ok(DemoData.Gpu(_tick, GpuAdapters));
            var dnet = ProviderResult<NetworkMetrics>.Ok(DemoData.Network(_tick));
            var ddisk = ProviderResult<DiskMetrics>.Ok(DemoData.Disk(_tick));
            long demoMs = Environment.TickCount64;
            _ui?.TryEnqueue(() => Commit(dcpu, dmem, dproc, dgpu, dnet, ddisk, demoMs));
            return;
        }

        var cpu = _cpu.Sample();
        var mem = _mem.Sample();
        var proc = _proc.Enumerate();
        var gpu = _gpu?.Sample() ?? ProviderResult<GpuMetrics>.NotAvailable("GPU performance counters unavailable");
        // This already runs on the background sampling thread (see RunAsync), never the UI
        // thread, so there is no responsiveness reason to sample this any less often than
        // everything else — it used to be skipped on odd ticks to save ~10-20ms of background
        // work, which made the Network page's rate stick for a full extra second between
        // updates and left it blank for up to 2 seconds after the app opened.
        var net = _net.Sample();

        var disk = _disk?.Sample() ?? ProviderResult<DiskMetrics>.NotAvailable("Windows' disk activity counters are not available");

        // Now, not when the UI thread gets to it: samples that queued up behind a busy window were
        // all stamped with the same time.
        long atMs = Environment.TickCount64;
        _ui?.TryEnqueue(() => Commit(cpu, mem, proc, gpu, net, disk, atMs));
    }

    /// <summary>Runs on the UI thread. Publishes the snapshot and raises <see cref="Updated"/>.</summary>
    private void Commit(
        ProviderResult<CpuMetrics> cpu,
        ProviderResult<MemoryMetrics> mem,
        ProcessSnapshot proc,
        ProviderResult<GpuMetrics> gpu,
        ProviderResult<NetworkMetrics> net,
        ProviderResult<DiskMetrics> disk,
        long atMs)
    {
        LastCpu = cpu;
        LastMemory = mem;
        LastProcesses = proc;
        LastGpu = gpu;
        LastNetwork = net;
        LastDisk = disk;
        long at = atMs * TimeSpan.TicksPerMillisecond;
        Activity.Add(proc, at);
        if (disk.Value is { } d)
        {
            DiskHistory.Add(d.ActivePercent, atMs); DiskReadHistory.Add(d.ReadBytesPerSec, atMs); DiskWriteHistory.Add(d.WriteBytesPerSec, atMs);
            DiskHour.Add(d.ActivePercent, at); DiskReadHour.Add(d.ReadBytesPerSec, at); DiskWriteHour.Add(d.WriteBytesPerSec, at);
            DiskSession.Add(d.ActivePercent);
            foreach (var u in d.Disks) Entry(_diskHistory, u.Number, () => new MetricRing(HistoryCapacity)).Add(u.ActivePercent, atMs);
            // Windows gives an unplugged disk's number to the next one plugged in, which then opened
            // on the other's chart. A disk that is only missing for a moment keeps its own.
            foreach (long number in _diskHistory.Keys.ToList())
            {
                if (d.Disks.Any(u => u.Number == number)) _diskMissing.Remove(number);
                else if ((_diskMissing[number] = _diskMissing.GetValueOrDefault(number) + 1) >= 3)
                {
                    _diskHistory.Remove(number);
                    _diskMissing.Remove(number);
                }
            }
        }
        if (net.Value is { } n)
        {
            NetDownHistory.Add(n.TotalReceiveBytesPerSec, atMs);
            NetUpHistory.Add(n.TotalSendBytesPerSec, atMs);
            NetDownHour.Add(n.TotalReceiveBytesPerSec, at); NetUpHour.Add(n.TotalSendBytesPerSec, at);
            NetDownSession.Add(n.TotalReceiveBytesPerSec); NetUpSession.Add(n.TotalSendBytesPerSec);
        }

        if (cpu.Value is { } c)
        {
            CpuHistory.Add(c.TotalUsagePercent, atMs);
            CpuHour.Add(c.TotalUsagePercent, at); CpuSession.Add(c.TotalUsagePercent);
        }
        if (mem.Value is { } m)
        {
            MemHistory.Add(m.UsedPercent, atMs);
            MemHour.Add(m.UsedPercent, at); MemSession.Add(m.UsedPercent);
        }
        if (gpu.Value is { } g)
        {
            GpuHistory.Add(g.UtilizationPercent, atMs);
            GpuHour.Add(g.UtilizationPercent, at); GpuSession.Add(g.UtilizationPercent);
            foreach (var au in g.Adapters)
            {
                var ring = Entry(_gpuAdapterHistory, au.Luid, () => new MetricRing(HistoryCapacity));
                ring.Add(au.UtilizationPercent, atMs);
                Entry(_gpuAdapterHour, au.Luid, () => new BucketedRing(HourBuckets, HourBucket)).Add(au.UtilizationPercent, at);
                // A GPU first seen now counts from now, which a new SessionStats does by itself.
                Entry(_gpuAdapterSession, au.Luid, () => new SessionStats()).Add(au.UtilizationPercent);
            }
        }

        if (_visible) RaiseUpdated();
    }

    /// <summary>
    /// Call every subscriber in turn, each on its own. A plain Invoke stopped at the first page
    /// handler that threw, so the pages after it in the list (the Home page, an open process
    /// inspector) missed that tick, and the exception came out of the dispatcher callback.
    /// </summary>
    private void RaiseUpdated()
    {
        if (Updated is not { } updated) return;
        foreach (var d in updated.GetInvocationList())
        {
            try { ((EventHandler)d)(this, EventArgs.Empty); }
            catch (Exception ex) { PowerX.App.App.Log("TelemetryHub.Updated", ex); }
        }
    }

    private sealed class Unsub(TelemetryHub hub, EventHandler handler) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            hub.Updated -= handler;
        }
    }
}
