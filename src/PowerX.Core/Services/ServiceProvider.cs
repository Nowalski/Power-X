using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;
using PowerX.Core.Interop;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;

namespace PowerX.Core.Services;

public enum ServiceStartMode2 { Boot, System, Automatic, AutomaticDelayed, Manual, Disabled, Unknown }

public sealed record ServiceEntry
{
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public string Description { get; init; } = "";
    public required ServiceControllerStatus? Status { get; init; }
    public required ServiceStartMode2 StartMode { get; init; }
    public required bool CanStop { get; init; }
    public string Account { get; init; } = "";
    public string ImagePath { get; init; } = "";
    public bool IsCritical { get; init; }

    public string StatusText => Status switch
    {
        ServiceControllerStatus.Running => "Running",
        ServiceControllerStatus.Stopped => "Stopped",
        ServiceControllerStatus.Paused => "Paused",
        ServiceControllerStatus.StartPending => "Starting…",
        ServiceControllerStatus.StopPending => "Stopping…",
        ServiceControllerStatus.PausePending => "Pausing…",
        ServiceControllerStatus.ContinuePending => "Resuming…",
        _ => "Unknown",
    };

    public bool IsStopped => Status == ServiceControllerStatus.Stopped;

    public string StartModeText => StartMode switch
    {
        ServiceStartMode2.Automatic => "Automatic",
        ServiceStartMode2.AutomaticDelayed => "Automatic (delayed)",
        ServiceStartMode2.Manual => "Manual",
        ServiceStartMode2.Disabled => "Disabled",
        ServiceStartMode2.Boot => "Boot",
        ServiceStartMode2.System => "System",
        _ => "Unknown",
    };
}

/// <summary>
/// A modern front end for the common <c>services.msc</c> workflows. Start/stop go through
/// <see cref="ServiceController"/>; start-type changes go through the Service Control Manager
/// (see <see cref="SetStartMode"/> for why not the registry). Known-critical services are
/// flagged so the UI can warn before stopping them.
/// </summary>
public static class ServiceProvider
{
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "Dhcp", "Dnscache", "LSM", "Power", "PlugPlay",
        "BrokerInfrastructure", "SamSs", "Schedule", "EventLog", "ProfSvc", "gpsvc",
        "Winmgmt", "CryptSvc", "BFE", "mpssvc", "WinDefend", "wscsvc", "UserManager",
        "CoreMessagingRegistrar", "SystemEventsBroker", "nsi", "Netman", "NlaSvc", "netprofm",
        "AudioEndpointBuilder", "Audiosrv", "Themes", "ShellHWDetection", "TrustedInstaller",
    };

    public static IReadOnlyList<ServiceEntry> Enumerate()
    {
        var result = new List<ServiceEntry>();
        foreach (var sc in ServiceController.GetServices())
        {
            try
            {
                // A service whose key refuses to be read is still a service: list it with an
                // unknown start type instead of leaving it out.
                (ServiceStartMode2 mode, string account, string image, string description) config =
                    (ServiceStartMode2.Unknown, "", "", "");
                try { config = ReadConfig(sc.ServiceName); }
                catch (Exception ex) when (Programs.InstalledPrograms.IsUnreadable(ex)) { }
                var (mode, account, image, description) = config;
                result.Add(new ServiceEntry
                {
                    Name = sc.ServiceName,
                    DisplayName = sc.DisplayName,
                    Description = description,
                    Status = SafeStatus(() => sc.Status),
                    StartMode = mode,
                    CanStop = SafeCanStop(sc),
                    Account = account,
                    ImagePath = image,
                    IsCritical = Critical.Contains(sc.ServiceName),
                });
            }
            catch (Exception) { /* transient — skip this service */ }
            finally { sc.Dispose(); }
        }
        return result.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static ActionResult Start(string name) => Control(name, sc =>
    {
        var wait = TimeSpan.FromSeconds(20);
        switch (StartPlan(sc.Status))
        {
            case StartStep.None:
                return;
            case StartStep.WaitForRunning:
                sc.WaitForStatus(ServiceControllerStatus.Running, wait);
                return;
            case StartStep.Continue:
                if (sc.Status == ServiceControllerStatus.PausePending) sc.WaitForStatus(ServiceControllerStatus.Paused, wait);
                sc.Continue();
                sc.WaitForStatus(ServiceControllerStatus.Running, wait);
                return;
            case StartStep.StartAfterStopped:
                sc.WaitForStatus(ServiceControllerStatus.Stopped, wait);
                goto default;
            default:
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, wait);
                return;
        }
    });

    public static ActionResult Stop(string name) => Control(name, sc =>
    {
        var status = sc.Status;
        if (status is ServiceControllerStatus.Stopped) return;
        // Already on its way down: asking again fails with "cannot accept control messages".
        if (status is not ServiceControllerStatus.StopPending) sc.Stop();
        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
    });

    internal enum StartStep { None, WaitForRunning, Continue, StartAfterStopped, Start }

    /// <summary>
    /// How to bring a service in <paramref name="status"/> to Running. Start used to call
    /// StartService for anything not already Running, which Windows refuses with "An instance of
    /// the service is already running" for a paused service (that needs Continue) and for one that
    /// is still starting, and with "cannot accept control messages" for one that is stopping.
    /// The Services page shows the Start button for all three.
    /// </summary>
    internal static StartStep StartPlan(ServiceControllerStatus status) => status switch
    {
        ServiceControllerStatus.Running => StartStep.None,
        ServiceControllerStatus.StartPending or ServiceControllerStatus.ContinuePending => StartStep.WaitForRunning,
        ServiceControllerStatus.Paused or ServiceControllerStatus.PausePending => StartStep.Continue,
        ServiceControllerStatus.StopPending => StartStep.StartAfterStopped,
        _ => StartStep.Start,
    };

    /// <summary>
    /// Stop and start a service. <see cref="ServiceController.Stop()"/> stops every running
    /// service that depends on this one first, and this used to start only the service itself,
    /// so a restart left its dependents stopped. The ones that were running are started again,
    /// in start order, the way services.msc's Restart does it.
    /// </summary>
    public static ActionResult Restart(string name)
    {
        var snapshot = RunningDependents(name);
        if (snapshot.Value is not { } dependents)
            return ActionResult.Fail(snapshot.Detail ?? "Could not check dependent services.");
        // A disabled service can be running, but once stopped Windows refuses to start it.
        foreach (var service in dependents.Prepend(name))
        {
            try
            {
                using var sc = new ServiceController(service);
                if (sc.StartType == System.ServiceProcess.ServiceStartMode.Disabled)
                    return ActionResult.Fail($"{service} is disabled and could not start again. No services were stopped.");
            }
            catch (Exception ex)
            {
                return ActionResult.Fail($"Could not check the start type for {service}. No services were stopped. {ex.Message}");
            }
        }
        return FinishRestart(Stop(name), dependents, () =>
        {
            Thread.Sleep(500);
            return Start(name);
        }, Start);
    }

    internal static ActionResult FinishRestart(ActionResult stopped, IReadOnlyList<string> dependents,
        Func<ActionResult> start, Func<string, ActionResult> startDependent)
    {
        // Stop already succeeds for a stopped service. A failure is a failure in every
        // language, even if its message happens to contain the word "already".
        if (stopped.Success)
        {
            var started = start();
            if (!started.Success)
                return ActionResult.Fail($"The service stopped but could not start again. {started.Message}"
                    + (dependents.Count == 0 ? "" : $" These dependent services were not restarted: {string.Join(", ", dependents)}."));
        }

        // Windows stops dependents first, so try to restore them even if the service
        // itself refused to stop. Keep the original failure visible as well.
        var failed = new List<string>();
        foreach (var dependent in dependents)
            if (!startDependent(dependent).Success) failed.Add(dependent);
        if (failed.Count == 0) return stopped;
        string outcome = stopped.Success ? "The service restarted." : $"The service could not stop. {stopped.Message}";
        return ActionResult.Fail($"{outcome} These dependent services could not be restarted: {string.Join(", ", failed)}.");
    }

    /// <summary>Stop cascades to indirect dependents too. Capture the whole running tree
    /// before stopping anything, in the order needed to bring it back.</summary>
    public static ProviderResult<IReadOnlyList<string>> RunningDependents(string name)
        => RunningDependents(name, DirectDependents);

    private static IReadOnlyList<string> DirectDependents(string name)
    {
        using var sc = new ServiceController(name);
        var children = sc.DependentServices;
        try
        {
            return children.Where(d => d.Status != ServiceControllerStatus.Stopped)
                .Select(d => d.ServiceName).ToList();
        }
        finally
        {
            foreach (var child in children) child.Dispose();
        }
    }

    internal static ProviderResult<IReadOnlyList<string>> RunningDependents(string name,
        Func<string, IReadOnlyList<string>> direct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        var running = new List<string>();
        void Visit(string parent)
        {
            foreach (var child in direct(parent))
            {
                if (!seen.Add(child)) continue;
                Visit(child);
                running.Add(child);
            }
        }
        try { Visit(name); }
        catch (Exception ex)
        {
            return ProviderResult<IReadOnlyList<string>>.NotAvailable(
                $"Could not check which services would stop with {name}. No services were stopped. {ex.Message}");
        }
        running.Reverse();
        return ProviderResult<IReadOnlyList<string>>.Ok(running);
    }

    /// <summary>
    /// What to say before a service is stopped or restarted, or null when there is nothing to
    /// warn about. Stopping a service stops every running service that depends on it, which
    /// services.msc asks about and PowerX did without a word.
    /// </summary>
    /// <param name="dependents">The names to show for the running services that depend on it.</param>
    public static string? StopWarning(bool critical, IReadOnlyList<string> dependents, bool restart)
    {
        var parts = new List<string>();
        if (critical)
            parts.Add(restart ? "This is a core Windows service."
                : "This is a core Windows service. Stopping it can make the system unstable until you restart.");
        if (dependents.Count > 0)
        {
            const int shown = 8;
            string list = string.Join("\n", dependents.Take(shown).Select(d => "• " + d));
            if (dependents.Count > shown) list += $"\nand {dependents.Count - shown} more";
            parts.Add((restart ? "These running services depend on it and are restarted too:"
                : "These running services depend on it and stop too:") + "\n" + list);
        }
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>
    /// Change a service's start type through the Service Control Manager.
    ///
    /// This used to write the service's <c>Start</c> and <c>DelayedAutoStart</c> registry values
    /// directly. The SCM keeps its own in-memory copy of every service's configuration and only
    /// reads the registry at boot, so that write did nothing until the next restart: services.msc
    /// and <c>sc qc</c> kept showing the old start type, and a service set to Disabled could still
    /// be started. ChangeServiceConfig updates the SCM and the registry together.
    ///
    /// Boot and System start types are only valid for drivers; the SCM rejects them for an
    /// ordinary service and that error is passed through rather than second-guessed here.
    /// </summary>
    public static ActionResult SetStartMode(string name, ServiceStartMode2 mode)
    {
        uint startType;
        switch (mode)
        {
            case ServiceStartMode2.Boot: startType = 0; break;
            case ServiceStartMode2.System: startType = 1; break;
            case ServiceStartMode2.Automatic or ServiceStartMode2.AutomaticDelayed: startType = 2; break;
            case ServiceStartMode2.Manual: startType = 3; break;
            case ServiceStartMode2.Disabled: startType = 4; break;
            default: return ActionResult.Fail("Unknown start type.");
        }

        nint scm = ServiceNative.OpenSCManagerW(null, null, ServiceNative.SC_MANAGER_CONNECT);
        if (scm == 0) return ActionResult.Fail(ScmError(Marshal.GetLastPInvokeError()));
        try
        {
            nint svc = ServiceNative.OpenServiceW(scm, name, ServiceNative.SERVICE_CHANGE_CONFIG);
            if (svc == 0) return ActionResult.Fail(ScmError(Marshal.GetLastPInvokeError()));
            try
            {
                if (!ServiceNative.ChangeServiceConfigW(svc,
                        ServiceNative.SERVICE_NO_CHANGE, startType, ServiceNative.SERVICE_NO_CHANGE,
                        null, null, 0, null, null, null, null))
                    return ActionResult.Fail(ScmError(Marshal.GetLastPInvokeError()));

                // The delayed flag is separate from the start type. Set it only for Automatic
                // (delayed); otherwise clear it, so a service moved off delayed start does not come
                // back delayed the next time someone picks plain Automatic.
                bool delayed = mode == ServiceStartMode2.AutomaticDelayed;
                var info = new ServiceNative.SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = delayed ? 1 : 0 };
                if (!ServiceNative.ChangeServiceConfig2W(svc, ServiceNative.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref info)
                    && delayed)
                {
                    // Clearing can fail on services that do not support the flag. That does not
                    // matter once the start type itself changed. Failing to set it does matter:
                    // the user asked for a delayed start and did not get one.
                    return ActionResult.Fail(
                        "The start type was set to Automatic, but Windows did not accept the delayed start: "
                        + ScmError(Marshal.GetLastPInvokeError()));
                }
                return ActionResult.Ok;
            }
            finally { ServiceNative.CloseServiceHandle(svc); }
        }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
        finally { ServiceNative.CloseServiceHandle(scm); }
    }

    /// <summary>
    /// Set only the SCM start type (0-4, as the service's <c>Start</c> registry value), leaving
    /// the delayed-start flag alone. For callers that snapshot and put back the raw value, such
    /// as <see cref="PowerX.Core.Diagnostics.WindowsUpdateControl"/>: going through
    /// <see cref="SetStartMode"/> would clear a delayed start (UsoSvc's default) on the way back.
    /// </summary>
    public static ActionResult SetStartType(string name, int startType)
    {
        if (startType is < 0 or > 4) return ActionResult.Fail("Unknown start type.");
        nint scm = ServiceNative.OpenSCManagerW(null, null, ServiceNative.SC_MANAGER_CONNECT);
        if (scm == 0) return ActionResult.Fail(ScmError(Marshal.GetLastPInvokeError()));
        try
        {
            nint svc = ServiceNative.OpenServiceW(scm, name, ServiceNative.SERVICE_CHANGE_CONFIG);
            if (svc == 0) return ActionResult.Fail(ScmError(Marshal.GetLastPInvokeError()));
            try
            {
                return ServiceNative.ChangeServiceConfigW(svc,
                        ServiceNative.SERVICE_NO_CHANGE, (uint)startType, ServiceNative.SERVICE_NO_CHANGE,
                        null, null, 0, null, null, null, null)
                    ? ActionResult.Ok
                    : ActionResult.Fail(ScmError(Marshal.GetLastPInvokeError()));
            }
            finally { ServiceNative.CloseServiceHandle(svc); }
        }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
        finally { ServiceNative.CloseServiceHandle(scm); }
    }

    /// <summary>
    /// The start type the SCM is using right now (0-4), and whether the service is running; null
    /// when the service does not exist or cannot be queried. This can differ from the registry's
    /// <c>Start</c> value: a direct registry write only reaches the SCM at the next boot.
    /// </summary>
    public static (int StartType, bool Running)? LiveState(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            int start = sc.StartType switch
            {
                ServiceStartMode.Boot => 0,
                ServiceStartMode.System => 1,
                ServiceStartMode.Automatic => 2,
                ServiceStartMode.Manual => 3,
                ServiceStartMode.Disabled => 4,
                _ => -1,
            };
            bool running = sc.Status is not ServiceControllerStatus.Stopped;
            return (start, running);
        }
        catch (Exception) { return null; }
    }

    // ---------------------------------------------------------------- internals

    private static string ScmError(int error) => error switch
    {
        ServiceNative.ERROR_ACCESS_DENIED => "Windows denied access to this service.",
        ServiceNative.ERROR_SERVICE_DOES_NOT_EXIST => "Service not found.",
        _ => new Win32Exception(error).Message,
    };

    private static ActionResult Control(string name, Action<ServiceController> act)
    {
        try
        {
            using var sc = new ServiceController(name);
            act(sc);
            return ActionResult.Ok;
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception w)
        {
            return ActionResult.Fail(w.NativeErrorCode == 5 ? "Windows denied access to this service." : w.Message);
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            return ActionResult.Fail("The service did not respond in time.");
        }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    private static (ServiceStartMode2 mode, string account, string image, string description) ReadConfig(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        if (key is null) return (ServiceStartMode2.Unknown, "", "", "");

        int start = key.GetValue("Start") is int s ? s : -1;
        bool delayed = key.GetValue("DelayedAutoStart") is 1;
        var mode = start switch
        {
            0 => ServiceStartMode2.Boot,
            1 => ServiceStartMode2.System,
            2 => delayed ? ServiceStartMode2.AutomaticDelayed : ServiceStartMode2.Automatic,
            3 => ServiceStartMode2.Manual,
            4 => ServiceStartMode2.Disabled,
            _ => ServiceStartMode2.Unknown,
        };

        string account = key.GetValue("ObjectName")?.ToString() ?? "";
        string image = key.GetValue("ImagePath")?.ToString() ?? "";
        string description = key.GetValue("Description")?.ToString() ?? "";
        if (description.StartsWith('@')) description = ResolveIndirect(description);
        return (mode, account, image, description);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> IndirectCache = new(StringComparer.Ordinal);

    /// <summary>
    /// The text behind a service description stored as a resource reference
    /// ("@%SystemRoot%\system32\wuaueng.dll,-106"), which is how nearly every Windows service
    /// stores it. Those used to be blanked, so the Services page showed no description (and its
    /// filter found nothing by description) for almost every built-in service. Resolved the way
    /// services.msc does, through SHLoadIndirectString; when that fails, the fallback text an INF
    /// reference carries after ';' ("@oem3.inf,%Desc%;Realtek audio service"), else empty.
    /// </summary>
    internal static string ResolveIndirect(string raw, Func<string, string?>? load = null)
    {
        if (!raw.StartsWith('@')) return raw;
        return IndirectCache.GetOrAdd(raw, r =>
        {
            string? loaded = null;
            try { loaded = (load ?? LoadIndirect)(r); }
            catch (Exception) { /* not Windows, or a missing resource DLL */ }
            if (!string.IsNullOrWhiteSpace(loaded) && !loaded.StartsWith('@')) return loaded.Trim();
            int semi = r.IndexOf(';');
            return semi >= 0 ? r[(semi + 1)..].Trim() : "";
        });
    }

    private static string? LoadIndirect(string raw)
    {
        var sb = new System.Text.StringBuilder(1024);
        return SHLoadIndirectString(raw, sb, sb.Capacity, 0) == 0 ? sb.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(string source, System.Text.StringBuilder outBuf, int cchOutBuf, nint reserved);

    internal static ServiceControllerStatus? SafeStatus(Func<ServiceControllerStatus> read)
    {
        try { return read(); }
        catch (Exception) { return null; }
    }

    private static bool SafeCanStop(ServiceController sc)
    {
        try { return sc.CanStop; }
        catch { return false; }
    }
}
