using System.Runtime.InteropServices;

namespace PowerX.Core.Diagnostics.Storage;

/// <summary>The folders the Storage explorer will not offer to send to the Recycle Bin.</summary>
public sealed record ProtectedFolders(
    IReadOnlyList<string> Subtrees,   // nothing inside these, nor the folder itself
    IReadOnlyList<string> Exact)      // these folders themselves (their content is the user's)
{
    /// <summary>This PC's: Windows, Program Files (both), ProgramData, the Users folder, the
    /// current user's profile root and its well-known folders (Desktop, Documents, Downloads, ...).</summary>
    public static ProtectedFolders Current()
    {
        var subtrees = new List<string>();
        var exact = new List<string>();
        void Add(List<string> list, string? p) { if (!string.IsNullOrWhiteSpace(p)) list.Add(p); }

        Add(subtrees, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(subtrees, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(subtrees, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(subtrees, Environment.GetEnvironmentVariable("ProgramW6432"));
        Add(subtrees, Environment.SystemDirectory);

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(exact, profile);
        Add(exact, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        if (!string.IsNullOrEmpty(profile) && Path.GetDirectoryName(profile.TrimEnd('\\', '/')) is { } users) Add(exact, users);
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyMusic,
                     Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.Favorites,
                 })
            Add(exact, Environment.GetFolderPath(f));
        if (!string.IsNullOrEmpty(profile))
        {
            Add(exact, Path.Combine(profile, "Downloads"));
            Add(exact, Path.Combine(profile, "OneDrive"));
            Add(exact, Path.Combine(profile, "AppData"));
            Add(exact, Path.Combine(profile, "AppData", "LocalLow"));
        }
        return new ProtectedFolders(subtrees, exact);
    }
}

/// <summary>
/// Removing things from the Storage explorer: only ever to the Recycle Bin, never for good, and
/// never Windows, programs or the folders a user profile is built from.
/// </summary>
public static partial class StorageSafety
{
    private static readonly string[] RootSystemNames =
        ["pagefile.sys", "hiberfil.sys", "swapfile.sys", "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "bootmgr", "$WinREAgent"];

    /// <summary>Why <paramref name="path"/> may not be sent to the Recycle Bin, or null when it may.</summary>
    public static string? WhyNotRemovable(string path, ProtectedFolders folders)
    {
        if (string.IsNullOrWhiteSpace(path)) return "No path.";
        string p;
        try { p = Path.GetFullPath(path); }
        catch (Exception) { return "Not a valid path."; }
        string norm = Norm(p);

        string? root = Path.GetPathRoot(p);
        if (root is not null && norm.Equals(Norm(root), StringComparison.OrdinalIgnoreCase))
            return "This is the root of a drive.";

        if (root is not null && Path.GetDirectoryName(p.TrimEnd('\\', '/')) is { } parent
            && Norm(parent).Equals(Norm(root), StringComparison.OrdinalIgnoreCase)
            && RootSystemNames.Contains(Path.GetFileName(p.TrimEnd('\\', '/')), StringComparer.OrdinalIgnoreCase))
            return "Windows uses this.";

        foreach (var t in folders.Subtrees)
        {
            string n = Norm(t);
            if (n.Length == 0) continue;
            if (norm.Equals(n, StringComparison.OrdinalIgnoreCase) || norm.StartsWith(n + "\\", StringComparison.OrdinalIgnoreCase))
                return $"It is part of {Path.GetFileName(t.TrimEnd('\\', '/'))}. Remove programs from Settings > Apps, and Windows files with Cleanup.";
        }
        foreach (var e in folders.Exact)
            if (norm.Equals(Norm(e), StringComparison.OrdinalIgnoreCase))
                return "Windows and your user profile rely on this folder. Its contents can go, the folder itself stays.";
        return null;
    }

    /// <summary>Compare paths with one separator and no trailing one.</summary>
    private static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\');

    /// <summary>
    /// Send a file or folder to the Recycle Bin (shell, with undo). When it cannot be recycled
    /// (too big for the bin, or a drive without one) Windows asks before deleting it for good;
    /// nothing is removed silently. Returns null on success, or what went wrong.
    /// </summary>
    public static string? SendToRecycleBin(string path, ProtectedFolders folders)
    {
        if (WhyNotRemovable(path, folders) is { } why) return why;
        if (!OperatingSystem.IsWindows()) return "The Recycle Bin is only available on Windows.";
        if (!File.Exists(path) && !Directory.Exists(path)) return "It is no longer there.";
        var op = new SHFILEOPSTRUCTW
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT | FOF_NOERRORUI,
        };
        int rc = SHFileOperationW(ref op);
        if (op.fAnyOperationsAborted) return "Cancelled.";
        if (rc != 0) return $"Windows could not move it to the Recycle Bin (code 0x{rc:X}). It may be in use.";
        return File.Exists(path) || Directory.Exists(path) ? "Part of it could not be moved (in use, or access denied)." : null;
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public nint hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public nint hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW op);
}
