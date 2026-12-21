using System.Diagnostics;

namespace PowerX.App.Services;

/// <summary>
/// Starts a tool that ships with Windows by its full path, with PowerX's administrator rights.
/// <para>
/// A bare name ("services.msc", "regedit.exe") given to the shell is looked up in places any
/// program of the user can write, such as HKCU App Paths and the user's file associations, so
/// what started, as administrator, was theirs to choose. Consoles are handed to mmc.exe itself
/// for the same reason, rather than to whatever .msc files are associated with.
/// </para>
/// </summary>
internal static class SystemTools
{
    private static string WindowsDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary><paramref name="file"/> in System32, or in the Windows folder for the two that live there.</summary>
    private static string PathOf(string file) =>
        Path.Combine(file is "explorer.exe" or "regedit.exe" ? WindowsDir : Environment.SystemDirectory, file);

    /// <summary>Start an .exe that ships with Windows. Throws when it cannot be started.</summary>
    public static void Run(string file, string arguments = "") =>
        // Without the shell, except in a run without administrator rights: only the shell can ask
        // for them, and some of these tools (Memory Diagnostic) need them.
        Process.Start(new ProcessStartInfo(PathOf(file), arguments) { UseShellExecute = !Environment.IsPrivilegedProcess })?.Dispose();

    /// <summary>Open a management console, e.g. "services.msc". Throws when it cannot be started.</summary>
    public static void OpenConsole(string msc) => Run("mmc.exe", $"\"{PathOf(msc)}\"");
}
