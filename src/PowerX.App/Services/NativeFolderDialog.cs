using System.Runtime.InteropServices;

namespace PowerX.App.Services;

/// <summary>
/// The Win32 choose-a-folder dialog (<c>IFileOpenDialog</c>). The WinUI <c>FolderPicker</c> does not
/// open in an elevated app, for the same reason as in <see cref="NativeFileDialog"/>.
/// </summary>
internal static class NativeFolderDialog
{
    private const uint PickFolders = 0x20, ForceFileSystem = 0x40, NoChangeDir = 0x8, DontAddToRecent = 0x02000000;
    private const uint FileSystemPath = 0x80058000;
    private const int Cancelled = unchecked((int)0x800704C7);

    /// <summary>The chosen folder, or null when cancelled.</summary>
    public static string? PickFolder(nint ownerHwnd, string title)
    {
        var dialog = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7"), throwOnError: true)!)!;
        try
        {
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | PickFolders | ForceFileSystem | NoChangeDir | DontAddToRecent);
            dialog.SetTitle(title);
            int shown = dialog.Show(ownerHwnd);
            if (shown == Cancelled) return null;
            Marshal.ThrowExceptionForHR(shown);
            dialog.GetResult(out var item);
            item.GetDisplayName(FileSystemPath, out string path);
            return path;
        }
        finally { Marshal.FinalReleaseComObject(dialog); }
    }

    // Only up to the last method used, in the order Windows declares them.
    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(nint owner);
        void SetFileTypes(uint count, nint types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(nint events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out nint result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}
