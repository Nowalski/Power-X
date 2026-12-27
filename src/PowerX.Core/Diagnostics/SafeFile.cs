using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PowerX.Core.Diagnostics;

/// <summary>
/// Elevated writes to single files in a folder the user owns (%LOCALAPPDATA%\PowerX).
/// <see cref="DataFolder"/> makes sure the folder is not a link, but a file inside it can be: any
/// program of the user can put a symbolic link (with Developer Mode on) or a hard link at
/// crash.log or at a fixed temp name, and a plain File.AppendAllText or WriteAllText from an
/// elevated PowerX would then write into whatever system file it points at. Renames (File.Move,
/// File.Replace) act on the name, not the target, so they need no such care; content writes do.
/// </summary>
public static partial class SafeFile
{
    private const uint FILE_APPEND_DATA = 0x0004;
    private const uint FILE_READ_ATTRIBUTES = 0x0080;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint DELETE = 0x00010000;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_SHARE_WRITE = 0x2;
    private const uint FILE_SHARE_DELETE = 0x4;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x1;
    private const uint CREATE_NEW = 1;
    private const uint OPEN_ALWAYS = 4;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;

    // Pack = 4: the FILETIMEs are two DWORDs in the native struct, so a long here must not be
    // aligned to 8 (that would insert padding after FileAttributes and shift every field).
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

    /// <summary>
    /// Append <paramref name="text"/> (UTF-8, no BOM) to <paramref name="path"/>, creating it if
    /// needed. Refuses, and returns false, when the name is a symbolic link or junction or the file
    /// has other hard links: the write would land on a file PowerX did not create.
    /// </summary>
    public static bool AppendAllText(string path, string text)
    {
        using var h = CreateFile(path, FILE_APPEND_DATA | FILE_READ_ATTRIBUTES | SYNCHRONIZE, FILE_SHARE_READ, 0,
            OPEN_ALWAYS, FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (h.IsInvalid || !IsPlainFile(h)) return false;
        // A positional write at the current end. The handle only has FILE_APPEND_DATA, so Windows
        // appends whatever offset is given; passing the length keeps that explicit.
        RandomAccess.Write(h, new UTF8Encoding(false).GetBytes(text), RandomAccess.GetLength(h));
        return true;
    }

    /// <summary>
    /// Write <paramref name="text"/> to a new file with a random name next to
    /// <paramref name="target"/> (CREATE_NEW, so an existing link at that name is never followed)
    /// and return its path, for the caller to swap in with File.Replace or File.Move.
    /// </summary>
    public static string WriteNewTemp(string target, string text)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(target)) ?? throw new ArgumentException("No folder.", nameof(target));
        string tmp = Path.Combine(dir, Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp");
        using (var h = CreateFile(tmp, GENERIC_WRITE | SYNCHRONIZE, 0, 0, CREATE_NEW, FILE_FLAG_OPEN_REPARSE_POINT, 0))
        {
            if (h.IsInvalid) throw CreateError(Marshal.GetLastPInvokeError(), Path.GetFullPath(target));
            try
            {
                RandomAccess.Write(h, new UTF8Encoding(false).GetBytes(text), 0);
                // On the disk before the caller swaps it in: the swap can reach the disk first,
                // and a power cut in between left an empty file in place of the old one.
                RandomAccess.FlushToDisk(h);
                return tmp;
            }
            catch (Exception)
            {
                // A full disk: the caller never learns the random name, so every failed save
                // left one more empty file here.
                h.Dispose();
                try { File.Delete(tmp); } catch (Exception) { }
                throw;
            }
        }
    }

    /// <summary>
    /// The exception for a temp file that could not be created: the same types File.WriteAllText
    /// throws, naming the file the user asked for. It was a plain IOException with the random temp
    /// name and "error 5", so an export into a protected folder no longer said to pick another.
    /// </summary>
    internal static Exception CreateError(int error, string target)
    {
        int hresult = unchecked((int)0x80070000) | (error & 0xFFFF);
        return error switch
        {
            5 => new UnauthorizedAccessException($"Access to {target} was denied."),   // ERROR_ACCESS_DENIED
            3 => new DirectoryNotFoundException($"The folder of {target} was not found."),   // ERROR_PATH_NOT_FOUND
            _ => new IOException($"{Marshal.GetPInvokeErrorMessage(error).Trim()} ({target})", hresult),
        };
    }

    /// <summary>Replace an export without writing into an existing file or following a link at
    /// the destination. On failure leave the previous file in place and discard the temporary copy.</summary>
    public static void ReplaceText(string path, string text)
    {
        string target = Path.GetFullPath(path);
        string tmp = WriteNewTemp(target, text);
        try { File.Move(tmp, target, overwrite: true); }
        catch (Exception ex)
        {
            try { File.Delete(tmp); } catch (Exception) { }
            // MoveFileEx can return access denied when a spreadsheet is open. Check for a
            // sharing violation on the destination itself without modifying or following it.
            if (ex is UnauthorizedAccessException)
            {
                using var probe = CreateFile(target, DELETE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    0, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, 0);
                if (probe.IsInvalid && Marshal.GetLastPInvokeError() == 32) // ERROR_SHARING_VIOLATION
                    throw new IOException("The destination file is in use.", unchecked((int)0x80070020));
            }
            throw;
        }
    }

    private static bool IsPlainFile(SafeFileHandle h) =>
        GetFileInformationByHandle(h, out var info) &&
        (info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0 &&
        info.NumberOfLinks <= 1;
}
