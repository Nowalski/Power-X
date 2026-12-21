using System.Runtime.InteropServices;

// Every native library this assembly calls is part of Windows. Load them from System32 only: the
// default search tries the application folder first (and later the PATH and current directory), and
// PowerX runs elevated, so a same-named DLL found there would run as administrator.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PowerX.Core.Interop;

internal static partial class Kernel32
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORYSTATUSEX
    {
        internal uint dwLength;
        internal uint dwMemoryLoad;
        internal ulong ullTotalPhys;
        internal ulong ullAvailPhys;
        internal ulong ullTotalPageFile;
        internal ulong ullAvailPageFile;
        internal ulong ullTotalVirtual;
        internal ulong ullAvailVirtual;
        internal ulong ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PERFORMANCE_INFORMATION
    {
        internal uint cb;
        internal nuint CommitTotal;
        internal nuint CommitLimit;
        internal nuint CommitPeak;
        internal nuint PhysicalTotal;
        internal nuint PhysicalAvailable;
        internal nuint SystemCache;
        internal nuint KernelTotal;
        internal nuint KernelPaged;
        internal nuint KernelNonpaged;
        internal nuint PageSize;
        internal uint HandleCount;
        internal uint ProcessCount;
        internal uint ThreadCount;
    }

    [LibraryImport("psapi.dll", EntryPoint = "GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetPerformanceInfo(ref PERFORMANCE_INFORMATION pi, uint cb);

    internal const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool QueryFullProcessImageNameW(nint process, uint flags, Span<char> exeName, ref uint size);

    [LibraryImport("kernel32.dll")]
    internal static partial int GetActiveProcessorCount(ushort groupNumber);

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetActiveProcessorGroupCount();

    /// <summary>Active logical processors of each processor group. One entry on almost every PC;
    /// Windows splits a machine with more than 64 into several.</summary>
    internal static int[] ProcessorGroupSizes()
    {
        try
        {
            var sizes = new int[GetActiveProcessorGroupCount()];
            for (int i = 0; i < sizes.Length; i++) sizes[i] = GetActiveProcessorCount((ushort)i);
            if (sizes.Length > 0 && sizes.All(n => n > 0)) return sizes;
        }
        catch (Exception) { /* not Windows */ }
        return [SystemLogicalProcessorCount()];
    }

    internal const ushort ALL_PROCESSOR_GROUPS = 0xffff;

    /// <summary>
    /// Logical processors in the whole machine, across every processor group. Not
    /// <see cref="Environment.ProcessorCount"/>: that counts only the processors this process may
    /// run on (its affinity mask and any job-object CPU limit), so system-wide CPU figures divided
    /// by it came out too high, and the per-processor query asked for too few entries and failed.
    /// </summary>
    internal static int SystemLogicalProcessorCount()
    {
        try
        {
            int n = GetActiveProcessorCount(ALL_PROCESSOR_GROUPS);
            if (n > 0) return n;
        }
        catch (Exception) { /* not Windows */ }
        return Environment.ProcessorCount;
    }
}
