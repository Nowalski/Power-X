using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PowerX.Core.Processes;

/// <summary>
/// Which processes own a window the user can see and switch to: visible, top-level, unowned,
/// titled and not cloaked (a cloaked window belongs to another virtual desktop or is a suspended
/// Store app kept around off screen). The Processes page uses it to put those under Apps.
/// Read-only; a few hundred window handles, so it is cheap enough to ask once per refresh.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe partial class WindowedProcesses
{
    public static HashSet<int> Pids()
    {
        var pids = new HashSet<int>();
        var handle = GCHandle.Alloc(pids);
        try
        {
            EnumWindows(&Visit, GCHandle.ToIntPtr(handle));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // not on a desktop Windows: no windows, nothing is an app
        }
        finally
        {
            handle.Free();
        }
        return pids;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Visit(nint hwnd, nint state)
    {
        try
        {
            if (!IsWindowVisible(hwnd)) return 1;
            if (GetWindow(hwnd, GW_OWNER) != 0) return 1;
            if (GetWindowTextLengthW(hwnd) == 0) return 1;
            int cloaked = 0;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 && cloaked != 0) return 1;
            uint pid = 0;
            GetWindowThreadProcessId(hwnd, &pid);
            if (pid != 0 && GCHandle.FromIntPtr(state).Target is HashSet<int> set) set.Add((int)pid);
        }
        catch
        {
            // an exception must not cross back into native code
        }
        return 1;
    }

    private const uint GW_OWNER = 4;
    private const uint DWMWA_CLOAKED = 14;

    [LibraryImport("user32.dll")]
    private static partial int EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> callback, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint cmd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, uint* pid);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, void* value, int size);
}
