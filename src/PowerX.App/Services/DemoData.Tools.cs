using PowerX.Core.Diagnostics;

namespace PowerX.App.Services;

/// <summary>Sample data for the Tools page. Changes made in demo mode never reach the PC: variables
/// change in the sample list only, everything else is refused.</summary>
internal static partial class DemoData
{
    public static IReadOnlyList<VolumeInfo> Volumes() =>
    [
        new() { Drive = @"C:\", Label = "Local Disk", FileSystem = "NTFS", TotalBytes = 1_000_202_039_296, FreeBytes = 126_701_535_232 },
        new() { Drive = @"D:\", Label = "Games", FileSystem = "NTFS", TotalBytes = 2_000_396_742_656, FreeBytes = 1_284_018_470_912 },
    ];

    private static readonly List<EnvVar> Env =
    [
        new("ComSpec", @"%SystemRoot%\system32\cmd.exe", true),
        new("NUMBER_OF_PROCESSORS", "24", true),
        new("OS", "Windows_NT", true),
        new("Path", @"%SystemRoot%\system32;%SystemRoot%;%SystemRoot%\System32\Wbem;C:\Program Files\dotnet\;C:\Program Files\Git\cmd", true),
        new("PATHEXT", ".COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC", true),
        new("PROCESSOR_ARCHITECTURE", "AMD64", true),
        new("TEMP", @"%SystemRoot%\TEMP", true),
        new("windir", "%SystemRoot%", true),
        new("OneDrive", @"C:\Users\Demo\OneDrive", false),
        new("Path", @"%USERPROFILE%\AppData\Local\Microsoft\WindowsApps;%USERPROFILE%\.dotnet\tools", false),
        new("TEMP", @"%USERPROFILE%\AppData\Local\Temp", false),
    ];

    public static IReadOnlyList<EnvVar> EnvironmentVariables() =>
        Env.OrderBy(v => v.Machine).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Set a sample variable, or delete it when <paramref name="value"/> is null.</summary>
    public static void SetEnvironmentVariable(string name, string? value, bool machine)
    {
        Env.RemoveAll(v => v.Machine == machine && v.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (value is not null) Env.Add(new EnvVar(name.Trim(), value, machine));
    }

    private static readonly Guid MakerPlan = new("0f7b3a52-4c1e-4a8b-9b51-6b2f0c9d1e77");

    public static IReadOnlyList<PowerPlan> PowerPlans() =>
    [
        new(PowerX.Core.Diagnostics.PowerPlans.Balanced, "Balanced", true),
        new(MakerPlan, "Quiet (PC maker)", false),
    ];

    public static WindowsUpdateStatus WindowsUpdate() => new(WindowsUpdateState.Normal, null, 35);

    public static IReadOnlyList<RestorePoint> RestorePoints() =>
    [
        new(42, "PowerX before Balanced", DateTimeOffset.Now.AddDays(-2), "Modify settings"),
        new(41, "Windows Update", DateTimeOffset.Now.AddDays(-9), "Application install"),
    ];
}
