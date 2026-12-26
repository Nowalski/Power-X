using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace PowerX.Core.Transactions;

/// <summary>
/// Append-only JSON-lines change history at
/// <c>%LOCALAPPDATA%\PowerX\change-history.jsonl</c>. Powers the Change History timeline
/// and "undo compatible changes".
/// </summary>
public sealed class ChangeLog
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly string _path;
    private readonly string _mutexName;
    private readonly Lock _gate = new();
    private readonly bool _defaultLocation;

    public ChangeLog(string? path = null)
    {
        _defaultLocation = path is null;
        _path = Path.GetFullPath(path ?? Path.Combine(Diagnostics.DataFolder.ReadPath, "change-history.jsonl"));
        string pathHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())));
        _mutexName = $"Local\\PowerX.ChangeLog.{pathHash}";
        FolderIsSafe();
    }

    /// <summary>
    /// PowerX writes this file elevated, and its folder (normally %LOCALAPPDATA%\PowerX) can be
    /// replaced by any program of the user with a junction that sends the write elsewhere. So
    /// every write first checks the folder is still a real folder at the expected path, and is
    /// skipped when it is not. Reading carries on either way.
    /// <para>
    /// The default location must also be the one <see cref="Diagnostics.DataFolder.Writable"/>
    /// approves. <see cref="Diagnostics.DataFolder.ReadPath"/> falls back to %LOCALAPPDATA% as the
    /// shell reports it, which any program of the user can point at C:\Windows (HKCU User Shell
    /// Folders); that folder is not a link, so the link check alone would let the elevated write
    /// through.
    /// </para>
    /// </summary>
    private bool FolderIsSafe()
    {
        string dir = Path.GetDirectoryName(_path)!;
        if (_defaultLocation)
            return Diagnostics.DataFolder.Writable() is { } writable && Diagnostics.SafeFolder.SamePath(writable, dir);
        return Diagnostics.SafeFolder.EnsureDirectory(dir);
    }

    /// <summary>Appends one record. False when nothing was written because the history's folder
    /// is not one an elevated write may use; the caller says so instead of losing it silently.</summary>
    public bool Append(ChangeRecord record)
    {
        lock (_gate)
        {
            return WithCrossProcessLock(() =>
            {
                if (!FolderIsSafe()) return false;
                // SafeFile refuses a link at the file name itself; FolderIsSafe covers the folders.
                // A crash or power cut in the middle of an earlier append can leave the file ending
                // in half a line. Appending straight after it glued this record onto that fragment,
                // and the reader then dropped both as one corrupt line, so start a fresh line.
                string text = JsonSerializer.Serialize(record, Json) + Environment.NewLine;
                if (EndsMidLine(_path)) text = Environment.NewLine + text;
                if (!Diagnostics.SafeFile.AppendAllText(_path, text))
                    throw new IOException("The change history file is a link or has other names; it was not written.");
                RotateIfLarge();
                return true;
            });
        }
    }

    // Keep the history file bounded. Once it passes ~2 MB, trim to the most recent ~2000 entries
    // (~0.5 MB) so it stays well under the trigger and doesn't rotate on every subsequent append.
    // Write the trimmed copy to a temp file and swap it in, so a crash mid-rotate can't lose the log.
    private void RotateIfLarge()
    {
        string? tmp = null;
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists || info.Length < 2_097_152 || !FolderIsSafe()) return;
            using var source = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            var keep = new Queue<string>(2000);
            while (reader.ReadLine() is { } line)
            {
                if (keep.Count == 2000) keep.Dequeue();
                keep.Enqueue(line);
            }
            tmp = Diagnostics.SafeFile.WriteNewTemp(_path, string.Join(Environment.NewLine, keep) + Environment.NewLine);
            File.Replace(tmp, _path, null, ignoreMetadataErrors: true);
            tmp = null;
        }
        catch (IOException) { /* append succeeded; retry rotation on a later append */ }
        catch (UnauthorizedAccessException) { /* append succeeded; retry rotation on a later append */ }
        finally
        {
            // A swap that failed (the file held open by a scanner, say) left its half-megabyte
            // temp copy behind, and every later append over the limit tried again and left one more.
            if (tmp is not null)
                try { File.Delete(tmp); } catch (Exception) { /* left for the next rotation attempt */ }
        }
    }

    public IReadOnlyList<ChangeRecord> ReadAll()
    {
        lock (_gate)
        {
            return WithCrossProcessLock(() =>
            {
                if (!File.Exists(_path)) return (IReadOnlyList<ChangeRecord>)[];
                var result = new List<ChangeRecord>();
                foreach (var line in File.ReadLines(_path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    // "required" only checks that a property is present: an explicit null
                    // still gets through, and a null TweakId made RevertableChanges throw on
                    // its dictionary key, losing the whole history over one bad line. A corrupt
                    // line is skipped, keeping the rest of the history readable.
                    if (ParseLine(line) is { } r) result.Add(r);
                }
                return (IReadOnlyList<ChangeRecord>)result;
            });
        }
    }

    /// <summary>True when the file exists, is not empty and its last byte is not a line feed.</summary>
    internal static bool EndsMidLine(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length == 0) return false;
            fs.Seek(-1, SeekOrigin.End);
            return fs.ReadByte() != '\n';
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    // Every record is written with TweakId as its first property.
    private const string RecordStart = "{\"TweakId\":";

    /// <summary>
    /// One history line. A line that does not parse may be a whole record that an older build
    /// appended right after a torn, half-written one; the record at the end is then still read.
    /// </summary>
    private static ChangeRecord? ParseLine(string line)
    {
        try
        {
            if (JsonSerializer.Deserialize<ChangeRecord>(line, Json) is { } r && IsComplete(r)) return r;
        }
        catch (JsonException) { /* try the tail below */ }

        int start = line.LastIndexOf(RecordStart, StringComparison.Ordinal);
        if (start <= 0) return null;
        try
        {
            return JsonSerializer.Deserialize<ChangeRecord>(line[start..], Json) is { } tail && IsComplete(tail) ? tail : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool IsComplete(ChangeRecord r) =>
        !string.IsNullOrEmpty(r.TweakId) && r.TweakName is not null &&
        r.PreviousState is not null && r.ResultingState is not null;

    private T WithCrossProcessLock<T>(Func<T> action)
    {
        using var mutex = new Mutex(initiallyOwned: false, _mutexName);
        bool acquired;
        try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
        catch (AbandonedMutexException) { acquired = true; }

        if (!acquired)
            throw new IOException("Timed out waiting for the shared PowerX change history.");

        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>
    /// Per tweak, the most recent successful change — kept only when it was an Apply that
    /// actually left the tweak in the Applied state. A later successful Revert, a failed
    /// operation, or an Apply that ended up Custom/Default therefore does not count. An Apply that
    /// found the tweak already Applied changed nothing, so it neither makes the tweak PowerX's to
    /// undo (a profile records one for every setting Windows or a policy had already set) nor
    /// takes that away after a real Apply.
    /// </summary>
    public IReadOnlyList<ChangeRecord> RevertableChanges() => RevertableChanges(ReadAll());

    internal static IReadOnlyList<ChangeRecord> RevertableChanges(IReadOnlyList<ChangeRecord> history)
    {
        var latest = new Dictionary<string, ChangeRecord>();
        foreach (var r in history)
        {
            bool alreadyOn = r.Action == ChangeAction.Apply
                             && r.PreviousState == nameof(Tweaks.TweakState.Applied)
                             && r.ResultingState == nameof(Tweaks.TweakState.Applied);
            if (r.Success && !alreadyOn) latest[r.TweakId] = r;
        }
        return latest.Values
            .Where(r => r.Success
                     && r.Action == ChangeAction.Apply
                     && r.ResultingState == nameof(Tweaks.TweakState.Applied))
            .ToList();
    }
}
