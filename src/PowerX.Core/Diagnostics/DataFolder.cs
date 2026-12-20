using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace PowerX.Core.Diagnostics;

/// <summary>
/// Where PowerX keeps its own files, handed out only after checking the folder is safe to write.
///
/// PowerX always runs elevated, but %LOCALAPPDATA% belongs to the user: any program they run,
/// without elevation, can replace a folder there with a junction (to C:\Windows, or to an object
/// manager directory that turns a single file name into a link to any file). PowerX's elevated
/// write would then land wherever that points. So a write location is only returned when neither
/// it nor any folder above it is a link and Windows agrees it lives where PowerX expects. When the
/// check fails, callers skip the write; reading is still fine.
/// </summary>
public static class DataFolder
{
    /// <summary>%LOCALAPPDATA%\PowerX, for reading. Writes go through <see cref="Writable"/>.</summary>
    public static string ReadPath => Path.Combine(
        SafeFolder.UserLocalAppData() ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PowerX");

    /// <summary>
    /// %LOCALAPPDATA%\PowerX, created if needed, or null when it (or a folder above it) is a link,
    /// resolves somewhere else, or %LOCALAPPDATA% points outside the user's profile. Null means:
    /// do not write.
    /// </summary>
    public static string? Writable()
    {
        string? local = SafeFolder.UserLocalAppData();
        if (local is null) return null;
        string dir = Path.Combine(local, "PowerX");
        return SafeFolder.EnsureDirectory(dir) ? dir : null;
    }

    // ---------------------------------------------------------------- machine-wide, admin-only

    /// <summary>%ProgramData%\PowerX. ProgramData itself comes from HKLM, which the user cannot redirect.</summary>
    internal static string MachineRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PowerX");

    /// <summary>Parent of the per-run report folders.</summary>
    public static string ReportsRoot => Path.Combine(MachineRoot, "reports");

    /// <summary>
    /// %ProgramData%\PowerX\<paramref name="name"/>, created (or re-secured) so that only SYSTEM and
    /// Administrators can write to it, with inheritance from ProgramData switched off: by default
    /// any user may create folders in ProgramData, so a folder there is only trustworthy once
    /// PowerX has set its permissions. Null when it is a link or cannot be secured.
    /// </summary>
    public static string? MachineFolder(string name) =>
        ProtectedFolder.Ensure(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ["PowerX", name], readerOnLast: null);

    /// <summary>
    /// A new, empty folder under <see cref="ReportsRoot"/> for one report run. Only administrators
    /// can write to it; the signed-in user can read it, because the report opens in their own,
    /// unelevated browser. Report folders older than a week are removed on the way.
    /// </summary>
    public static string? NewReportFolder()
    {
        PruneOldReports();
        return EnsureReportFolder(Path.Combine(ReportsRoot, RandomName()));
    }

    /// <summary>
    /// Create (or re-secure) <paramref name="dir"/>, which must be a direct child of
    /// <see cref="ReportsRoot"/>, as a report folder. Returns the folder, or null.
    /// </summary>
    public static string? EnsureReportFolder(string dir)
    {
        string full = SafeFolder.Normalize(dir);
        string? parent = Path.GetDirectoryName(full);
        if (parent is null || !parent.Equals(SafeFolder.Normalize(ReportsRoot), StringComparison.OrdinalIgnoreCase))
            return null;
        return ProtectedFolder.Ensure(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ["PowerX", "reports", Path.GetFileName(full)],
            readerOnLast: WindowsIdentity.GetCurrent().User);
    }

    /// <summary>A folder name nobody can guess ahead of time.</summary>
    internal static string RandomName() => Guid.NewGuid().ToString("N");

    private static void PruneOldReports()
    {
        try
        {
            // Only folders PowerX made itself, inside the admin-only reports folder, so nothing
            // unprivileged can have planted a link in here for this delete to follow.
            // Any user may create folders in ProgramData, so the reports folder may have been made
            // (and filled) by someone else before PowerX first ran: secure it before walking it,
            // so nothing in it can be renamed or swapped for a junction during the delete.
            if (MachineFolder("reports") is not { } root) return;
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            foreach (var d in new DirectoryInfo(root).EnumerateDirectories())
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (d.Name.Length != 32 || d.CreationTimeUtc >= DateTime.UtcNow.AddDays(-7)) continue;
                // A folder PowerX made is owned by Administrators (ProtectedFolder.Secure). One a
                // user planted here is owned by that user, who can still change what is inside it
                // (and its creation time), so it is never deleted recursively.
                try
                {
                    if (d.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
                        !owner.Equals(administrators))
                        continue;
                    d.Delete(recursive: true);
                }
                catch (Exception) { /* in use; next time */ }
            }
        }
        catch (Exception) { /* best effort */ }
    }
}

/// <summary>Creates and re-secures admin-only folders, through handles that never follow a link.</summary>
internal static partial class ProtectedFolder
{
    /// <summary>
    /// Make <paramref name="baseDir"/>\<paramref name="parts"/>... exist with a protected DACL:
    /// SYSTEM and Administrators full control, nothing inherited. <paramref name="readerOnLast"/>
    /// additionally gets read access to the last folder. Returns the final folder, or null when a
    /// folder on the way is a link, resolves elsewhere, or cannot be secured.
    /// </summary>
    internal static string? Ensure(string baseDir, IReadOnlyList<string> parts, SecurityIdentifier? readerOnLast)
    {
        try
        {
            if (SafeFolder.CheckDirectory(baseDir) is not null) return null;
            string cur = SafeFolder.Normalize(baseDir);
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].Length == 0 || parts[i].IndexOfAny(['\\', '/', ':']) >= 0 || parts[i] is "." or "..")
                    return null;
                cur = Path.Combine(cur, parts[i]);
                var security = Dacl(i == parts.Count - 1 ? readerOnLast : null);

                // Does nothing when the folder already exists, which is why it is re-secured below:
                // someone else may have created it first, with permissions of their choosing.
                security.CreateDirectory(cur);
                if (SafeFolder.CheckDirectory(cur) is not null) return null;
                if (!Secure(cur, security)) return null;
            }
            return cur;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static DirectorySecurity Dacl(SecurityIdentifier? reader)
    {
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        if (reader is not null)
            sec.AddAccessRule(new FileSystemAccessRule(reader,
                FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        return sec;
    }

    /// <summary>
    /// Set the DACL, then the owner (Administrators), each through a handle opened without
    /// following links and checked to still be the expected folder. Setting them by path would
    /// let a folder swapped for a junction after the check hand its new permissions to whatever
    /// the junction points at. The owner matters as much as the DACL: an owner can always rewrite
    /// the permissions, so a folder still owned by the user is not protected.
    /// </summary>
    private static bool Secure(string dir, DirectorySecurity dacl)
    {
        using (var h = SafeFolder.OpenNoFollow(dir, READ_CONTROL | WRITE_DAC))
        {
            if (h.IsInvalid || !SafeFolder.IsExpectedDirectory(h, dir)) return false;
            if (!SetKernelObjectSecurity(h, DACL_SECURITY_INFORMATION, dacl.GetSecurityDescriptorBinaryForm()))
                return false;
        }

        var owner = new DirectorySecurity();
        owner.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        using (var h = SafeFolder.OpenNoFollow(dir, READ_CONTROL | WRITE_OWNER))
        {
            if (h.IsInvalid || !SafeFolder.IsExpectedDirectory(h, dir)) return false;
            return SetKernelObjectSecurity(h, OWNER_SECURITY_INFORMATION, owner.GetSecurityDescriptorBinaryForm());
        }
    }

    private const uint READ_CONTROL = 0x00020000;
    private const uint WRITE_DAC = 0x00040000;
    private const uint WRITE_OWNER = 0x00080000;
    private const uint OWNER_SECURITY_INFORMATION = 0x1;
    private const uint DACL_SECURITY_INFORMATION = 0x4;

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKernelObjectSecurity(SafeFileHandle handle, uint securityInformation, byte[] securityDescriptor);
}

/// <summary>
/// Checks that make a folder safe for an elevated process to write into or delete from by path.
/// A folder passes only when it exists, neither it nor any folder above it up to the drive root
/// is a reparse point (junction, symbolic link, mount point), and its final path, as Windows
/// resolves it, is the path that was asked for.
/// </summary>
internal static partial class SafeFolder
{
    internal static readonly Guid FolderIdLocalAppData = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    internal static readonly Guid FolderIdProfile = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");
    internal static readonly Guid FolderIdRoamingAppData = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
    internal static readonly Guid FolderIdLocalLowAppData = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");
    internal static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    // Short reasons, phrased to follow "skipped: ".
    internal const string IsLink = "folder is a link";
    internal const string ParentIsLink = "a folder above it is a link";
    internal const string ResolvesElsewhere = "folder resolves to a different location";
    internal const string CannotOpen = "folder could not be checked";
    internal const string OutsideProfile = "AppData points outside your user profile";

    /// <summary>
    /// %LOCALAPPDATA%, but only when it lies inside the user's real profile folder. The shell
    /// reads it from HKCU User Shell Folders, which any program of the user can rewrite (to
    /// C:\Windows, say); the profile folder itself comes from HKLM's ProfileList and cannot be
    /// redirected that way. The TEMP variable is not used at all for the same reason.
    /// </summary>
    internal static string? UserLocalAppData()
    {
        string? profile = KnownFolder(FolderIdProfile);
        string? local = KnownFolder(FolderIdLocalAppData);
        if (profile is null || local is null) return null;
        try
        {
            local = Normalize(local);
            profile = Normalize(profile);
        }
        catch (Exception) { return null; }
        return IsStrictlyInside(local, profile) ? local : null;
    }

    /// <summary>The user's real profile folder, normalized, or null.</summary>
    internal static string? UserProfile()
    {
        try { return KnownFolder(FolderIdProfile) is { } p ? Normalize(p) : null; }
        catch (Exception) { return null; }
    }

    internal static bool IsStrictlyInside(string path, string parent)
    {
        string p = WithSeparator(parent);
        return path.Length > p.Length && path.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A full path without trailing separators (except a bare drive root).</summary>
    internal static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static string WithSeparator(string p) => p.EndsWith('\\') ? p : p + "\\";

    /// <summary>Turn a GetFinalPathNameByHandle result (\\?\C:\x, \\?\UNC\srv\x) back into an ordinary path.</summary>
    internal static string StripDevicePrefix(string final)
    {
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
        if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) return final[4..];
        return final;
    }

    internal static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(StripDevicePrefix(a)),
                      Path.TrimEndingDirectorySeparator(StripDevicePrefix(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when <paramref name="dir"/> is a real folder at exactly that path, otherwise why not.</summary>
    internal static string? CheckDirectory(string dir) => Check(dir, out _);

    /// <summary>
    /// <see cref="CheckDirectory"/>, also giving the folder's final path as Windows reports it
    /// (\\?\C:\...) when it passes, for use as a containment root.
    /// </summary>
    internal static string? Check(string dir, out string? finalPath)
    {
        finalPath = null;
        string full;
        try { full = Normalize(dir); }
        catch (Exception) { return CannotOpen; }

        bool self = true;
        for (string? p = full; p is not null; p = Path.GetDirectoryName(p), self = false)
        {
            uint? attributes = AttributesNoFollow(p);
            if (attributes is null) return CannotOpen;
            if ((attributes.Value & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return self ? IsLink : ParentIsLink;
            if (self && (attributes.Value & FILE_ATTRIBUTE_DIRECTORY) == 0) return CannotOpen;
        }

        // The attribute walk cannot see everything (a subst drive, a link swapped in a moment
        // ago), so also ask where the folder really is, and insist it is where it was named.
        using var h = CreateFile(full, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, 0, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, 0);
        if (h.IsInvalid) return CannotOpen;
        string? final = FinalPath(h);
        if (final is null) return CannotOpen;
        if (!SamePath(final, LongPath(full))) return ResolvesElsewhere;
        finalPath = final;
        return null;
    }

    /// <summary>
    /// Create <paramref name="dir"/> (and missing folders above it) only beneath folders that
    /// pass <see cref="CheckDirectory"/>, then check the result. False means: do not write there.
    /// </summary>
    internal static bool EnsureDirectory(string dir)
    {
        try
        {
            string full = Normalize(dir);
            if (AttributesNoFollow(full) is not null) return CheckDirectory(full) is null;
            string? parent = Path.GetDirectoryName(full);
            if (parent is null || !EnsureDirectory(parent)) return false;
            Directory.CreateDirectory(full);
            return CheckDirectory(full) is null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Open a file or folder itself, never what it links to.</summary>
    internal static SafeFileHandle OpenNoFollow(string path, uint access) =>
        CreateFile(path, access | FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, 0);

    /// <summary>The handle is a real folder (not a link) whose final path is <paramref name="expected"/>.</summary>
    internal static bool IsExpectedDirectory(SafeFileHandle h, string expected)
    {
        if (!GetFileInformationByHandle(h, out var info)) return false;
        if ((info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return false;
        if ((info.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) return false;
        string? final = FinalPath(h);
        return final is not null && SamePath(final, LongPath(Normalize(expected)));
    }

    private static uint? AttributesNoFollow(string path)
    {
        using var h = OpenNoFollow(path, 0);
        if (h.IsInvalid) return null;
        return GetFileInformationByHandle(h, out var info) ? info.FileAttributes : null;
    }

    internal static unsafe string? FinalPath(SafeFileHandle h)
    {
        char[] buf = new char[1024];
        while (true)
        {
            uint n;
            fixed (char* b = buf) n = GetFinalPathNameByHandle(h, b, (uint)buf.Length, 0);
            if (n == 0) return null;
            if (n < buf.Length) return new string(buf, 0, (int)n);
            if (n > 32_768) return null;
            buf = new char[n + 1];
        }
    }

    /// <summary>The path with any 8.3 short names expanded (a TEMP of C:\Users\RUNNER~1\... say),
    /// so it compares equal to the final path Windows reports.</summary>
    private static unsafe string LongPath(string path)
    {
        char[] buf = new char[1024];
        while (true)
        {
            uint n;
            fixed (char* b = buf) n = GetLongPathName(path, b, (uint)buf.Length);
            if (n == 0) return path;
            if (n < buf.Length) return new string(buf, 0, (int)n);
            if (n > 32_768) return path;
            buf = new char[n + 1];
        }
    }

    internal static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(in id, 0, 0, out nint p) != 0)
        {
            if (p != 0) Marshal.FreeCoTaskMem(p);
            return null;
        }
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    // ---------------------------------------------------------------- interop

    private const uint FILE_READ_ATTRIBUTES = 0x0080;
    private const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string fileName, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* buffer, uint length, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetLongPathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint GetLongPathName(string shortPath, char* buffer, uint length);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
