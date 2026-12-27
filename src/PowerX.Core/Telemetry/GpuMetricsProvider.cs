using System.Management;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Microsoft.Extensions.Logging.Abstractions;
using PowerX.Core.Interop;

namespace PowerX.Core.Telemetry;

/// <summary>
/// GPU utilisation via PDH wildcard counters (\GPU Engine, \GPU Adapter Memory) — the same
/// source Task Manager uses. Adapter identity (name, LUID, real VRAM) comes from DXGI, which is
/// also what those counters key their per-adapter instance names on, so a machine with more than
/// one GPU gets a real breakdown instead of one blended number. Vendor temperature/power/clocks
/// are NOT exposed by any in-box API and are intentionally absent.
/// </summary>
public sealed class GpuMetricsProvider : IDisposable
{
    private readonly ILogger _log;
    private nint _query;
    private nint _engineCounter;
    private nint _dedicatedCounter;
    private nint _sharedCounter;
    private bool _primed;
    private bool _broken;
    private long _lastOpenAttemptMs;

    // Reused every tick: one entry per physical engine, and the known-LUID set.
    private readonly Dictionary<EngineKey, EngineSum> _perEngine = [];
    private readonly HashSet<long> _knownLuids = [];
    private readonly HashSet<long> _presentLuids = [];

    /// <summary>How long to wait before trying the counters again after they failed to open,
    /// and the least time between two rebuilds of the adapter list.</summary>
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private static readonly object AdapterLock = new();
    private static volatile IReadOnlyList<GpuAdapter>? _adapters;
    private static int _adaptersVersion;
    private static readonly AdapterRefreshPolicy Refresh = new(RetryInterval);

    private static long NowMs => Environment.TickCount64;

    public GpuMetricsProvider(ILogger<GpuMetricsProvider>? log = null)
    {
        _log = log ?? NullLogger<GpuMetricsProvider>.Instance;
        TryOpen();
    }

    private void TryOpen()
    {
        _lastOpenAttemptMs = NowMs;
        try
        {
            if (Pdh.PdhOpenQueryW(0, 0, out _query) != 0) { _query = 0; _broken = true; return; }
            // Without this counter there is nothing to show, and only _broken leads to another try.
            // It is missing while a display driver is being replaced.
            if (Pdh.PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _engineCounter) != 0)
            {
                CloseQuery();
                _broken = true;
                return;
            }
            Pdh.PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out _dedicatedCounter);
            Pdh.PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Shared Usage", 0, out _sharedCounter);
            Pdh.PdhCollectQueryData(_query);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PDH GPU query open failed");
            _broken = true;
        }
    }

    public ProviderResult<GpuMetrics> Sample()
    {
        if (_broken)
        {
            // The counters can be missing for a while after a driver install or a GPU reset (TDR)
            // and come back on their own. Opening them once at startup and never again left the
            // GPU page saying "unavailable" until PowerX was restarted.
            if (NowMs - _lastOpenAttemptMs < (long)RetryInterval.TotalMilliseconds)
                return ProviderResult<GpuMetrics>.NotAvailable("GPU performance counters unavailable");
            CloseQuery();
            _broken = false;
            _primed = false;
            TryOpen();
            // Opened just now, it has one reading. A second one microseconds later gave a made-up
            // load that went into the charts and the session's peak, so the figures start next time.
            return ProviderResult<GpuMetrics>.NotAvailable("GPU performance counters unavailable");
        }
        try
        {
            if (Pdh.PdhCollectQueryData(_query) != 0)
            {
                // A query that has stopped delivering is opened again like one that never opened.
                if (NowMs - _lastOpenAttemptMs >= (long)RetryInterval.TotalMilliseconds) _broken = true;
                return ProviderResult<GpuMetrics>.NotAvailable("No GPU counter data");
            }

            // Group engine utilisation by adapter LUID — embedded in every instance name
            // (…luid_0xHHHHHHHH_0xLLLLLLLL…) and the only way to tell two GPUs' numbers apart —
            // then by engine type. See GroupEngineLoads for how the numbers combine.
            var byProcess = new GpuProcessUsage();
            var byAdapterAndType = GroupEngineLoads(Pdh.ReadArray(_engineCounter), _perEngine, byProcess);

            var dedicatedByAdapter = SumByLuid(Pdh.ReadArray(_dedicatedCounter));
            var sharedByAdapter = SumByLuid(Pdh.ReadArray(_sharedCounter));

            // A driver update, a GPU reset or plugging in an eGPU gives the adapter a new LUID.
            // The list used to be read once and kept, so none of the counters matched it any more
            // and every adapter showed 0%. Counters for a LUID the list does not know mean the
            // list is out of date: read it again (at most every RetryInterval).
            var adapters = QueryAdapters();
            FillLuids(_knownLuids, adapters);
            // The other way round, an adapter with no counters at all may have been unplugged.
            _presentLuids.Clear();
            _presentLuids.UnionWith(byAdapterAndType.Keys);
            _presentLuids.UnionWith(dedicatedByAdapter.Keys);
            _presentLuids.UnionWith(sharedByAdapter.Keys);
            if (Refresh.ShouldRefresh(byAdapterAndType.Keys, _knownLuids, NowMs, _presentLuids))
            {
                adapters = RefreshAdapters();
                FillLuids(_knownLuids, adapters);
                Refresh.Refreshed(byAdapterAndType.Keys, _knownLuids, NowMs, _presentLuids);
            }
            if (Reading(adapters, byAdapterAndType, dedicatedByAdapter, sharedByAdapter, byProcess) is not { } metrics)
                return ProviderResult<GpuMetrics>.NotAvailable("Windows has no GPU usage counters for this PC");

            if (!_primed) { _primed = true; return ProviderResult<GpuMetrics>.Approximate(metrics, "priming"); }
            return ProviderResult<GpuMetrics>.Ok(metrics);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "GPU sample failed");
            return ProviderResult<GpuMetrics>.NotAvailable(ex.Message);
        }
    }

    /// <summary>
    /// One tick's figures, or null when there is not one engine counter: a driver without them (an
    /// old one, or many virtual machines) read as a GPU at 0%. An adapter with no counter of any
    /// kind is left out for the same reason; one that has only memory counters is idle.
    /// </summary>
    internal static GpuMetrics? Reading(IReadOnlyList<GpuAdapter> adapters,
        IReadOnlyDictionary<long, Dictionary<string, double>> byAdapterAndType,
        IReadOnlyDictionary<long, ulong> dedicatedByAdapter, IReadOnlyDictionary<long, ulong> sharedByAdapter,
        GpuProcessUsage? byProcess)
    {
        if (byAdapterAndType.Count == 0) return null;

        var perAdapter = new List<GpuAdapterUsage>(adapters.Count);
        foreach (var a in adapters)
        {
            if (a.Luid == 0) continue;
            if (!byAdapterAndType.ContainsKey(a.Luid) && !dedicatedByAdapter.ContainsKey(a.Luid)
                && !sharedByAdapter.ContainsKey(a.Luid)) continue;
            var engines = ToEngineLoads(byAdapterAndType.GetValueOrDefault(a.Luid));
            perAdapter.Add(new GpuAdapterUsage
            {
                Luid = a.Luid,
                Name = a.Name,
                UtilizationPercent = engines.Count > 0 ? engines[0].Percent : 0,
                Engines = engines,
                DedicatedMemoryUsed = dedicatedByAdapter.GetValueOrDefault(a.Luid),
                DedicatedMemoryTotal = a.DedicatedMemoryTotal,
                SharedMemoryUsed = sharedByAdapter.GetValueOrDefault(a.Luid),
            });
        }

        // Combined view across every adapter — what the Home tile and the GPU page's hero
        // gauge show. The busiest adapter's engine of each type, not a sum: two GPUs each
        // 60% busy are not one GPU at 100%.
        var blendedByType = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var byType in byAdapterAndType.Values)
            foreach (var (type, value) in byType)
                blendedByType[type] = Math.Max(blendedByType.GetValueOrDefault(type), value);
        var blendedEngines = ToEngineLoads(blendedByType);

        ulong dedicatedTotal = 0, sharedTotal = 0;
        foreach (ulong v in dedicatedByAdapter.Values) dedicatedTotal += v;
        foreach (ulong v in sharedByAdapter.Values) sharedTotal += v;

        return new GpuMetrics
        {
            UtilizationPercent = blendedEngines.Count > 0 ? blendedEngines[0].Percent : 0,
            Engines = blendedEngines,
            DedicatedMemoryUsed = dedicatedTotal,
            SharedMemoryUsed = sharedTotal,
            Timestamp = DateTimeOffset.UtcNow,
            Adapters = perAdapter,
            ByProcess = byProcess,
        };
    }

    internal readonly record struct EngineKey(long Luid, int Phys, int Engine);
    internal record struct EngineSum(string Type, double Percent);

    /// <summary>
    /// Per adapter LUID, the load of each engine type. Like Task Manager: the per-process
    /// instances of one physical engine (same LUID, phys_ and eng_) add up to that engine's load,
    /// and an engine type's load is its busiest engine's — not the sum over every engine of that
    /// type, which made a GPU with two Copy or Video engines read up to twice its real use.
    /// <paramref name="perEngine"/> is scratch space, cleared here, so a tick allocates nothing
    /// per counter instance.
    /// </summary>
    internal static Dictionary<long, Dictionary<string, double>> GroupEngineLoads(
        IReadOnlyList<(string Name, double Value)> samples, Dictionary<EngineKey, EngineSum> perEngine,
        GpuProcessUsage? byProcess = null)
    {
        perEngine.Clear();
        for (int i = 0; i < samples.Count; i++)
        {
            var (name, value) = samples[i];
            var key = new EngineKey(ParseLuid(name), ParseIndex(name, "_phys_"), ParseIndex(name, "_eng_"));
            ref var sum = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(perEngine, key, out bool existed);
            if (!existed) sum.Type = ParseEngineType(name);
            sum.Percent += value;
            if (value > 0) byProcess?.Add(ParseIndex(name, "pid_"), key, value);
        }

        var result = new Dictionary<long, Dictionary<string, double>>();
        foreach (var (key, sum) in perEngine)
        {
            if (!result.TryGetValue(key.Luid, out var byType))
                result[key.Luid] = byType = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            byType[sum.Type] = Math.Max(byType.GetValueOrDefault(sum.Type), sum.Percent);
        }
        return result;
    }

    /// <summary>The number after <paramref name="marker"/> (e.g. <c>_eng_</c>) in an instance
    /// name, or -1 when there is none, so such instances still group together.</summary>
    internal static int ParseIndex(string instance, string marker)
    {
        int i = instance.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return -1;
        var rest = instance.AsSpan(i + marker.Length);
        int len = 0;
        while (len < rest.Length && char.IsAsciiDigit(rest[len])) len++;
        return len > 0 && int.TryParse(rest[..len], out int n) ? n : -1;
    }

    private static List<GpuEngineLoad> ToEngineLoads(Dictionary<string, double>? byType)
    {
        var engines = new List<GpuEngineLoad>(byType?.Count ?? 0);
        if (byType is null) return engines;
        foreach (var (type, value) in byType)
            engines.Add(new GpuEngineLoad(type, Math.Clamp(value, 0, 100)));
        engines.Sort(static (a, b) =>
        {
            int byLoad = b.Percent.CompareTo(a.Percent);
            return byLoad != 0 ? byLoad : string.CompareOrdinal(a.Engine, b.Engine);
        });
        return engines;
    }

    private static void FillLuids(HashSet<long> set, IReadOnlyList<GpuAdapter> adapters)
    {
        set.Clear();
        foreach (var a in adapters) set.Add(a.Luid);
    }

    private static Dictionary<long, ulong> SumByLuid(IEnumerable<(string Name, double Value)> items)
    {
        var result = new Dictionary<long, ulong>();
        foreach (var (name, value) in items)
        {
            long luid = ParseLuid(name);
            result[luid] = result.GetValueOrDefault(luid) + (ulong)Math.Max(0, value);
        }
        return result;
    }

    /// <summary>Extracts the adapter LUID from a PDH GPU-counter instance name, e.g.
    /// <c>pid_1234_luid_0x00000000_0x0001E92C_phys_0_eng_0_engtype_3D</c> or
    /// <c>luid_0x00000000_0x0001E92C_phys_0</c>. 0 (never a real LUID) if the segment is missing
    /// or malformed, so a garbled instance name groups harmlessly instead of throwing.</summary>
    internal static long ParseLuid(string instanceName)
    {
        int i = instanceName.IndexOf("luid_0x", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return 0;
        var rest = instanceName.AsSpan(i + "luid_0x".Length);
        int sep = rest.IndexOf('_');
        if (sep < 0) return 0;
        if (!uint.TryParse(rest[..sep], System.Globalization.NumberStyles.HexNumber, null, out uint high)) return 0;
        var afterSep = rest[(sep + 1)..];
        if (afterSep.Length < 2 || afterSep[0] != '0' || (afterSep[1] != 'x' && afterSep[1] != 'X')) return 0;
        afterSep = afterSep[2..];
        int end = afterSep.IndexOf('_');
        var lowSpan = end < 0 ? afterSep : afterSep[..end];
        if (!uint.TryParse(lowSpan, System.Globalization.NumberStyles.HexNumber, null, out uint low)) return 0;
        return ((long)high << 32) | low;
    }

    /// <summary>The friendly engine type of a PDH GPU-engine instance name (the text after
    /// <c>engtype_</c>). Runs for every engine instance of every process on every tick, so the
    /// known types are matched on the span and returned as constants; only an unknown type
    /// allocates a string.</summary>
    internal static string ParseEngineType(string instance)
    {
        int i = instance.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return "Other";
        var raw = instance.AsSpan(i + 8).Trim();
        return raw switch
        {
            "3D" => "3D",
            "VideoDecode" => "Video Decode",
            "VideoEncode" => "Video Encode",
            "VideoProcessing" => "Video Processing",
            "Copy" => "Copy",
            "Compute" => "Compute",
            "Security" => "Security",
            _ => raw.ToString(),
        };
    }

    /// <summary>Every real display adapter, cheapest call first (DXGI, ~1 ms) merged with WMI's
    /// driver version and current display mode where a name match is found. Cached; rebuilt by
    /// <see cref="Sample"/> when the counters name an adapter the list does not have.</summary>
    public static IReadOnlyList<GpuAdapter> QueryAdapters()
    {
        if (_adapters is { } cached) return cached;
        lock (AdapterLock) return _adapters ??= BuildAdapterList();
    }

    /// <summary>Goes up by one each time the adapter list changes, so a page that built its
    /// adapter picker from an older list knows to build it again.</summary>
    public static int AdaptersVersion => Volatile.Read(ref _adaptersVersion);

    private static IReadOnlyList<GpuAdapter> RefreshAdapters()
    {
        lock (AdapterLock)
        {
            var fresh = BuildAdapterList();
            var old = _adapters;
            bool changed = old is null || !old.Select(a => a.Luid).SequenceEqual(fresh.Select(a => a.Luid));
            _adapters = fresh;
            if (changed) Interlocked.Increment(ref _adaptersVersion);
            return fresh;
        }
    }

    private static IReadOnlyList<GpuAdapter> BuildAdapterList()
    {
        var deduped = SelectRealAdapters(Dxgi.EnumerateAdapters());

        var wmi = QueryWmiAdapters();

        var list = new List<GpuAdapter>();
        foreach (var (d, displayName) in deduped)
        {
            var match = MatchByName(wmi, d.Description);
            list.Add(new GpuAdapter
            {
                Name = displayName,
                Luid = d.Luid,
                DedicatedMemoryTotal = d.DedicatedVideoMemory,
                DriverVersion = match?.DriverVersion ?? "",
                VideoProcessor = match?.VideoProcessor ?? "",
                CurrentResolution = match?.CurrentResolution ?? default,
                RefreshHz = match?.RefreshHz ?? 0,
            });
        }

        // DXGI found nothing (very old GPU/driver, or DXGI 1.1 unavailable) — fall back to the
        // WMI-only view so the page still shows something rather than an empty adapter list.
        if (list.Count == 0)
            list.AddRange(wmi.Select(w => new GpuAdapter
            {
                Name = w.Name, Luid = 0, DedicatedMemoryTotal = w.DedicatedMemoryTotal,
                DriverVersion = w.DriverVersion, VideoProcessor = w.VideoProcessor,
                CurrentResolution = w.CurrentResolution, RefreshHz = w.RefreshHz,
            }));

        return list;
    }

    /// <summary>The WMI adapter with this name; a partial match counts only when no name is equal,
    /// or an "RTX 4070" next to an "RTX 4070 Ti" got the other card's driver version and mode.</summary>
    internal static GpuAdapter? MatchByName(IReadOnlyList<GpuAdapter> wmi, string description) =>
        wmi.FirstOrDefault(w => string.Equals(w.Name, description, StringComparison.OrdinalIgnoreCase))
        ?? wmi.FirstOrDefault(w =>
            w.Name.Contains(description, StringComparison.OrdinalIgnoreCase)
            || description.Contains(w.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The hardware adapters to list, each with the name to show. A virtual/indirect-display
    /// driver (VR compositor, remote-desktop GPU passthrough) can enumerate the same card again
    /// under a second LUID with less (often no) VRAM, so of the adapters sharing a name only those
    /// with that name's most VRAM are kept. Two identical GPUs both have it and both stay — they
    /// used to collapse into one — and the second and later are named "Name (2)", "Name (3)" so a
    /// picker can tell them apart. Adapters are keyed by LUID; DXGI order is kept.
    /// </summary>
    internal static List<(DxgiAdapter Adapter, string Name)> SelectRealAdapters(IReadOnlyList<DxgiAdapter> dxgi)
    {
        var maxVram = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in dxgi)
            if (!a.IsSoftwareOrRemote)
                maxVram[a.Description] = Math.Max(maxVram.GetValueOrDefault(a.Description), a.DedicatedVideoMemory);

        var seenLuids = new HashSet<long>();
        var countByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(DxgiAdapter, string)>();
        foreach (var a in dxgi)
        {
            if (a.IsSoftwareOrRemote || a.DedicatedVideoMemory < maxVram[a.Description] || !seenLuids.Add(a.Luid))
                continue;
            int n = countByName[a.Description] = countByName.GetValueOrDefault(a.Description) + 1;
            result.Add((a, n == 1 ? a.Description : $"{a.Description} ({n})"));
        }
        return result;
    }

    private static IReadOnlyList<GpuAdapter> QueryWmiAdapters()
    {
        var list = new List<GpuAdapter>();
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT Name, DriverVersion, AdapterRAM, VideoProcessor, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController");
            foreach (var o in s.Get())
            {
                string name = o["Name"]?.ToString()?.Trim() ?? "Display adapter";
                // Win32_VideoController.AdapterRAM is a signed 32-bit field — it saturates at 4 GB,
                // so a 16 GB card reads "4 GB". DXGI (above) gives the real value; this is only
                // used as a last-resort fallback or for the registry-free metadata fields.
                ulong wmiRam = o["AdapterRAM"] is not null ? unchecked((ulong)Convert.ToInt64(o["AdapterRAM"])) : 0;
                list.Add(new GpuAdapter
                {
                    Name = name,
                    DriverVersion = o["DriverVersion"]?.ToString() ?? "",
                    DedicatedMemoryTotal = wmiRam,
                    VideoProcessor = o["VideoProcessor"]?.ToString() ?? "",
                    CurrentResolution = (ToInt(o["CurrentHorizontalResolution"]), ToInt(o["CurrentVerticalResolution"])),
                    RefreshHz = ToInt(o["CurrentRefreshRate"]),
                });
            }
        }
        catch (Exception) { /* WMI unavailable or stopped (ManagementException, COMException) */ }
        return list;
    }

    /// <summary>
    /// A display-mode field. CurrentRefreshRate is unsigned and 0xFFFFFFFF means "the adapter's
    /// default rate"; converting that overflowed, and the exception took the whole GPU sample with it.
    /// </summary>
    internal static int ToInt(object? v) =>
        long.TryParse(v?.ToString(), out long n) && n is > 0 and <= int.MaxValue ? (int)n : 0;

    private void CloseQuery()
    {
        if (_query != 0) { Pdh.PdhCloseQuery(_query); _query = 0; }
    }

    public void Dispose() => CloseQuery();
}

/// <summary>
/// When the GPU adapter list should be read again: the counters carry a LUID the list does not
/// have, and the last rebuild was at least <c>minInterval</c> ago. A LUID that is still unknown
/// right after a rebuild (a software or remote adapter, or a duplicate the list folds away) is
/// remembered and ignored, so it cannot cause a rebuild every interval for ever.
/// <para>
/// Also when a listed adapter no longer has any counter: an eGPU that was unplugged otherwise
/// stayed on the GPU page, at 0%, until PowerX was restarted. One that Windows still lists after
/// the rebuild (a graphics card that is switched off) is remembered the same way until it is back.
/// </para>
/// </summary>
internal sealed class AdapterRefreshPolicy(TimeSpan minInterval)
{
    private readonly HashSet<long> _ignored = [];
    private readonly HashSet<long> _idle = [];
    private long _lastRefreshMs = long.MinValue / 2;

    /// <param name="present">Every LUID that has a counter of any kind; null to skip the check for removed adapters.</param>
    public bool ShouldRefresh(IEnumerable<long> counterLuids, IReadOnlySet<long> known, long nowMs, IReadOnlySet<long>? present = null)
    {
        if (present is not null) _idle.ExceptWith(present);
        if (nowMs - _lastRefreshMs < (long)minInterval.TotalMilliseconds) return false;
        lock (_ignored)
            return counterLuids.Any(l => l != 0 && !known.Contains(l) && !_ignored.Contains(l))
                || Missing(known, present).Any(l => !_idle.Contains(l));
    }

    /// <summary>Listed adapters without a counter. None when nothing has one: then it is the
    /// counters that are missing, not the adapters.</summary>
    private static IEnumerable<long> Missing(IReadOnlySet<long> known, IReadOnlySet<long>? present) =>
        present is null || !present.Any(l => l != 0) ? [] : known.Where(l => l != 0 && !present.Contains(l));

    public void Refreshed(IEnumerable<long> counterLuids, IReadOnlySet<long> knownAfter, long nowMs, IReadOnlySet<long>? present = null)
    {
        _idle.UnionWith(Missing(knownAfter, present));
        _lastRefreshMs = nowMs;
        lock (_ignored)
            foreach (long l in counterLuids)
                if (l != 0 && !knownAfter.Contains(l)) _ignored.Add(l);
    }
}
