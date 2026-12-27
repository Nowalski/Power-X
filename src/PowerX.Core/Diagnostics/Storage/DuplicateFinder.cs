using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PowerX.Core.Diagnostics.Storage;

/// <summary>Files with identical content. <see cref="Paths"/> is sorted; every copy past the first
/// is space that could be recovered.</summary>
public sealed record DuplicateGroup(long Size, IReadOnlyList<string> Paths)
{
    public long Reclaimable => Size * Math.Max(0, Paths.Count - 1);
}

public sealed record DuplicateProgress(string Stage, long FilesDone, long FilesTotal, long BytesRead);

public sealed record DuplicateResult(IReadOnlyList<DuplicateGroup> Groups, bool Complete, int Unreadable, long BytesRead)
{
    public long Reclaimable => Groups.Sum(g => g.Reclaimable);
}

/// <summary>
/// Finds files with the same content, read-only. Three narrowing steps, so most files are never
/// read in full: same size (free, from the scan), then the same SHA-256 of their first and last
/// 64 KB, then the same SHA-256 of the whole file. Files under 1 MB are left out by default: there
/// are many and they free little. It only lists; removing a copy is the user's call, through the
/// Recycle Bin.
/// <para>
/// Hard links (one file under two names) would look like duplicates but deleting one frees
/// nothing; on Windows the finder asks each confirmed copy for its file id and folds names of the
/// same file together. Files are opened for reading with sharing for everyone. A file we can't
/// read at its scanned size is skipped and counted in <see cref="DuplicateResult.Unreadable"/>.
/// </para>
/// </summary>
public static partial class DuplicateFinder
{
    public const long DefaultMinBytes = 1024 * 1024;
    internal const int EdgeBytes = 64 * 1024;

    public static Task<DuplicateResult> FindAsync(IEnumerable<DuplicateCandidate> candidates,
        IProgress<DuplicateProgress>? progress = null, int maxParallelism = 4, CancellationToken ct = default) =>
        Task.Run(() => Find(candidates, progress, maxParallelism, ct), CancellationToken.None);

    private static DuplicateResult Find(IEnumerable<DuplicateCandidate> candidates, IProgress<DuplicateProgress>? progress,
                                        int maxParallelism, CancellationToken ct)
    {
        long bytesRead = 0;
        int unreadable = 0;
        var groups = new List<DuplicateGroup>();
        if (ct.IsCancellationRequested) return new DuplicateResult(groups, false, 0, 0);
        var bySize = candidates
            .GroupBy(c => c.Size)
            .Where(g => g.Key > 0)
            .Select(g => (Size: g.Key, Paths: g.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(g => g.Paths.Count > 1)
            .ToList();
        long total = bySize.Sum(g => (long)g.Paths.Count), done = 0;
        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(maxParallelism, 1, 16), CancellationToken = ct };
        bool complete = true;
        // Throttle before Progress<T> posts to the UI thread. A drive can have thousands of
        // same-size groups. Always send the final count for each stage.
        long nextReport = 0;
        void Report(string stage, long count, long target)
        {
            if (progress is null || (count < target && Environment.TickCount64 < nextReport)) return;
            nextReport = Environment.TickCount64 + 250;
            progress.Report(new DuplicateProgress(stage, count, target, Interlocked.Read(ref bytesRead)));
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            // Step 2: first and last 64 KB.
            var edgeGroups = new List<(long Size, List<string> Paths)>();
            foreach (var (size, sameSize) in bySize)
            {
                ct.ThrowIfCancellationRequested();
                var hashes = new (string Path, string? Hash)[sameSize.Count];
                Parallel.For(0, sameSize.Count, opts, i =>
                {
                    var h = Hash(sameSize[i], size, edgesOnly: true, ct, ref bytesRead);
                    if (h is null) Interlocked.Increment(ref unreadable);
                    hashes[i] = (sameSize[i], h);
                });
                done += sameSize.Count;
                Report("Comparing the start and end of same-size files", done, total);
                foreach (var g in hashes.Where(h => h.Hash is not null).GroupBy(h => h.Hash).Where(g => g.Count() > 1))
                    edgeGroups.Add((size, g.Select(x => x.Path).ToList()));
            }

            // Step 3: whole file, only for what is still tied.
            long fullTotal = edgeGroups.Sum(g => (long)g.Paths.Count), fullDone = 0;
            foreach (var (size, paths) in edgeGroups)
            {
                ct.ThrowIfCancellationRequested();
                var hashes = new (string Path, string? Hash)[paths.Count];
                if (size <= 2L * EdgeBytes)
                {
                    // The edges already covered the whole file.
                    for (int i = 0; i < paths.Count; i++) hashes[i] = (paths[i], "edges");
                }
                else
                {
                    Parallel.For(0, paths.Count, opts, i =>
                    {
                        var h = Hash(paths[i], size, edgesOnly: false, ct, ref bytesRead);
                        if (h is null) Interlocked.Increment(ref unreadable);
                        hashes[i] = (paths[i], h);
                    });
                }
                fullDone += paths.Count;
                Report("Confirming identical files", fullDone, fullTotal);
                foreach (var g in hashes.Where(h => h.Hash is not null).GroupBy(h => h.Hash).Where(g => g.Count() > 1))
                {
                    var unique = FoldHardLinks(g.Select(x => x.Path).ToList());
                    if (unique.Count > 1)
                        groups.Add(new DuplicateGroup(size, unique.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()));
                }
            }
        }
        catch (OperationCanceledException) { complete = false; }

        groups.Sort((a, b) => b.Reclaimable.CompareTo(a.Reclaimable));
        return new DuplicateResult(groups, complete, unreadable, Interlocked.Read(ref bytesRead));
    }

    /// <summary>Whether a copy besides <paramref name="path"/> is still there at the same size. The
    /// result can be hours old when a copy is removed, and the one meant to stay may be gone or
    /// rewritten by then.</summary>
    public static bool AnotherCopyRemains(DuplicateGroup group, string path) => group.Paths.Any(p =>
    {
        if (p.Equals(path, StringComparison.OrdinalIgnoreCase)) return false;
        try { return new FileInfo(OperatingSystem.IsWindows() ? CleanupScanner.VerbatimPath(p) : p) is { Exists: true } f && f.Length == group.Size; }
        catch (Exception) { return false; }
    });

    private static FileStream Open(string path, FileOptions options) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, options);

    /// <summary>Compare only files that still match the scanned size. In particular, a small file
    /// that grew since the scan must never qualify as fully compared on edge hashes alone.</summary>
    private static string? Hash(string path, long size, bool edgesOnly, CancellationToken ct, ref long bytesRead)
    {
        try
        {
            using var fs = Open(path, edgesOnly ? FileOptions.RandomAccess : FileOptions.SequentialScan);
            if (fs.Length != size) return null;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            // A full pass used to allocate a new 1 MB array per file. Keep the read bounded
            // even when another process is continually appending to the file.
            int block = edgesOnly ? EdgeBytes : 1024 * 1024;
            var buffer = ArrayPool<byte>.Shared.Rent(block);
            try
            {
                long remaining = size;
                while (remaining > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(block, remaining);
                    fs.ReadExactly(buffer.AsSpan(0, count));
                    sha.AppendData(buffer, 0, count);
                    Interlocked.Add(ref bytesRead, count);
                    remaining -= count;
                    if (edgesOnly && remaining > EdgeBytes)
                    {
                        fs.Seek(size - EdgeBytes, SeekOrigin.Begin);
                        remaining = EdgeBytes;
                    }
                }
                return fs.Length == size ? Convert.ToHexString(sha.GetHashAndReset()) : null;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>Keep one name per physical file (Windows file id); elsewhere, every name.</summary>
    private static List<string> FoldHardLinks(List<string> paths)
    {
        if (!OperatingSystem.IsWindows()) return paths;
        var seen = new HashSet<(uint, ulong)>();
        var result = new List<string>();
        foreach (var p in paths)
        {
            if (FileId(p) is { } id && !seen.Add(id)) continue;
            result.Add(p);
        }
        return result;
    }

    private static (uint Volume, ulong Index)? FileId(string path)
    {
        try
        {
            using var fs = Open(path, FileOptions.None);
            if (GetFileInformationByHandle(fs.SafeFileHandle, out var info))
                return (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        }
        catch { }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]   // FILETIME is two DWORDs: 4-byte aligned
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out BY_HANDLE_FILE_INFORMATION info);
}
