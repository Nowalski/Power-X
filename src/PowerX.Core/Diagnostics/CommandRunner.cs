using System.Diagnostics;

namespace PowerX.Core.Diagnostics;

/// <summary>
/// Runs legitimate Windows repair / diagnostic tools and streams their output line by line.
/// The job list is a fixed, curated allow-list — this is not an arbitrary command executor.
/// </summary>
public static class CommandRunner
{
    /// <summary>
    /// One program run (or, with <see cref="InProcess"/>, one action PowerX does itself) in a job.
    /// </summary>
    public sealed record Step(string File, string Arguments)
    {
        /// <summary>Exit codes besides 0 that mean this step did its job, e.g. 3010 from DISM
        /// when a restart is needed (see Classify) or a tool's own documented 'nothing to do' code.</summary>
        public IReadOnlyList<int> OkCodes { get; init; } = [];

        /// <summary>Exit codes that mean "done, but read the output": the job still counts as a
        /// success, with a warning (see <see cref="WarningNote"/>).</summary>
        public IReadOnlyList<int> WarningCodes { get; init; } = [];

        /// <summary>What a warning code means, shown in the console.</summary>
        public string? WarningNote { get; init; }

        /// <summary>
        /// A restore step (<c>ipconfig /renew</c>, <c>net start ...</c>). It runs even when the
        /// job was stopped or an earlier step failed, so a half-done job never leaves the machine
        /// without an IP address or with Windows Update's services stopped. Stop does not cut it
        /// short; it has its own time limit instead (<see cref="RestoreStepTimeout"/>).
        /// </summary>
        public bool AlwaysRun { get; init; }

        /// <summary>Work PowerX does itself instead of starting <see cref="File"/>. Returns an
        /// exit code like a program would.</summary>
        public Func<Action<string>, int>? InProcess { get; init; }
    }

    /// <summary>How one step ended, read from its exit code.</summary>
    public enum StepOutcome { Ok, RestartNeeded, Warning, Failed, Cancelled }

    /// <summary>How a whole job ended.</summary>
    public enum JobOutcome { Succeeded, RestartRecommended, SucceededWithWarnings, Failed, Cancelled }

    /// <summary>
    /// Outcome of a job: its exit code (0 when every step did its job, otherwise the code of the
    /// first step that failed), how it ended, and a report to open if it produced one.
    /// </summary>
    public sealed record JobRun(int ExitCode, string? ReportPath)
    {
        public JobOutcome Outcome { get; init; } = ExitCode == 0 ? JobOutcome.Succeeded : JobOutcome.Failed;

        /// <summary>The job did what it is for, possibly with a restart still to do or warnings to read.</summary>
        public bool Succeeded => Outcome is JobOutcome.Succeeded or JobOutcome.RestartRecommended or JobOutcome.SucceededWithWarnings;
    }

    public sealed record Job(
        string Category,
        string Title,
        string Explanation,
        IReadOnlyList<Step> Steps,
        bool Destructive = false,
        string? OpenReportPath = null,
        Func<Action<string>, CancellationToken, Task<JobRun>>? Custom = null)
    {
        /// <summary>How long the job usually takes on a typical PC ("Seconds", "10 to 20 min"),
        /// shown on its row in the Repair page so nobody starts a half-hour repair by surprise.</summary>
        public string? Estimate { get; init; }

        public Job(string category, string title, string explanation, string file, string arguments,
                   bool destructive = false, string? openReport = null)
            : this(category, title, explanation, new Step[] { new(file, arguments) }, destructive, openReport) { }

        /// <summary>
        /// A job that is not just "run this exe": it drives something itself and decides at run time
        /// what, if anything, there is to open. Used where a plain command line cannot do the work
        /// (see <see cref="SystemDiagnosticsReport"/>).
        /// </summary>
        public Job(string category, string title, string explanation,
                   Func<Action<string>, CancellationToken, Task<JobRun>> custom)
            : this(category, title, explanation, [], false, null, custom) { }
    }

    /// <summary>The longest a restore step may take. Stop does not end it, this does.</summary>
    internal static TimeSpan RestoreStepTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// What an exit code means for <paramref name="step"/>. 0 is success. 3010 (and 1641) is
    /// Windows' "succeeded, restart required", which DISM returns after a repair and which used
    /// to be shown as a failed job.
    /// </summary>
    public static StepOutcome Classify(Step step, int code, bool cancelled = false)
    {
        if (cancelled) return StepOutcome.Cancelled;
        if (code == 0 || step.OkCodes.Contains(code)) return StepOutcome.Ok;
        if (code is 3010 or 1641) return StepOutcome.RestartNeeded;
        if (step.WarningCodes.Contains(code)) return StepOutcome.Warning;
        return StepOutcome.Failed;
    }

    private static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    /// <summary>
    /// Where this run of PowerX writes the powercfg reports: a random folder under
    /// %ProgramData%\PowerX\reports that only administrators can write to (the user can read it,
    /// to open the report). They used to go to fixed names in %TEMP%, where any program of the
    /// user could plant a link at that name and have the elevated powercfg write through it.
    /// Created when a report job runs (see <see cref="RunAsync"/>).
    /// </summary>
    private static readonly string ReportDir = Path.Combine(DataFolder.ReportsRoot, DataFolder.RandomName());

    /// <summary>The Windows volume, e.g. "C:". Not always C:.</summary>
    internal static string SystemDrive =>
        Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))?.TrimEnd('\\') is { Length: > 0 } d
            ? d
            : Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";

    private const string IpconfigNote =
        "Some adapters reported an error. Disconnected and non-DHCP adapters always do; check the lines above for the adapter you use.";

    public static IReadOnlyList<Job> Jobs { get; } =
    [
        // ---- System file & image integrity ----
        new("Integrity", "Scan & repair system files (SFC)",
            "Scans every protected Windows file and restores corrupt ones from a local cache. Run DISM RestoreHealth first if SFC can't fix something.",
            "sfc.exe", "/scannow") { Estimate = "10 to 20 min" },
        new("Integrity", "Verify system files only (SFC, read-only)",
            "Checks protected files and reports problems without changing anything.",
            "sfc.exe", "/verifyonly") { Estimate = "5 to 15 min" },
        new("Integrity", "Check component store health (DISM, fast)",
            "A quick flag check of the Windows image. Read-only.",
            "DISM.exe", "/Online /Cleanup-Image /CheckHealth") { Estimate = "Under a minute" },
        new("Integrity", "Scan component store health (DISM)",
            "A deeper scan of the Windows component store for corruption. Read-only, a few minutes.",
            "DISM.exe", "/Online /Cleanup-Image /ScanHealth") { Estimate = "2 to 10 min" },
        new("Integrity", "Repair Windows image (DISM RestoreHealth)",
            "Repairs the component store using Windows Update as the source. Needs internet; can take 10 to 30 minutes.",
            "DISM.exe", "/Online /Cleanup-Image /RestoreHealth") { Estimate = "10 to 30 min" },
        new("Integrity", "Analyze component store size (DISM)",
            "Reports how much space WinSxS is using and whether a cleanup is recommended.",
            "DISM.exe", "/Online /Cleanup-Image /AnalyzeComponentStore") { Estimate = "1 to 3 min" },
        new("Integrity", "Clean up superseded components (DISM)",
            "Removes older, superseded versions of components now instead of after Windows' 30 days. Frees space. Going back to those older versions is no longer possible.",
            "DISM.exe", "/Online /Cleanup-Image /StartComponentCleanup", destructive: true) { Estimate = "5 to 30 min" },

        // ---- Disk ----
        new("Disk", "Scan the system drive (CHKDSK, online)",
            "Checks the Windows volume for file-system errors without taking it offline or making changes.",
            new Step[]
            {
                // chkdsk: 1 = errors found and fixed, 2 = cleanup done or not needed. 3 = could
                // not check, or errors were found and not fixed, which is a real failure.
                new("chkdsk.exe", $"{SystemDrive} /scan")
                {
                    OkCodes = [2], WarningCodes = [1],
                    WarningNote = "chkdsk found file-system errors and fixed them.",
                },
            }) { Estimate = "2 to 10 min" },
        new("Disk", "Schedule a full check of the system drive on next restart",
            "Schedules Windows' disk check (the same as chkdsk /f /r) for the next restart. It fixes errors and recovers readable data, and can take a long time.",
            new Step[] { ScheduleDiskCheckStep() }, Destructive: true) { Estimate = "Seconds, then at restart" },

        // ---- Network ----
        new("Network", "Flush DNS cache", "Clears cached DNS lookups. Harmless; fixes many 'site won't load' issues.",
            "ipconfig.exe", "/flushdns") { Estimate = "Seconds" },
        new("Network", "Release & renew IP address", "Drops and re-requests the DHCP lease on all adapters.",
            new Step[]
            {
                // ipconfig exits 1 when any adapter could not be released or renewed, and a
                // disconnected or non-DHCP adapter always fails. A warning, not a failed job.
                new("ipconfig.exe", "/release") { WarningCodes = [1], WarningNote = IpconfigNote },
                // Never left released: renew runs even if release failed or the job was stopped.
                new("ipconfig.exe", "/renew") { WarningCodes = [1], WarningNote = IpconfigNote, AlwaysRun = true },
            }) { Estimate = "Under a minute" },
        new("Network", "Reset Winsock", "Resets the Windows Sockets catalog. Fixes networking corruption; restart afterwards. Removes custom LSP/VPN hooks.",
            "netsh.exe", "winsock reset", destructive: true) { Estimate = "Seconds" },
        new("Network", "Reset the TCP/IP stack", "Rewrites the core TCP/IP registry keys to defaults. Restart afterwards.",
            "netsh.exe", "int ip reset", destructive: true) { Estimate = "Seconds" },
        new("Network", "Clear the ARP cache", "Forgets the learned MAC-to-IP address mappings. Harmless.",
            "arp.exe", "-d *") { Estimate = "Seconds" },
        new("Network", "Reset WinHTTP proxy", "Clears the system-wide WinHTTP proxy used by services and updates.",
            "netsh.exe", "winhttp reset proxy") { Estimate = "Seconds" },
        new("Network", "Reset Windows Firewall to defaults", "Removes all custom inbound/outbound rules and restores the shipped policy. Your current rules are saved to a file first, so they can be brought back.",
            new Step[] { SaveFirewallStep(), new("netsh.exe", "advfirewall reset") }, Destructive: true) { Estimate = "Seconds" },

        // ---- Windows Update ----
        new("Windows Update", "Reset Windows Update components",
            "Stops the update services, moves the SoftwareDistribution and catroot2 caches aside (renamed with the date and time, so Windows builds fresh ones), then restarts the services. This is the standard fix for stuck updates.",
            new Step[]
            {
                // Stopped through the Service Control Manager, not net.exe: net exits 2 both when a
                // service is already stopped (fine) and for most real failures (access denied, a
                // timeout), so its exit code cannot tell the two apart. The service's state can.
                StopServiceStep("wuauserv"),
                StopServiceStep("cryptSvc"),
                StopServiceStep("bits"),
                StopServiceStep("msiserver"),
                RenameAsideStep(Path.Combine(Win, "SoftwareDistribution")),
                RenameAsideStep(Path.Combine(Environment.SystemDirectory, "catroot2")),
                // The services come back whatever happened above: stopped, or a step failed.
                // Started through the SCM too: net start exits 2 when a service is already
                // running, and Cryptographic Services in particular is often started again by
                // something else seconds after it stops, so a reset that worked was reported
                // as failed.
                StartServiceStep("wuauserv"),
                StartServiceStep("cryptSvc"),
                StartServiceStep("bits"),
                StartServiceStep("msiserver"),
            }, Destructive: true) { Estimate = "1 to 3 min" },
        new("Windows Update", "Reset the Microsoft Store cache",
            "Clears the Store's local cache. Opens the Store when done. Fixes many Store download failures.",
            "wsreset.exe", "") { Estimate = "Under a minute" },
        new("Windows Update", "Force a Group Policy refresh", "Re-applies machine and user policy immediately.",
            "gpupdate.exe", "/force") { Estimate = "Under a minute" },

        // ---- Reports ----
        new("Reports", "Generate a power / energy report",
            "Traces power usage for 60 seconds and writes an HTML report of drivers and settings that hurt battery / idle power.",
            "powercfg.exe", $"/energy /output \"{Path.Combine(ReportDir, "powerx-energy.html")}\" /duration 60",
            openReport: Path.Combine(ReportDir, "powerx-energy.html")) { Estimate = "About 1 min" },
        new("Reports", "Generate a battery report",
            "Writes an HTML report of battery capacity history and recent usage (laptops).",
            "powercfg.exe", $"/batteryreport /output \"{Path.Combine(ReportDir, "powerx-battery.html")}\"",
            openReport: Path.Combine(ReportDir, "powerx-battery.html")) { Estimate = "Seconds" },
        new("Reports", "Generate a system diagnostics report",
            $"Collects performance counters, a kernel trace and a full hardware / driver / service inventory for 60 seconds, then opens the HTML report Windows builds from it. Runs without opening Performance Monitor. Writes roughly 50 MB per run under {SystemDrive}\\PerfLogs.",
            SystemDiagnosticsReport.RunAsync) { Estimate = "1 to 2 min" },
        new("Reports", "List boot configuration (BCD)",
            "Prints the boot menu entries and settings. Read-only.",
            "bcdedit.exe", "/enum") { Estimate = "Seconds" },
        new("Reports", "Driver list",
            "Lists installed kernel drivers with their type and link date. Read-only.",
            "driverquery.exe", "/fo table /si") { Estimate = "Seconds" },
    ];

    /// <summary>
    /// A report is only this run's report if it was written after this run started.
    ///
    /// Report jobs write to a fixed path that survives between runs, and the tools behind them do
    /// not reliably fail when they fail: powercfg /batteryreport exits 0 and still prints "Battery
    /// life report saved to ..." when the output path was not writable and nothing was written
    /// (measured). Without this check, a run that quietly wrote nothing would find the previous
    /// run's file sitting there and open it as if it were new.
    /// </summary>
    public static bool IsFresh(string path, DateTime startedAtUtc)
    {
        try { return File.Exists(path) && File.GetLastWriteTimeUtc(path) >= startedAtUtc; }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Run every step of a job, streaming output.
    /// <para>
    /// The first step that fails, or Stop, ends the job: the steps after it are skipped, except
    /// restore steps (<see cref="Step.AlwaysRun"/>), which still run so the machine is not left
    /// half way (released with no IP address, or Windows Update's services stopped). Each exit
    /// code is read through <see cref="Classify"/>, so "restart required" and "already stopped"
    /// do not count as failures.
    /// </para>
    /// </summary>
    public static async Task<JobRun> RunAsync(Job job, Action<string> onLine, CancellationToken ct = default)
    {
        if (job.Custom is not null) return await job.Custom(onLine, ct);

        // A built-in report job writes into ReportDir, which must exist and be admin-only first.
        if (job.OpenReportPath is not null &&
            string.Equals(Path.GetDirectoryName(job.OpenReportPath), ReportDir, StringComparison.OrdinalIgnoreCase) &&
            DataFolder.EnsureReportFolder(ReportDir) is null)
        {
            onLine($"Could not prepare a protected folder for the report ({ReportDir}), so it was not run.");
            return new JobRun(-1, null);
        }

        var startedAtUtc = DateTime.UtcNow;
        int failedCode = 0;
        bool failed = false, cancelled = false, restart = false, warnings = false, saidSkipping = false;
        foreach (var step in job.Steps)
        {
            if (!failed && ct.IsCancellationRequested) cancelled = true;
            if ((failed || cancelled) && !step.AlwaysRun)
            {
                if (!saidSkipping && job.Steps.Count > 1)
                    onLine(failed
                        ? "\nSkipping the remaining steps because the step above failed."
                        : "\nStopped. Skipping the remaining steps.");
                saidSkipping = true;
                continue;
            }

            if (job.Steps.Count > 1) onLine($"\n> {step.File} {step.Arguments}".TrimEnd());

            // A restore step must not be cut short by Stop, but must not hang forever either.
            using var restoreLimit = step.AlwaysRun ? new CancellationTokenSource(RestoreStepTimeout) : null;
            var token = restoreLimit?.Token ?? ct;

            var (code, wasCancelled) = await RunStepAsync(step, onLine, token);
            switch (Classify(step, code, wasCancelled && !step.AlwaysRun))
            {
                case StepOutcome.Ok:
                    break;
                case StepOutcome.RestartNeeded:
                    restart = true;
                    onLine("Done. Windows needs a restart to finish this.");
                    break;
                case StepOutcome.Warning:
                    warnings = true;
                    if (step.WarningNote is not null) onLine(step.WarningNote);
                    break;
                case StepOutcome.Cancelled:
                    cancelled = true;
                    break;
                default:
                    if (!failed) failedCode = code == 0 ? -1 : code;
                    failed = true;
                    break;
            }
        }

        var outcome = failed ? JobOutcome.Failed
            : cancelled ? JobOutcome.Cancelled
            : restart ? JobOutcome.RestartRecommended
            : warnings ? JobOutcome.SucceededWithWarnings
            : JobOutcome.Succeeded;
        int exit = failed ? failedCode : cancelled ? -1 : 0;
        JobRun Done(string? report) => new(exit, report) { Outcome = outcome };

        if (job.OpenReportPath is null) return Done(null);

        if (IsFresh(job.OpenReportPath, startedAtUtc))
            return Done(job.OpenReportPath);

        // Do not offer a report this run did not write. Saying so beats opening stale data.
        if (exit == 0)
            onLine($"No report was written to {job.OpenReportPath}, so there is nothing to open.");
        return Done(null);
    }

    /// <summary>
    /// A step that moves a Windows Update cache folder aside under a new name.
    /// <para>
    /// It was <c>ren SoftwareDistribution SoftwareDistribution.old</c>, which fails on every run
    /// after the first because last time's .old folder is still there. The job then went on to
    /// restart the services and reported the reset as done, with the cache untouched. Each run
    /// now picks a name with the date and time in it, and a rename that fails fails the job.
    /// </para>
    /// </summary>
    private static Step StopServiceStep(string name) =>
        new("stop", name) { InProcess = onLine => StopService(name, TimeSpan.FromSeconds(45), onLine) };

    /// <summary>Stop a service and wait until it has stopped. 0 when it is stopped (or was
    /// already, or does not exist on this edition), 1 when it would not stop in time.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static int StopService(string name, TimeSpan timeout, Action<string> onLine)
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController(name);
            sc.Refresh();
            if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Stopped)
            {
                onLine($"{name} is already stopped.");
                return 0;
            }
            onLine($"Stopping {name}...");
            if (sc.Status != System.ServiceProcess.ServiceControllerStatus.StopPending) sc.Stop();
            sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, timeout);
            onLine($"{name} stopped.");
            return 0;
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 })
        {
            onLine($"{name} is not installed on this PC, nothing to stop.");   // ERROR_SERVICE_DOES_NOT_EXIST
            return 0;
        }
        catch (Exception ex)
        {
            onLine($"Could not stop {name}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>A restore step that starts a service again (see <see cref="StartService"/>).</summary>
    private static Step StartServiceStep(string name) =>
        new("start", name) { AlwaysRun = true, InProcess = onLine => StartService(name, TimeSpan.FromSeconds(45), onLine) };

    /// <summary>Start a service and wait until it runs. 0 when it is running (or already was, or
    /// does not exist on this edition), 1 when it would not start in time or Windows refused.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static int StartService(string name, TimeSpan timeout, Action<string> onLine)
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController(name);
            sc.Refresh();
            if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Running)
            {
                onLine($"{name} is already running.");
                return 0;
            }
            onLine($"Starting {name}...");
            if (sc.Status != System.ServiceProcess.ServiceControllerStatus.StartPending) sc.Start();
            sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, timeout);
            onLine($"{name} started.");
            return 0;
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 })
        {
            onLine($"{name} is not installed on this PC, nothing to start.");   // ERROR_SERVICE_DOES_NOT_EXIST
            return 0;
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1056 })
        {
            onLine($"{name} is already running.");   // ERROR_SERVICE_ALREADY_RUNNING: started in between
            return 0;
        }
        catch (Exception ex)
        {
            var (code, line) = StartFailure(name, ex);
            onLine(line);
            return code;
        }
    }

    /// <summary>What a failed start means for the reset. A service that is turned off (Windows
    /// Update, by the switch on the Tools page) was not running before either: leaving it that way
    /// is right, and it made a reset that worked end as failed.</summary>
    internal static (int Code, string Line) StartFailure(string name, Exception ex) =>
        ex is InvalidOperationException { InnerException: System.ComponentModel.Win32Exception { NativeErrorCode: 1058 } }   // ERROR_SERVICE_DISABLED
            ? (0, $"{name} is turned off on this PC, so it was not started.")
            : (1, $"Could not start {name}: {ex.Message}");

    /// <summary>
    /// It was <c>echo Y| chkdsk C: /f /r /x</c>. The prompt asks for the letter of the display
    /// language (J in German, O in French), so on those PCs the "Y" was refused and nothing was
    /// scheduled. Win32_Volume.Chkdsk asks no question.
    /// </summary>
    private static Step ScheduleDiskCheckStep() =>
        new("chkdsk", SystemDrive) { InProcess = onLine => ScheduleDiskCheck(SystemDrive, onLine) };

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int ScheduleDiskCheck(string drive, Action<string> onLine)
    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            $"SELECT * FROM Win32_Volume WHERE DriveLetter = '{drive.Replace("'", "")}'");
        using var found = searcher.Get();
        foreach (System.Management.ManagementObject volume in found)
        {
            using (volume)
            using (var args = volume.GetMethodParameters("Chkdsk"))
            {
                args["FixErrors"] = true;
                args["RecoverBadSectors"] = true;
                args["ForceDismount"] = false;
                args["OkToRunAtBootUp"] = true;
                using var result = volume.InvokeMethod("Chkdsk", args, null);
                return ScheduleDiskCheckResult(drive, Convert.ToUInt32(result["ReturnValue"]), onLine);
            }
        }
        onLine($"Windows did not list a volume for {drive}, so no check was scheduled.");
        return 1;
    }

    /// <summary>The exit code for what Win32_Volume.Chkdsk returned: 0 checked at once, 1
    /// scheduled for the next restart (reported as 3010, "restart needed"), anything else failed.</summary>
    internal static int ScheduleDiskCheckResult(string drive, uint code, Action<string> onLine)
    {
        switch (code)
        {
            case 0:
                onLine($"Windows checked {drive} right away.");
                return 0;
            case 1:
                onLine($"{drive} is in use, so the check runs at the next restart.");
                return 3010;
            default:
                string why = code switch
                {
                    2 => "the file system is not one it can check",
                    3 => "the file system is unknown",
                    4 => "there is no disk in the drive",
                    _ => "Windows gave no reason",
                };
                onLine($"The check of {drive} was not scheduled: {why} (code {code}).");
                return 1;
        }
    }

    /// <summary>
    /// Save the firewall policy before it is reset: a reset cannot be undone, and rules made by
    /// hand or by an installer were gone for good. When the save fails the job ends there, with the
    /// rules untouched.
    /// </summary>
    private static Step SaveFirewallStep() =>
        new("netsh", "advfirewall export") { InProcess = onLine => SaveFirewall(DataFolder.MachineFolder("firewall"), DateTime.Now, RunNetsh, onLine) };

    /// <param name="folder">The admin-only folder for the copy; null when it could not be secured.</param>
    internal static int SaveFirewall(string? folder, DateTime now, Func<string, Action<string>, int> netsh, Action<string> onLine)
    {
        if (folder is null)
        {
            onLine("Could not prepare a protected folder for a copy of your rules, so the firewall was not reset.");
            return 1;
        }
        string stamp = now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string file = Path.Combine(folder, $"firewall-{stamp}.wfw");
        int code = netsh($"advfirewall export \"{file}\"", onLine);
        if (code != 0 || !File.Exists(file))
        {
            onLine("Your current rules could not be saved, so the firewall was not reset.");
            return code == 0 ? 1 : code;
        }
        onLine($"Your current rules were saved to {file}");
        onLine($"To bring them back, run in an administrator terminal: netsh advfirewall import \"{file}\"");
        return 0;
    }

    private static int RunNetsh(string arguments, Action<string> onLine)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        return RunStepAsync(new Step("netsh.exe", arguments), onLine, limit.Token).GetAwaiter().GetResult().Code;
    }

    private static Step RenameAsideStep(string folder) =>
        new("rename", folder) { InProcess = onLine => RenameAside(folder, DateTime.Now, onLine) };

    /// <summary>The name to move <paramref name="folder"/> to: "name.old-yyyyMMdd-HHmmss", with
    /// "-2", "-3"... added if that is taken.</summary>
    internal static string AsideName(string folder, DateTime now, Func<string, bool> exists)
    {
        string baseName = $"{folder.TrimEnd('\\', '/')}.old-{now:yyyyMMdd-HHmmss}";
        string candidate = baseName;
        for (int i = 2; exists(candidate); i++) candidate = $"{baseName}-{i}";
        return candidate;
    }

    /// <summary>Rename <paramref name="folder"/> aside. 0 when it was moved, or was not there to
    /// begin with; 1 when it could not be moved.</summary>
    internal static int RenameAside(string folder, DateTime now, Action<string> onLine)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                onLine($"{folder} does not exist, so there is nothing to clear. Windows creates it when needed.");
                return 0;
            }
            string target = AsideName(folder, now, p => Directory.Exists(p) || File.Exists(p));
            Directory.Move(folder, target);
            onLine($"Moved {folder} to {Path.GetFileName(target)}. Windows builds a fresh one.");
            return 0;
        }
        catch (Exception ex)
        {
            onLine($"Could not rename {folder}: {ex.Message}");
            onLine("This cache was not reset. A program may still be using it; restart Windows and run this again.");
            return 1;
        }
    }

    /// <summary>Every tool in the job list lives in System32. A bare name is resolved there
    /// rather than left to the search order, which tries PowerX's own folder and the current
    /// directory first.</summary>
    internal static string SystemTool(string file) =>
        Path.IsPathRooted(file) ? file : Path.Combine(Environment.SystemDirectory, file);

    private static async Task<(int Code, bool Cancelled)> RunStepAsync(Step step, Action<string> onLine, CancellationToken ct)
    {
        if (step.InProcess is { } action)
        {
            if (ct.IsCancellationRequested) { onLine("cancelled"); return (-1, true); }
            try { return (await Task.Run(() => action(onLine)), false); }
            catch (Exception ex) { onLine($"{step.File} failed: {ex.Message}"); return (-1, false); }
        }

        // One DISM at a time across the app: Repair, the Health check and WinSxS all use it.
        IDisposable? dismTurn = null;
        if (Path.GetFileNameWithoutExtension(step.File).Equals("dism", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                dismTurn = await DismGate.EnterAsync(
                    () => onLine("Waiting for another DISM operation to finish…"), ct);
            }
            catch (OperationCanceledException)
            {
                onLine("cancelled");
                return (-1, true);
            }
        }

        try
        {
            var encoding = ConsoleOutput.For(step.File);
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo(SystemTool(step.File), step.Arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    // Each tool's own encoding: UTF-16 for SFC, the OEM code page for the rest.
                    StandardOutputEncoding = encoding,
                    StandardErrorEncoding = encoding,
                },
                EnableRaisingEvents = true,
            };
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(ConsoleOutput.Clean(e.Data)); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(ConsoleOutput.Clean(e.Data)); };

            try
            {
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                await p.WaitForExitAsync(ct);
                return (p.ExitCode, false);
            }
            catch (OperationCanceledException)
            {
                // The tool is ended, not asked to stop: none of these console tools takes a signal.
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* ignore */ }
                onLine("cancelled");
                return (-1, true);
            }
            catch (Exception ex)
            {
                onLine($"Could not start {step.File}: {ex.Message}");
                return (-1, false);
            }
        }
        finally
        {
            dismTurn?.Dispose();
        }
    }
}
