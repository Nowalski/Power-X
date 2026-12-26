using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace PowerX.Core.Interop;

/// <summary>
/// Resolves the target path of a Windows <c>.lnk</c> shortcut via <c>IShellLinkW</c>. Read-only:
/// it opens the shortcut, reads its target, and never writes.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ShellLink
{
    private const int MaxPath = 260;

    public static string? ResolveTarget(string lnkPath)
    {
        if (!lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(lnkPath))
            return null;

        IShellLinkW? link = null;
        IPersistFile? file = null;
        try
        {
            link = (IShellLinkW)new ShellLinkCoClass();
            file = (IPersistFile)link;
            file.Load(lnkPath, 0);

            var sb = new StringBuilder(MaxPath);
            try { link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0); }
            catch (Exception ex) when (ex is COMException or PathTooLongException or ArgumentException) { sb.Clear(); }
            return CompleteTarget(sb.ToString(), () => PathFromIdList(link));
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (file is not null) Marshal.FinalReleaseComObject(file);
            if (link is not null && !ReferenceEquals(link, file)) Marshal.FinalReleaseComObject(link);
        }
    }

    // IShellLinkW.GetPath is limited to MAX_PATH even with a larger buffer. A full buffer
    // might be only a prefix. Never label a program missing on the strength of that prefix.
    internal static string? CompleteTarget(string path, Func<string?> readIdList)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length >= MaxPath - 1)
            return readIdList();
        return Environment.ExpandEnvironmentVariables(path);
    }

    private static string? PathFromIdList(IShellLinkW link)
    {
        link.GetIDList(out nint pidl);
        if (pidl == 0) return null;
        try
        {
            var path = new char[32768];
            if (!SHGetPathFromIDListEx(pidl, path, path.Length, 0)) return null;
            int end = Array.IndexOf(path, '\0');
            return end > 0 ? new string(path, 0, end) : null;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(nint pidl, [Out] char[] path, int count, uint flags);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
