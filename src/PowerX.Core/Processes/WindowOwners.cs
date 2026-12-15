using System.Runtime.InteropServices;
using PowerX.Core.Interop;

namespace PowerX.Core.Processes;

/// <summary>
/// Which processes have a window on the desktop: the test Task Manager uses for "Apps". A window
/// counts when it is visible, has a title, is not owned by another window, is not a tool window
/// and is not cloaked (a suspended Store app keeps an invisible, cloaked frame).
/// </summary>
public static unsafe class WindowOwners
{
    /// <summary>The PIDs that own at least one such window. Empty if enumeration fails.</summary>
    public static IReadOnlySet<int> Pids()
    {
        var set = new HashSet<int>();
        var handle = GCHandle.Alloc(set);
        try
        {
            User32Windows.EnumWindows(&Visit, GCHandle.ToIntPtr(handle));
        }
        catch (Exception)
        {
            // No desktop (a service session) or a missing export: no apps, everything is background.
        }
        finally
        {
            handle.Free();
        }
        return set;
    }

    [UnmanagedCallersOnly]
    private static int Visit(nint hwnd, nint state)
    {
        try
        {
            if (!User32Windows.IsWindowVisible(hwnd)) return 1;
            if (User32Windows.GetWindow(hwnd, User32Windows.GW_OWNER) != 0) return 1;
            if (User32Windows.GetWindowTextLength(hwnd) == 0) return 1;
            if ((User32Windows.GetWindowLongPtr(hwnd, User32Windows.GWL_EXSTYLE) & User32Windows.WS_EX_TOOLWINDOW) != 0) return 1;
            if (User32Windows.DwmGetWindowAttribute(hwnd, User32Windows.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return 1;
            User32Windows.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0 && GCHandle.FromIntPtr(state).Target is HashSet<int> set) set.Add((int)pid);
        }
        catch (Exception)
        {
            // An exception must not cross back into user32; skip this window.
        }
        return 1;
    }
}
