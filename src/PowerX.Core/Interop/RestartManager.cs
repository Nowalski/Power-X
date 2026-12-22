using System.Runtime.InteropServices;

namespace PowerX.Core.Interop;

/// <summary>
/// Windows' Restart Manager, which installers use to find who holds a file. Only its question is
/// used here. RmShutdown and RmRestart, which close those programs, are left out on purpose.
/// </summary>
internal static unsafe partial class RestartManager
{
    internal const int SessionKeyChars = 32 + 1;   // CCH_RM_SESSION_KEY and its terminator
    internal const int ErrorMoreData = 234;

    internal const int RmService = 3;
    internal const int RmCritical = 1000;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct RM_PROCESS_INFO
    {
        internal uint ProcessId;
        internal uint StartLow, StartHigh;           // FILETIME
        internal fixed char AppName[256];            // CCH_RM_MAX_APP_NAME + 1
        internal fixed char ServiceShortName[64];    // CCH_RM_MAX_SVC_NAME + 1
        internal int ApplicationType;
        internal uint AppStatus;
        internal uint SessionId;
        internal int Restartable;
    }

    [LibraryImport("rstrtmgr.dll")]
    internal static partial int RmStartSession(out uint session, uint flags, char* key);

    [LibraryImport("rstrtmgr.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int RmRegisterResources(uint session, uint fileCount, string[] files,
        uint applicationCount, nint applications, uint serviceCount, nint services);

    [LibraryImport("rstrtmgr.dll")]
    internal static partial int RmGetList(uint session, out uint needed, ref uint count, RM_PROCESS_INFO* list, out uint rebootReasons);

    [LibraryImport("rstrtmgr.dll")]
    internal static partial int RmEndSession(uint session);
}
