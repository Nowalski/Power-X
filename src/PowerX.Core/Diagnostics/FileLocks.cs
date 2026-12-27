using System.ComponentModel;
using System.IO.Enumeration;
using PowerX.Core.Interop;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;

namespace PowerX.Core.Diagnostics;

/// <summary>A program that has a file open.</summary>
/// <param name="StartedAt">When it started (FILETIME), which with the ID names one process for
/// <see cref="ProcessActions.EndTask(int, long?)"/>.</param>
/// <param name="Service">The service's short name when it runs as one, else null.</param>
/// <param name="Critical">Ending it would take Windows down.</param>
public sealed record FileLockHolder(int Pid, long StartedAt, string Name, string? Service, bool Critical);

/// <param name="Checked">How many files were asked about.</param>
/// <param name="Capped">The folder holds more files than were asked about.</param>
/// <param name="NotChecked">Files Windows would not answer for.</param>
public sealed record FileLockReport(string Path, bool IsFolder, int Checked, bool Capped, int NotChecked, IReadOnlyList<FileLockHolder> Holders)
{
    /// <summary>Folders inside this one that could not be opened, so nothing in them was checked.</summary>
    public int FoldersNotOpened { get; init; }
}

/// <summary>
/// "What is using this file?", asked of Windows' Restart Manager. Read-only. It knows about programs
/// and services with a file open; it does not know about a program that only has a folder open (as its
/// working folder, say) or about drivers, so no answer is not proof that nothing holds it.
/// </summary>
public static class FileLocks
{
    public const int MaxFiles = 5000;
    private const int Batch = 500;

    /// <summary>
    /// Why this path is not looked up, or null when it may be. Only a plain path on a drive of this
    /// PC: PowerX runs as administrator, and opening <c>\\server\share</c> would sign in to whatever
    /// server that names, while <c>\\?\</c> and <c>\\.\</c> reach devices.
    /// </summary>
    public static string? Refusal(string path)
    {
        if (path.Length == 0) return "Choose a file or folder first.";
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return "Only files on this PC can be checked. For a file on another computer, check on that computer.";
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/'))
            return @"Give the whole path, starting with the drive, such as C:\Folder\file.txt.";
        return path.IndexOf(':', 2) >= 0 || path.IndexOfAny(['*', '?', '"', '<', '>', '|', '\0']) >= 0
            ? "This is not a valid path." : null;
    }

    /// <summary>A path as people paste it: Explorer's "Copy as path" puts it in quotes.</summary>
    public static string Clean(string path) => path.Trim().Trim('"').Trim();

    public static ProviderResult<FileLockReport> Find(string path, CancellationToken ct = default)
    {
        path = Clean(path);
        if (Refusal(path) is { } refusal) return ProviderResult<FileLockReport>.NotAvailable(refusal);
        try
        {
            path = Path.GetFullPath(path);
            if (new DriveInfo(path[..1]).DriveType == DriveType.Network)
                return ProviderResult<FileLockReport>.NotAvailable("Only files on this PC can be checked, and this drive is on another computer.");
            bool folder = Directory.Exists(path);
            if (!folder && !File.Exists(path)) return ProviderResult<FileLockReport>.NotAvailable("There is no file or folder at this path.");
            FileSystemInfo item = folder ? new DirectoryInfo(path) : new FileInfo(path);
            if (item.LinkTarget is { } target)
                return ProviderResult<FileLockReport>.NotAvailable($"This is a link. Check what it points to instead: {target}");

            int closed = 0;
            var (files, capped) = folder ? FilesIn(path, MaxFiles, out closed) : ([path], false);
            if (files.Count == 0 && closed > 0)
                return ProviderResult<FileLockReport>.NotAvailable("The files in this folder could not be listed, so nothing was checked. PowerX may not be allowed to open it.");
            var found = new Dictionary<(int, long), FileLockHolder>();
            int failed = 0;
            foreach (var batch in files.Chunk(Batch)) failed += Ask(batch, found, ct);
            if (files.Count > 0 && failed == files.Count)
                return ProviderResult<FileLockReport>.NotAvailable("Windows could not say who is using this.");
            var holders = found.Values.OrderBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(h => h.Pid).ToList();
            return ProviderResult<FileLockReport>.Ok(new FileLockReport(path, folder, files.Count - failed, capped, failed, holders) { FoldersNotOpened = closed });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return ProviderResult<FileLockReport>.NotAvailable(ex.Message); }
    }

    /// <summary>The files in a folder and below it, without following links out of it. Restart
    /// Manager answers for files only, so a folder is asked about through what is in it.</summary>
    internal static (IReadOnlyList<string> Files, bool Capped) FilesIn(string folder, int max) => FilesIn(folder, max, out _);

    internal static (IReadOnlyList<string> Files, bool Capped) FilesIn(string folder, int max, out int foldersNotOpened)
    {
        using var walk = new FileWalk(folder);
        var files = new List<string>();
        bool capped = false;
        while (walk.MoveNext())
        {
            if (files.Count == max) { capped = true; break; }
            files.Add(walk.Current);
        }
        foldersNotOpened = walk.NotOpened;
        return (files, capped);
    }

    /// <summary>Every file below a folder. A folder that cannot be opened is passed over like
    /// IgnoreInaccessible does, but counted: the answer used to read as if it had been checked.</summary>
    private sealed class FileWalk(string folder) : FileSystemEnumerator<string>(folder, new EnumerationOptions
    {
        RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint,
    })
    {
        public int NotOpened { get; private set; }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry) => !entry.IsDirectory;
        protected override string TransformEntry(ref FileSystemEntry entry) => entry.ToFullPath();
        protected override bool ContinueOnError(int error) { NotOpened++; return true; }
    }

    /// <summary>Asks about several files at once. One file Windows chokes on fails the whole question,
    /// so a failed batch is halved until that file is alone. Returns how many were left without an answer.</summary>
    private static int Ask(string[] files, Dictionary<(int, long), FileLockHolder> found, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (TryAsk(files, found)) return 0;
        if (files.Length == 1) return 1;
        int half = files.Length / 2;
        return Ask(files[..half], found, ct) + Ask(files[half..], found, ct);
    }

    private static unsafe bool TryAsk(string[] files, Dictionary<(int, long), FileLockHolder> found)
    {
        char* key = stackalloc char[RestartManager.SessionKeyChars];
        new Span<char>(key, RestartManager.SessionKeyChars).Clear();
        int status = RestartManager.RmStartSession(out uint session, 0, key);
        if (status != 0) throw new Win32Exception(status);
        try
        {
            if (RestartManager.RmRegisterResources(session, (uint)files.Length, files, 0, 0, 0, 0) != 0) return false;
            // The list can grow between asking for its size and reading it.
            uint room = 16;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                var list = new RestartManager.RM_PROCESS_INFO[room];
                uint count = room;
                fixed (RestartManager.RM_PROCESS_INFO* p = list)
                {
                    status = RestartManager.RmGetList(session, out uint needed, ref count, p, out _);
                    if (status == RestartManager.ErrorMoreData) { room = needed + 8; continue; }
                    if (status != 0) return false;
                    for (int i = 0; i < count; i++) Add(p + i, found);
                }
                return true;
            }
            return false;
        }
        finally { RestartManager.RmEndSession(session); }
    }

    private static unsafe void Add(RestartManager.RM_PROCESS_INFO* p, Dictionary<(int, long), FileLockHolder> found)
    {
        int pid = (int)p->ProcessId;
        long started = ((long)p->StartHigh << 32) | p->StartLow;
        if (found.ContainsKey((pid, started))) return;
        string name = new(p->AppName), service = new(p->ServiceShortName);
        found[(pid, started)] = new FileLockHolder(pid, started, name.Length > 0 ? name : $"Process {pid}",
            p->ApplicationType == RestartManager.RmService && service.Length > 0 ? service : null,
            p->ApplicationType == RestartManager.RmCritical || ProcessActions.IsCritical(pid));
    }
}
