using System.Diagnostics;
using System.Globalization;
using System.Management;
using Microsoft.Win32;
using PowerX.Core.Processes;

namespace PowerX.Core.Diagnostics;

public sealed record RestorePoint(int SequenceNumber, string Description, DateTimeOffset Created, string Type);

/// <summary>
/// System Protection / System Restore via the documented <c>SystemRestore</c> WMI class.
/// PowerX can create a point (e.g. before a batch of tweaks) and list existing ones;
/// the actual restore is done through Windows' own <c>rstrui.exe</c> (it needs a reboot).
/// </summary>
public static class SystemRestore
{
    private const string Config = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";

    /// <summary>True when Windows has a System Restore configuration key at all. It is missing
    /// where System Restore does not exist (Windows Server) and on some trimmed images.</summary>
    public static bool IsConfigured()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(Config);
            return key is not null;
        }
        catch (Exception) { return false; }
    }

    public static bool IsEnabled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Config);
        // DisableSR / RPSessionInterval: 0/absent when disabled, non-zero interval when on.
        if (key?.GetValue("DisableSR") is 1) return false;
        return key?.GetValue("RPSessionInterval") is int i && i > 0
               || key?.GetValue("RPGlobalInterval") is not null;
    }

    public static ActionResult EnableForSystemDrive()
    {
        try
        {
            var scope = Connect();
            using var cls = new ManagementClass(scope, new ManagementPath("SystemRestore"), null);
            var inp = cls.GetMethodParameters("Enable");
            inp["Drive"] = CommandRunner.SystemDrive + "\\";
            var outp = cls.InvokeMethod("Enable", inp, null);
            return ToResult(ReturnValue(outp), "Enable System Protection");
        }
        catch (ManagementException ex) { return ActionResult.Fail(ex.Message); }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights required."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    /// <summary>
    /// Create a restore point, turning System Protection on for the system drive first when it is
    /// off, which is what the Tools page and the health check say happens. Windows throttles restore-point creation to once per 24h
    /// (<c>SystemRestorePointCreationFrequency</c>); this lifts the throttle for the one call
    /// and then puts the user's setting back exactly as it was.
    /// </summary>
    public static ActionResult Create(string description)
    {
        // The value as it was, with its type: a setting stored as anything but a DWORD (a QWORD
        // or a string, written by a script or another tool) used to be deleted afterwards rather
        // than put back, because only an int was recognised.
        object? priorFrequency = null;
        RegistryValueKind priorKind = RegistryValueKind.Unknown;
        bool wrote = false;
        try
        {
            using (var cfg = Registry.LocalMachine.CreateSubKey(Config, writable: true))
            {
                priorFrequency = cfg.GetValue(Frequency, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (priorFrequency is not null) priorKind = cfg.GetValueKind(Frequency);
                wrote = true;
                cfg.SetValue(Frequency, 0, RegistryValueKind.DWord);
            }

            return CreateWith(() => CreateOnce(description), EnableForSystemDrive, () => Thread.Sleep(2000));
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotFound)
        {
            return ActionResult.Fail("System Protection is turned off for this PC.");
        }
        catch (ManagementException ex) { return ActionResult.Fail(ex.Message); }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights required."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
        finally
        {
            // Only after this call wrote the value: when reading it failed, nothing was changed,
            // and deleting it here would remove the user's own setting.
            if (wrote)
            {
                try
                {
                    using var cfg = Registry.LocalMachine.OpenSubKey(Config, writable: true);
                    if (cfg is not null)
                    {
                        if (priorFrequency is not null)
                            cfg.SetValue(Frequency, priorFrequency, priorKind);
                        else
                            cfg.DeleteValue(Frequency, throwOnMissingValue: false);
                    }
                }
                catch (Exception) { /* best effort — leaving the throttle off is the only downside */ }
            }
        }
    }

    private static uint CreateOnce(string description)
    {
        var scope = Connect();
        using var cls = new ManagementClass(scope, new ManagementPath("SystemRestore"), null);
        var inp = cls.GetMethodParameters("CreateRestorePoint");
        inp["Description"] = description;
        inp["RestorePointType"] = 12;  // MODIFY_SETTINGS
        inp["EventType"] = 100;         // BEGIN_SYSTEM_CHANGE
        return ReturnValue(cls.InvokeMethod("CreateRestorePoint", inp, null));
    }

    private const uint ServiceDisabled = 1058;   // ERROR_SERVICE_DISABLED: System Restore is turned off

    /// <summary>
    /// Asks for the point; when System Restore is off, turns it on and asks again. Enable comes back
    /// before Windows has finished turning it on, so it is asked a few times.
    /// </summary>
    internal static ActionResult CreateWith(Func<uint> create, Func<ActionResult> enable, Action wait)
    {
        uint code = create();
        if (code != ServiceDisabled) return ToResult(code, "Create restore point");

        var on = enable();
        if (!on.Success)
            return ActionResult.Fail("System Protection is off and could not be turned on. " + on.Message);
        for (int i = 0; i < 5 && code == ServiceDisabled; i++)
        {
            wait();
            code = create();
        }
        return code == 0
            ? new ActionResult(true, "System Protection was off and is now on for the Windows drive.")
            : code == ServiceDisabled
                ? ActionResult.Fail("System Protection is off and could not be turned on. " + ToResult(code, "").Message)
                : ToResult(code, "Create restore point");
    }

    private const string Frequency = "SystemRestorePointCreationFrequency";

    public static IReadOnlyList<RestorePoint> List()
    {
        var list = new List<RestorePoint>();
        var scope = Connect();
        using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM SystemRestore"));
        foreach (var o in s.Get())
        {
            list.Add(new RestorePoint(
                Convert.ToInt32(o["SequenceNumber"]),
                o["Description"]?.ToString() ?? "",
                ParseWmiDate(o["CreationTime"]?.ToString()),
                TypeName(Convert.ToInt32(o["RestorePointType"] ?? 0))));
        }
        return list.OrderByDescending(r => r.Created).ToList();
    }

    public static ActionResult OpenRestoreUi()
    {
        try
        {
            // By full path: by bare name the shell looks it up under App Paths first, and the user's
            // own (HKCU) App Paths can name any program, which would then start elevated.
            Process.Start(new ProcessStartInfo(CommandRunner.SystemTool("rstrui.exe")) { UseShellExecute = true });
            return ActionResult.Ok;
        }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    private static ManagementScope Connect()
    {
        var scope = new ManagementScope(@"\\.\root\default");
        scope.Connect();
        return scope;
    }

    private static uint ReturnValue(ManagementBaseObject? outp) =>
        outp?["ReturnValue"] is not null ? Convert.ToUInt32(outp["ReturnValue"]) : 1;

    private static ActionResult ToResult(uint code, string what) => code switch
    {
        0 => ActionResult.Ok,
        ServiceDisabled => ActionResult.Fail("A policy on this PC may keep it off."),
        _ => ActionResult.Fail($"{what} failed (code {code})."),
    };

    private static DateTimeOffset ParseWmiDate(string? wmi)
    {
        // yyyyMMddHHmmss.ffffff±UUU. The offset matters: System Restore reports UTC ("-000"),
        // and reading only the first 14 characters as local time put every restore point off by
        // the time-zone offset. The converter applies the offset and returns local time.
        if (wmi is { Length: >= 14 })
        {
            try { return new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(wmi)); }
            catch (Exception) { /* malformed suffix: fall back to the date and time digits */ }
        }
        if (wmi is { Length: >= 14 } &&
            DateTimeOffset.TryParseExact(wmi[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d))
            return d;
        return DateTimeOffset.MinValue;
    }

    private static string TypeName(int t) => t switch
    {
        0 => "Application install",
        1 => "Application uninstall",
        10 => "Device driver install",
        12 => "Modify settings",
        13 => "Cancelled operation",
        _ => "Restore point",
    };
}
