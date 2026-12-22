using System.Runtime.InteropServices;
using PowerX.Core.Interop;

namespace PowerX.Core.Processes;

/// <summary>The processes with a window on the desktop, and those of them that do not answer Windows.</summary>
public sealed record WindowScan(IReadOnlySet<int> Apps, IReadOnlySet<int> Hung);

/// <summary>
/// Which processes have a window on the desktop: the test Task Manager uses for "Apps". A window
/// counts when it is visible, has a title, is not owned by another window, is not a tool window
/// and is not cloaked (a suspended Store app keeps an invisible, cloaked frame).
/// </summary>
public static unsafe class WindowOwners
{
    private sealed class Found
    {
        public readonly HashSet<int> Apps = [];
        public readonly HashSet<int> Hung = [];
    }

    /// <summary>The PIDs that own at least one such window. Empty if enumeration fails.</summary>
    public static WindowScan Scan()
    {
        var found = new Found();
        var handle = GCHandle.Alloc(found);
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
        return new WindowScan(found.Apps, found.Hung);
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
            // In place of a window that hangs, Windows shows a copy of it that belongs to dwm.exe.
            nint real = Behind(hwnd);
            User32Windows.GetWindowThreadProcessId(real != 0 ? real : hwnd, out uint pid);
            if (pid == 0 || GCHandle.FromIntPtr(state).Target is not Found found) return 1;
            found.Apps.Add((int)pid);
            if (real != 0 || IsHung(hwnd)) found.Hung.Add((int)pid);
        }
        catch (Exception)
        {
            // An exception must not cross back into user32; skip this window.
        }
        return 1;
    }

    private static bool IsHung(nint hwnd)
    {
        try { return User32Windows.IsHungAppWindow(hwnd); }
        catch (EntryPointNotFoundException) { return false; }
    }

    /// <summary>The hung window <paramref name="hwnd"/> stands in for, or 0 when it is an ordinary one.</summary>
    private static nint Behind(nint hwnd)
    {
        char* name = stackalloc char[8];
        int length = User32Windows.GetClassName(hwnd, name, 8);
        if (!new ReadOnlySpan<char>(name, Math.Max(0, length)).SequenceEqual("Ghost")) return 0;
        try { return User32Windows.HungWindowFromGhostWindow(hwnd); }
        catch (EntryPointNotFoundException) { return 0; }
    }
}
