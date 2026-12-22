using System.Text.Json;
using Microsoft.Win32;
using PowerX.Core.Processes;
using PowerX.Core.Services;
using PowerX.Core.Startup;

namespace PowerX.Core.Diagnostics;

public enum WindowsUpdateState { Normal, Paused, Disabled }

/// <param name="RestartNeeded">A change is written but Windows only applies it at the next boot:
/// an update service's start type in the registry differs from the one the Service Control
/// Manager is using, or a service set to disabled is still running.</param>
public sealed record WindowsUpdateStatus(WindowsUpdateState State, DateTimeOffset? PausedUntil, int MaxPauseDays,
                                         bool RestartNeeded = false);

/// <summary>One update service as the registry (<c>Start</c>, -1 when the key is missing) and the
/// Service Control Manager (null when it cannot be queried) see it.</summary>
public sealed record WuServiceState(string Name, int RegistryStart, int? LiveStart, bool Running);

/// <summary>
/// Pause / disable / restore Windows Update using documented UX settings, Group Policy keys,
/// service start-type values and the Update scheduled tasks. "Disable" is a security trade-off;
/// <see cref="Restore"/> puts every one of those back.
/// </summary>
public static class WindowsUpdateControl
{
    private const string Ux = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    private const string AuPolicy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
    private const string WuPolicy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string Services = @"SYSTEM\CurrentControlSet\Services";

    private static readonly string[] UpdateServices = ["wuauserv", "UsoSvc", "WaaSMedicSvc", "uhssvc"];

    private static readonly string[] UpdateTasks =
    [
        @"\Microsoft\Windows\WindowsUpdate\Scheduled Start",
        @"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan",
        @"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan Static Task",
        @"\Microsoft\Windows\UpdateOrchestrator\UpdateModelTask",
        @"\Microsoft\Windows\UpdateOrchestrator\USO_UxBroker",
        @"\Microsoft\Windows\WaaSMedic\PerformRemediation",
        @"\Microsoft\Windows\InstallService\ScanForUpdates",
        @"\Microsoft\Windows\InstallService\ScanForUpdatesAsUser",
    ];

    public const string RestartNeededText = "Restart needed for this to take effect.";

    /// <summary>
    /// True when what is written for these services is not what is in force: the SCM reads a
    /// service's registry <c>Start</c> value only at boot, so a registry-only write (the fallback
    /// when the SCM refuses) waits for a restart, and so does a disabled service that could not
    /// be stopped.
    /// </summary>
    public static bool RestartNeeded(IEnumerable<WuServiceState> services) => services.Any(s =>
        (s.RegistryStart >= 0 && s.LiveStart is int live && live >= 0 && live != s.RegistryStart)
        || (s.RegistryStart == 4 && s.Running));

    private static List<WuServiceState> ServiceStates() =>
        UpdateServices.Select(name =>
        {
            var live = ServiceProvider.LiveState(name);
            return new WuServiceState(name, ServiceStart(name), live?.StartType, live?.Running ?? false);
        }).ToList();

    public static WindowsUpdateStatus Status()
    {
        using var ux = Registry.LocalMachine.OpenSubKey(Ux);
        int maxPause = ux?.GetValue("FlightSettingsMaxPauseDays") is int m ? m : 35;
        bool restart = RestartNeeded(ServiceStates());

        // "Disabled" if any of the levers our Disable() pulls is down: the core service is set to
        // disabled, the update orchestrator service is disabled, or the AU 'never check' policy is
        // in force. (A single check on wuauserv missed machines disabled by other tools.)
        if (ServiceStart("wuauserv") == 4
            || ServiceStart("UsoSvc") == 4
            || (PolicyDword(AuPolicy, "NoAutoUpdate") == 1 && PolicyDword(AuPolicy, "AUOptions") == 1))
        {
            return new WindowsUpdateStatus(WindowsUpdateState.Disabled, null, maxPause, restart);
        }

        var expiry = ParseDate(ux?.GetValue("PauseUpdatesExpiryTime")?.ToString());
        if (expiry is { } e && e > DateTimeOffset.UtcNow)
            return new WindowsUpdateStatus(WindowsUpdateState.Paused, e, maxPause, restart);

        return new WindowsUpdateStatus(WindowsUpdateState.Normal, null, maxPause, restart);
    }

    private static int ServiceStart(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{Services}\{name}");
        return key?.GetValue("Start") is int s ? s : -1;
    }

    private static int PolicyDword(string subKey, string name) => PolicyDwordOrNull(subKey, name) ?? -1;

    private static int? PolicyDwordOrNull(string subKey, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(subKey);
        return key?.GetValue(name) is int v ? v : null;
    }

    // ---- pre-change snapshot so Restore() puts back exactly what was there ----

    private const string BackupKey = @"SOFTWARE\PowerX";
    private const string BackupValue = "WindowsUpdateSnapshot";

    private sealed class WuSnapshot
    {
        public Dictionary<string, int> Services { get; set; } = new();   // only services whose key existed
        public Dictionary<string, int> AuPolicy { get; set; } = new();   // only values that existed
        public Dictionary<string, int> WuPolicy { get; set; } = new();
        public Dictionary<string, bool> Tasks { get; set; } = new();     // only tasks that existed
        public string TakenUtc { get; set; } = "";
    }

    private static WuSnapshot? LoadSnapshot()
    {
        using var k = Registry.LocalMachine.OpenSubKey(BackupKey);
        if (k?.GetValue(BackupValue) is not string json) return null;
        try { return JsonSerializer.Deserialize<WuSnapshot>(json); }
        catch (JsonException) { return null; }
    }

    private static void SaveSnapshot(WuSnapshot s)
    {
        using var k = Registry.LocalMachine.CreateSubKey(BackupKey, writable: true);
        k.SetValue(BackupValue, JsonSerializer.Serialize(s), RegistryValueKind.String);
    }

    private static void ClearSnapshot()
    {
        using var k = Registry.LocalMachine.OpenSubKey(BackupKey, writable: true);
        k?.DeleteValue(BackupValue, throwOnMissingValue: false);
    }

    private static readonly string[] AuValues = ["NoAutoUpdate", "AUOptions"];
    private const string DoNotConnect = "DoNotConnectToWindowsUpdateInternetLocations";

    private static readonly string[] UxPauseValues =
    [
        "PauseUpdatesStartTime", "PauseUpdatesExpiryTime",
        "PauseFeatureUpdatesStartTime", "PauseFeatureUpdatesEndTime",
        "PauseQualityUpdatesStartTime", "PauseQualityUpdatesEndTime",
    ];

    /// <summary>
    /// Pause, Disable and Restore one at a time. Two at once interleave their registry writes,
    /// and a second Restore right behind the first (a double click) found the snapshot already
    /// used up and applied Windows' defaults over the settings the first one had just put back.
    /// A call that arrives while another is running is turned away rather than queued.
    /// </summary>
    private static readonly object Sync = new();

    private static readonly ActionResult BusyResult =
        ActionResult.Fail("Another Windows Update change is still being applied. Try again in a moment.");

    /// <summary>Run <paramref name="change"/> under <see cref="Sync"/>, or report busy.</summary>
    private static ActionResult Exclusive(Func<ActionResult> change)
    {
        if (!Monitor.TryEnter(Sync)) return BusyResult;
        try { return change(); }
        finally { Monitor.Exit(Sync); }
    }

    public static ActionResult Pause(int days) => Exclusive(() => PauseCore(days));
    public static ActionResult Disable() => Exclusive(DisableCore);
    public static ActionResult Restore() => Exclusive(RestoreCore);

    private static ActionResult PauseCore(int days)
    {
        try
        {
            var start = DateTimeOffset.UtcNow;
            var end = start.AddDays(Math.Clamp(days, 1, 35));
            string s = start.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
            string e = end.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

            using var ux = Registry.LocalMachine.CreateSubKey(Ux, writable: true);
            ux.SetValue("PauseUpdatesStartTime", s, RegistryValueKind.String);
            ux.SetValue("PauseUpdatesExpiryTime", e, RegistryValueKind.String);
            ux.SetValue("PauseFeatureUpdatesStartTime", s, RegistryValueKind.String);
            ux.SetValue("PauseFeatureUpdatesEndTime", e, RegistryValueKind.String);
            ux.SetValue("PauseQualityUpdatesStartTime", s, RegistryValueKind.String);
            ux.SetValue("PauseQualityUpdatesEndTime", e, RegistryValueKind.String);
            return ActionResult.Ok;
        }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights required."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    private static ActionResult DisableCore()
    {
        try
        {
            // Snapshot the current state once, before we touch anything, so Restore() can put
            // back exactly what was here (a user or their org may have deliberately configured
            // these). Don't overwrite an existing snapshot from an earlier Disable().
            if (LoadSnapshot() is null)
            {
                var snap = new WuSnapshot { TakenUtc = DateTimeOffset.UtcNow.ToString("o") };
                foreach (var name in UpdateServices)
                {
                    int s = ServiceStart(name);
                    if (s >= 0) snap.Services[name] = s;
                }
                foreach (var v in AuValues)
                    if (PolicyDwordOrNull(AuPolicy, v) is { } x) snap.AuPolicy[v] = x;
                if (PolicyDwordOrNull(WuPolicy, DoNotConnect) is { } y) snap.WuPolicy[DoNotConnect] = y;
                foreach (var t in UpdateTasks)
                    if (ScheduledTasks.GetEnabled(t) is { } b) snap.Tasks[t] = b;
                SaveSnapshot(snap);
            }

            // Through the SCM, so the start type holds now; a registry-only write waited for the
            // next boot. WaaSMedicSvc (and on some builds uhssvc) refuses even administrators:
            // skip what Windows refuses instead of aborting halfway through, which used to leave
            // the policy and task levers untouched and report a misleading "Administrator rights
            // required".
            var refused = new List<string>();
            var pending = new List<string>();
            foreach (var name in UpdateServices)
            {
                switch (ApplyStart(name, 4))
                {
                    case StartChange.Refused: refused.Add(name); break;
                    case StartChange.Pending: pending.Add(name); break;
                }
            }

            using (var au = Registry.LocalMachine.CreateSubKey(AuPolicy, writable: true))
            {
                au.SetValue("NoAutoUpdate", 1, RegistryValueKind.DWord);
                au.SetValue("AUOptions", 1, RegistryValueKind.DWord); // "never check"
            }
            using (var wu = Registry.LocalMachine.CreateSubKey(WuPolicy, writable: true))
                wu.SetValue(DoNotConnect, 1, RegistryValueKind.DWord);

            var tasks = ScheduledTasks.SetEnabledMany(UpdateTasks, false);

            // A disabled service that is still running keeps checking and downloading until it
            // stops, so stop it now rather than at the next boot. Stopping wuauserv is what
            // Microsoft's own reset steps do; an install in progress resumes when it next starts.
            var stillRunning = new List<string>();
            foreach (var name in UpdateServices)
            {
                if (refused.Contains(name) || ServiceProvider.LiveState(name) is not { Running: true }) continue;
                ServiceProvider.Stop(name);
                if (ServiceProvider.LiveState(name) is { Running: true }) stillRunning.Add(name);
            }

            string? details = ChangeDetails(disabling: true, refused, pending, stillRunning,
                                            tasks.Success ? null : tasks.Message);
            return details is null ? ActionResult.Ok : new ActionResult(true, details);
        }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights required."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    private static ActionResult RestoreCore()
    {
        try
        {
            ClearUxPause();

            var snap = LoadSnapshot();
            // No snapshot and nothing disabled: an earlier Restore already put everything back
            // (or nothing was ever changed). The defaults below are only for a machine that is
            // still disabled, by an older PowerX or another tool; applied now they would
            // overwrite the user's own settings.
            if (snap is null && Status().State != WindowsUpdateState.Disabled)
                return ActionResult.Ok;
            var refused = new List<string>();
            var pending = new List<string>();
            var restored = new Dictionary<string, int>();
            void Put(string name, int start)
            {
                switch (ApplyStart(name, start))
                {
                    case StartChange.Refused: refused.Add(name); break;
                    case StartChange.Pending: pending.Add(name); break;
                    case StartChange.Applied: restored[name] = start; break;
                }
            }

            if (snap is not null)
            {
                foreach (var name in UpdateServices)
                    if (snap.Services.TryGetValue(name, out int prior))
                        Put(name, prior);
                    // absent from the snapshot ⇒ the service key didn't exist then ⇒ leave it

                using (var au = Registry.LocalMachine.OpenSubKey(AuPolicy, writable: true))
                    foreach (var v in AuValues)
                        RestoreOrDelete(au, v, snap.AuPolicy);

                using (var wu = Registry.LocalMachine.OpenSubKey(WuPolicy, writable: true))
                    RestoreOrDelete(wu, DoNotConnect, snap.WuPolicy);

                string? taskError = PutTasks(task => !snap.Tasks.TryGetValue(task, out bool b) || b);

                ClearSnapshot();
                return Restored(refused, pending, restored, taskError);
            }

            // No snapshot (disabled by an older PowerX or another tool) — fall back to the
            // documented Windows defaults.
            Put("wuauserv", 3);
            Put("UsoSvc", 2);
            Put("WaaSMedicSvc", 3);
            Put("uhssvc", 3);

            using (var au = Registry.LocalMachine.OpenSubKey(AuPolicy, writable: true))
            {
                au?.DeleteValue("NoAutoUpdate", false);
                au?.DeleteValue("AUOptions", false);
            }
            using (var wu = Registry.LocalMachine.OpenSubKey(WuPolicy, writable: true))
                wu?.DeleteValue(DoNotConnect, false);

            return Restored(refused, pending, restored, PutTasks(_ => true));
        }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights required."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    /// <summary>Set each update task that is not already as wanted. One Windows would not let
    /// PowerX turn off is still on, so it is not tried again and not reported as a failure.
    /// Returns the first failure, or null.</summary>
    private static string? PutTasks(Func<string, bool> wanted)
    {
        string? error = null;
        foreach (var group in UpdateTasks.GroupBy(wanted))
        {
            var r = ScheduledTasks.SetEnabledMany(group.Where(t => ScheduledTasks.GetEnabled(t) != group.Key).ToList(), group.Key);
            if (!r.Success) error ??= r.Message;
        }
        return error;
    }

    private static void RestoreOrDelete(RegistryKey? key, string name, Dictionary<string, int> prior)
    {
        if (key is null) return;
        if (prior.TryGetValue(name, out int v)) key.SetValue(name, v, RegistryValueKind.DWord);
        else key.DeleteValue(name, throwOnMissingValue: false);
    }

    private static void ClearUxPause()
    {
        using var ux = Registry.LocalMachine.OpenSubKey(Ux, writable: true);
        if (ux is null) return;
        foreach (var v in UxPauseValues) ux.DeleteValue(v, throwOnMissingValue: false);
    }

    /// <summary>
    /// Start the services that are back on Automatic, so updates resume now instead of at the
    /// next boot (the others are demand- or trigger-started and need nothing), then report.
    /// </summary>
    private static ActionResult Restored(List<string> refused, List<string> pending, Dictionary<string, int> restored,
                                         string? taskError)
    {
        foreach (var (name, start) in restored)
            if (start == 2 && ServiceProvider.LiveState(name) is { Running: false })
                ServiceProvider.Start(name);   // best effort: a failure here leaves it for the next boot
        string? details = ChangeDetails(disabling: false, refused, pending, [], taskError);
        return details is null ? ActionResult.Ok : new ActionResult(true, details);
    }

    private enum StartChange { Applied, Pending, Refused, Missing }

    /// <summary>
    /// Set a service's start type through the SCM, which applies it at once. When the SCM says
    /// no, fall back to the registry value, which applies at the next boot (Pending). Restore
    /// must not stop at a protected key either, or the policies and tasks behind it stay off, so
    /// a refusal is reported rather than thrown.
    /// </summary>
    private static StartChange ApplyStart(string name, int start)
    {
        if (ServiceStart(name) < 0) return StartChange.Missing;
        if (ServiceProvider.SetStartType(name, start).Success) return StartChange.Applied;
        try
        {
            SetServiceStart(name, start);
            return StartChange.Pending;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return StartChange.Refused;
        }
    }

    /// <summary>
    /// The part of a Disable or Restore result that is not plain success: services Windows
    /// protects, start types that apply only at the next boot, services that did not stop.
    /// Null when there is nothing to add.
    /// </summary>
    public static string? ChangeDetails(bool disabling, IReadOnlyCollection<string> refused,
                                        IReadOnlyCollection<string> pending, IReadOnlyCollection<string> stillRunning,
                                        string? taskError = null)
    {
        var lines = new List<string>();
        if (taskError is not null)
            lines.Add((disabling ? "Not every update task could be turned off" : "Not every update task could be turned back on")
                      + ". The Scheduled tasks page shows how each one is set.");
        if (refused.Count > 0)
            lines.Add(disabling
                ? $"Windows protects {string.Join(", ", refused)}, so {(refused.Count == 1 ? "that service was" : "those services were")} left as {(refused.Count == 1 ? "it was" : "they were")}; "
                  + "it may re-enable updates on its own."
                : $"Windows protects {string.Join(", ", refused)}, so {(refused.Count == 1 ? "its" : "their")} start type could not be put back.");
        if (pending.Count > 0)
            lines.Add($"Windows applies the new start type of {string.Join(", ", pending)} at the next restart.");
        if (stillRunning.Count > 0)
            lines.Add($"{string.Join(", ", stillRunning)} did not stop and keeps running until the next restart.");
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>What the Disable confirmation says once it is done.</summary>
    public static string DisabledText(bool restartNeeded, string? details) =>
        (string.IsNullOrEmpty(details)
            ? "Update services are stopped and set to disabled, and the update tasks and policy are off. "
            : "Windows Update is disabled, with the exceptions below. ")
        + "Use Restore defaults to undo this."
        + Tail(restartNeeded, details);

    /// <summary>What Restore says once it is done.</summary>
    public static string RestoredText(bool restartNeeded, string? details) =>
        (string.IsNullOrEmpty(details)
            ? "Services, tasks and policy are back as they were, and any pause has ended."
            : "Windows Update is restored, with the exceptions below. Any pause has ended.")
        + Tail(restartNeeded, details);

    private static string Tail(bool restartNeeded, string? details) =>
        (restartNeeded ? "\n\n" + RestartNeededText : " This takes effect now; no restart is needed.")
        + (string.IsNullOrEmpty(details) ? "" : "\n\n" + details);

    private static void SetServiceStart(string name, int start)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{Services}\{name}", writable: true);
        key?.SetValue("Start", start, RegistryValueKind.DWord);
    }

    // The value is an ISO 8601 UTC string ("2026-12-08T10:00:00Z"). Parsed with the invariant
    // culture: with the current one, a display language on another calendar (Thai Buddhist, for
    // one) read the year in that calendar, so an active pause showed as long expired.
    private static DateTimeOffset? ParseDate(string? s) =>
        DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
