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
/// same file together. Files are opened for reading with sharing for everyone, so a file in use is
/// skipped (counted in <see cref="DuplicateResult.Unreadable"/>) rather than blocked on.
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
        var bySize = candidates
            .GroupBy(c => c.Size)
            .Where(g => g.Key > 0)
            .Select(g => (Size: g.Key, Paths: g.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(g => g.Paths.Count > 1)
            .ToList();
        long total = bySize.Sum(g => (long)g.Paths.Count), done = 0;
        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(maxParallelism, 1, 16), CancellationToken = ct };
        bool complete = true;

        try
        {
            // Step 2: first and last 64 KB.
            var edgeGroups = new List<(long Size, List<string> Paths)>();
            foreach (var (size, sameSize) in bySize)
            {
                ct.ThrowIfCancellationRequested();
                var hashes = new (string Path, string? Hash)[sameSize.Count];
                Parallel.For(0, sameSize.Count, opts, i =>
                {
                    var h = HashEdges(sameSize[i], out long read);
                    Interlocked.Add(ref bytesRead, read);
                    if (h is null) Interlocked.Increment(ref unreadable);
                    hashes[i] = (sameSize[i], h);
                });
                done += sameSize.Count;
                progress?.Report(new DuplicateProgress("Comparing the start and end of same-size files", done, total, Interlocked.Read(ref bytesRead)));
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
                        var h = HashAll(paths[i], ct, ref bytesRead);
                        if (h is null) Interlocked.Increment(ref unreadable);
                        hashes[i] = (paths[i], h);
                    });
                }
                fullDone += paths.Count;
                progress?.Report(new DuplicateProgress("Confirming identical files", fullDone, fullTotal, Interlocked.Read(ref bytesRead)));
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

    private static FileStream Open(string path, FileOptions options) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, options);

    /// <summary>SHA-256 of the first and last 64 KB (or the whole file if it is shorter than both).</summary>
    internal static string? HashEdges(string path, out long read)
    {
        read = 0;
        try
        {
            using var fs = Open(path, FileOptions.RandomAccess);
            long len = fs.Length;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[EdgeBytes];
            int n = ReadFull(fs, buf);
            sha.AppendData(buf, 0, n);
            read += n;
            if (len > 2L * EdgeBytes)
            {
                fs.Seek(-EdgeBytes, SeekOrigin.End);
                n = ReadFull(fs, buf);
                sha.AppendData(buf, 0, n);
                read += n;
            }
            else if (len > EdgeBytes)
            {
                n = ReadFull(fs, buf);   // the rest of a file between 64 and 128 KB
                sha.AppendData(buf, 0, n);
                read += n;
            }
            sha.AppendData(BitConverter.GetBytes(len));
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal static string? HashAll(string path, CancellationToken ct, ref long bytesRead)
    {
        try
        {
            using var fs = Open(path, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1024 * 1024];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, n);
                Interlocked.Add(ref bytesRead, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static int ReadFull(Stream s, byte[] buf)
    {
        int total = 0, n;
        while (total < buf.Length && (n = s.Read(buf, total, buf.Length - total)) > 0) total += n;
        return total;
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
