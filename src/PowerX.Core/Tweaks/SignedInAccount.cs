using System.Runtime.InteropServices;
using System.Security.Principal;

namespace PowerX.Core.Tweaks;

/// <summary>
/// Who is signed in, against the account PowerX runs as. A standard user who starts PowerX gives
/// an administrator's password at the UAC prompt, and PowerX then runs as that administrator:
/// every HKCU tweak reads and writes the administrator's settings, succeeds, and changes nothing
/// the signed-in person can see.
/// </summary>
public static partial class SignedInAccount
{
    /// <summary>The two account names, when the signed-in one is not the one PowerX runs as.
    /// Null when they are the same or it cannot be told.</summary>
    public static (string SignedIn, string RunningAs)? Mismatch()
    {
        try
        {
            string? user = Query(5 /* WTSUserName */), domain = Query(7 /* WTSDomainName */);
            if (string.IsNullOrEmpty(user)) return null;
            var account = string.IsNullOrEmpty(domain) ? new NTAccount(user) : new NTAccount(domain, user);
            var signedIn = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
            using var me = WindowsIdentity.GetCurrent();
            if (me.User is null || signedIn.Equals(me.User)) return null;
            string runningAs = me.Name[(me.Name.LastIndexOf('\\') + 1)..];
            return (user, runningAs);
        }
        catch (Exception) { return null; }   // unknown is not a mismatch
    }

    private static string? Query(int infoClass)
    {
        // -1: the session this process is in, on this machine.
        if (!WTSQuerySessionInformation(0, -1, infoClass, out nint buffer, out _)) return null;
        try { return Marshal.PtrToStringUni(buffer); }
        finally { WTSFreeMemory(buffer); }
    }

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformation(nint server, int sessionId, int infoClass, out nint buffer, out uint bytes);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint memory);
}
