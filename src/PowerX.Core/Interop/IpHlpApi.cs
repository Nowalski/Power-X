using System.Runtime.InteropServices;

namespace PowerX.Core.Interop;

/// <summary>TCP/UDP endpoint tables with owning PID — the data behind TCPView.</summary>
internal static partial class IpHlpApi
{
    internal const int AF_INET = 2;
    internal const int AF_INET6 = 23;

    // TCP_TABLE_CLASS
    internal const int TCP_TABLE_OWNER_PID_ALL = 5;
    // UDP_TABLE_CLASS
    internal const int UDP_TABLE_OWNER_PID = 1;

    [LibraryImport("iphlpapi.dll")]
    internal static partial uint GetExtendedTcpTable(nint table, ref uint size, [MarshalAs(UnmanagedType.Bool)] bool order,
        int af, int tableClass, uint reserved);

    [LibraryImport("iphlpapi.dll")]
    internal static partial uint GetExtendedUdpTable(nint table, ref uint size, [MarshalAs(UnmanagedType.Bool)] bool order,
        int af, int tableClass, uint reserved);

    /// <summary>MIB_TCPROW, the row SetTcpEntry takes. The only state it accepts is 12, "delete".</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_TCPROW
    {
        internal uint State;
        internal uint LocalAddr;
        internal uint LocalPort;   // network byte order, like the addresses
        internal uint RemoteAddr;
        internal uint RemotePort;
    }

    internal const uint MIB_TCP_STATE_DELETE_TCB = 12;

    [LibraryImport("iphlpapi.dll")]
    internal static partial uint SetTcpEntry(in MIB_TCPROW row);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint ConvertInterfaceGuidToLuid(in Guid guid, out ulong luid);

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetIfEntry2(byte* row);

    // MIB_IF_ROW2 (netioapi.h): 1352 bytes, of which only two fields are used here. The LUID comes
    // first; the InterfaceAndOperStatusFlags bit field is at 1152, HardwareInterface its lowest bit.
    private const int IfRow2Size = 1352, IfRow2Flags = 1152;

    /// <summary>Whether the interface with this GUID is a real network card, as Windows classifies
    /// it. Null when Windows cannot say.</summary>
    internal static unsafe bool? IsHardwareInterface(string id)
    {
        try
        {
            if (!Guid.TryParse(id, out var guid) || ConvertInterfaceGuidToLuid(guid, out ulong luid) != 0) return null;
            byte* row = stackalloc byte[IfRow2Size];
            new Span<byte>(row, IfRow2Size).Clear();
            *(ulong*)row = luid;
            return GetIfEntry2(row) == 0 ? (row[IfRow2Flags] & 1) != 0 : null;
        }
        catch (Exception) { return null; }   // not Windows
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_TCPROW_OWNER_PID
    {
        internal uint State;
        internal uint LocalAddr;
        internal uint LocalPort;   // network byte order, low 16 bits
        internal uint RemoteAddr;
        internal uint RemotePort;
        internal uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_UDPROW_OWNER_PID
    {
        internal uint LocalAddr;
        internal uint LocalPort;
        internal uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_UDP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] internal byte[] LocalAddr;
        internal uint LocalScopeId;
        internal uint LocalPort;
        internal uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MIB_TCP6ROW_OWNER_PID
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] internal byte[] LocalAddr;
        internal uint LocalScopeId;
        internal uint LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] internal byte[] RemoteAddr;
        internal uint RemoteScopeId;
        internal uint RemotePort;
        internal uint State;
        internal uint OwningPid;
    }
}
