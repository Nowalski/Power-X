using System.Runtime.InteropServices;

namespace PowerX.Core.Diagnostics.Storage;

/// <summary>The folders the Storage explorer will not offer to send to the Recycle Bin.</summary>
public sealed record ProtectedFolders(
    IReadOnlyList<string> Subtrees,   // nothing inside these, nor the folder itself
    IReadOnlyList<string> Exact,      // these folders themselves (their content is the user's)
    IReadOnlyList<string>? ExactChildrenOf = null)   // every folder directly inside these (each profile in Users)
{
    /// <summary>This PC's: Windows, Program Files (both), ProgramData (and its Microsoft folder),
    /// the Users folder and every profile in it (other accounts, Public, Default), the current
    /// user's profile root and its well-known folders (Desktop, Documents, Downloads, OneDrive, ...).</summary>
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
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrEmpty(programData)) Add(subtrees, Path.Combine(programData, "Microsoft"));

        var children = new List<string>();
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(exact, profile);
        Add(exact, programData);
        if (!string.IsNullOrEmpty(profile) && Path.GetDirectoryName(profile.TrimEnd('\\', '/')) is { } users)
        {
            Add(exact, users);
            Add(children, users);   // another account's profile is not this user's to throw away
        }
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyMusic,
                     Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.Favorites,
                     Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonDocuments,
                 })
            Add(exact, Environment.GetFolderPath(f));
        try { Add(exact, SafeFolder.KnownFolder(SafeFolder.FolderIdDownloads)); } catch (Exception) { }
        foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            Add(exact, Environment.GetEnvironmentVariable(v));
        if (!string.IsNullOrEmpty(profile))
        {
            foreach (var name in new[] { "Downloads", "OneDrive", "AppData", "Saved Games", "Contacts", "Links", "Searches", "3D Objects" })
                Add(exact, Path.Combine(profile, name));
            Add(exact, Path.Combine(profile, "AppData", "LocalLow"));
        }
        return new ProtectedFolders(subtrees, exact, children);
    }
}

/// <summary>
/// Removing things from the Storage explorer: only ever to the Recycle Bin, never for good, and
/// never Windows, programs or the folders a user profile is built from.
/// </summary>
public static partial class StorageSafety
{
    private static readonly string[] RootSystemNames =
        ["pagefile.sys", "hiberfil.sys", "swapfile.sys", "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "bootmgr", "$WinREAgent",
         "Documents and Settings", "Config.Msi", "DumpStack.log.tmp", "BOOTNXT", "EFI"];

    /// <summary>Why <paramref name="path"/> may not be sent to the Recycle Bin, or null when it may.</summary>
    public static string? WhyNotRemovable(string path, ProtectedFolders folders)
    {
        if (string.IsNullOrWhiteSpace(path)) return "No path.";
        // The fast scan's "<NTFS metadata>" pseudo-folder ($MFT, the change journal): no real path
        // has angle brackets on Windows, and these are the file system's own structures.
        if (path.Contains(MftIndex.MetadataFolderName, StringComparison.Ordinal))
            return "This is the file system's own data (NTFS metadata); Windows manages it.";
        // Windows drops trailing dots and spaces from a path, so "backup." opens its neighbour
        // "backup", and the shell would recycle that one instead. Such a name has no plain path.
        foreach (var part in path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            if (part is not "." and not ".." && part[^1] is '.' or ' ')
                return "Its name ends in a dot or a space, which Windows cannot tell apart from the same name without it.";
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
        // A folder that holds one of them (Documents moved to D:\Data\Documents, asked for D:\Data)
        // would take it along.
        foreach (var inner in folders.Subtrees.Concat(folders.Exact))
            if (Norm(inner).StartsWith(norm + "\\", StringComparison.OrdinalIgnoreCase))
                return $"It contains {inner.TrimEnd('\\', '/')}, which Windows or your user profile relies on.";
        int cut = norm.LastIndexOf('\\');
        if (folders.ExactChildrenOf is { } parents && cut > 0)
            foreach (var c in parents)
                if (Norm(c).Length > 0 && norm[..cut].Equals(Norm(c), StringComparison.OrdinalIgnoreCase))
                    return "This is a user profile. Remove accounts from Settings > Accounts.";
        return null;
    }

    /// <summary>
    /// What the question before Send to Recycle Bin says about getting the item back.
    /// Online-only cloud files (<paramref name="onlineOnlyBytes"/>) are not on this PC, so they
    /// do not end up in its Recycle Bin: deleting one deletes it from the cloud and every other
    /// device, and only the cloud service's own recycle bin has it, for a limited time.
    /// </summary>
    public static string RestoreNote(long localBytes, long onlineOnlyBytes)
    {
        const string bin = "restore it from the Recycle Bin. If Windows cannot recycle it (too big for the bin, or a drive without one), it asks before deleting it for good.";
        const string cloud = "Deleting online-only files also removes them from the cloud and from your other devices. "
            + "They do not go to this PC's Recycle Bin; look for them in the recycle bin on the cloud service's website (OneDrive keeps them for a limited time).";
        if (onlineOnlyBytes <= 0) return "You can " + bin;
        return localBytes <= 0 ? $"All of it ({CleanupScanner.FormatBytes(onlineOnlyBytes)}) is online-only. {cloud}"
            : $"Another {CleanupScanner.FormatBytes(onlineOnlyBytes)} is online-only. {cloud} For the rest: you can {bin}";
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
        // The checks above read the path as text. Ask Windows where the item really is (the
        // item itself, never what it links to): a folder above it that is a junction, or an 8.3
        // short name (C:\PROGRA~1), would otherwise lead the elevated shell somewhere the text
        // check never saw. Only the real path is accepted, and it is what the shell is given.
        if (RealPath(path) is not { } real) return "Windows could not say where it is, so it was left alone.";
        if (!real.Equals(Norm(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase))
            return $"It is reached through a link or a short name; it really is {real}. Open that folder and remove it from there.";
        if (WhyNotRemovable(real, folders) is { } whyReal) return whyReal;
        var op = new SHFILEOPSTRUCTW
        {
            wFunc = FO_DELETE,
            pFrom = real + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT | FOF_NOERRORUI,
        };
        int rc = SHFileOperationW(ref op);
        if (op.fAnyOperationsAborted) return "Cancelled.";
        if (rc != 0) return $"Windows could not move it to the Recycle Bin (code 0x{rc:X}). It may be in use.";
        return File.Exists(path) || Directory.Exists(path) ? "Part of it could not be moved (in use, or access denied)." : null;
    }

    /// <summary>The item's final path, as Windows resolves its handle (opened without following
    /// the item's own link), as an ordinary X:\ or \\server path; null when it cannot be told.</summary>
    private static string? RealPath(string path)
    {
        try
        {
            using var h = SafeFolder.OpenNoFollow(path, 0);
            if (h.IsInvalid) return null;
            string? final = SafeFolder.FinalPath(h);
            if (final is null) return null;
            string plain = SafeFolder.StripDevicePrefix(final);
            // A volume without a drive letter comes back as Volume{guid}\...: not checkable.
            if (!(plain.Length >= 3 && char.IsAsciiLetter(plain[0]) && plain[1] == ':' && plain[2] == '\\')
                && !plain.StartsWith(@"\\", StringComparison.Ordinal))
                return null;
            return Norm(plain);
        }
        catch (Exception) { return null; }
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
