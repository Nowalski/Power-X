using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerX.Core.Processes;

/// <summary>The Authenticode verdict on a file and who signed it.</summary>
public sealed record SignatureInfo(SignatureStatus Status, string? Signer = null)
{
    public static readonly SignatureInfo Unknown = new(SignatureStatus.Unknown);

    /// <summary>One line for the UI: "Signed by Microsoft Windows", "Not signed", ...</summary>
    public string Describe() => Status switch
    {
        SignatureStatus.MicrosoftSigned or SignatureStatus.Signed or SignatureStatus.TrustedPublisher
            => Signer is { Length: > 0 } s ? $"Signed by {s}" : "Signed",
        SignatureStatus.Unsigned => "Not signed",
        SignatureStatus.Invalid => "Signature not valid",
        SignatureStatus.VerificationUnavailable => "Signature could not be checked",
        _ => "Signature unknown",
    };
}

/// <summary>
/// Checks a file's Authenticode signature with WinVerifyTrust, both an embedded signature and,
/// for the many Windows files that carry none, a signature in a system catalog. Offline only:
/// no revocation check and no network retrieval, so it costs a hash of the file and nothing
/// more. Results are cached per path and last-write time. Call it off the UI thread.
/// </summary>
public static partial class FileSignature
{
    private static readonly ConcurrentDictionary<string, (DateTime Written, SignatureInfo Info)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static SignatureInfo Check(string? path)
    {
        if (string.IsNullOrEmpty(path)) return SignatureInfo.Unknown;
        DateTime written;
        try
        {
            if (!File.Exists(path)) return SignatureInfo.Unknown;
            written = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception)
        {
            return SignatureInfo.Unknown;
        }
        if (Cache.TryGetValue(path, out var hit) && hit.Written == written) return hit.Info;

        SignatureInfo info;
        try { info = Verify(path); }
        catch (Exception) { info = new SignatureInfo(SignatureStatus.VerificationUnavailable); }
        // "Could not be checked" is about this moment (the file was locked), not about the file.
        if (info.Status != SignatureStatus.VerificationUnavailable) Cache[path] = (written, info);
        return info;
    }

    // ---- verdicts ---------------------------------------------------------

    internal const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
    internal const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
    internal const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);
    internal const int TRUST_E_SUBJECT_NOT_TRUSTED = unchecked((int)0x800B0004);
    internal const int TRUST_E_BAD_DIGEST = unchecked((int)0x80096010);
    internal const int CERT_E_UNTRUSTEDROOT = unchecked((int)0x800B0109);

    /// <summary>"No signature at all" as opposed to "a signature that does not hold up".</summary>
    internal static bool IsNoSignature(int hr) =>
        hr is TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN;

    internal const int CRYPT_E_FILE_ERROR = unchecked((int)0x80092003);

    /// <summary>The file could not be read (locked by another program, access denied, empty), which
    /// says nothing about its signature: CRYPT_E_FILE_ERROR or a plain Win32 error (0x8007....).</summary>
    internal static bool IsUnreadable(int hr) =>
        hr == CRYPT_E_FILE_ERROR || (hr & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000);

    /// <summary>The status for a WinVerifyTrust result and the leaf certificate's name.</summary>
    internal static SignatureInfo Classify(int hr, string? signer)
    {
        if (hr == 0)
        {
            bool microsoft = signer is not null && signer.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase);
            return new SignatureInfo(microsoft ? SignatureStatus.MicrosoftSigned : SignatureStatus.Signed, signer);
        }
        if (IsNoSignature(hr)) return new SignatureInfo(SignatureStatus.Unsigned);
        if (IsUnreadable(hr)) return new SignatureInfo(SignatureStatus.VerificationUnavailable);
        return new SignatureInfo(SignatureStatus.Invalid, signer);
    }

    private static SignatureInfo Verify(string path)
    {
        var (hr, signer) = VerifyEmbedded(path);
        if (!IsNoSignature(hr)) return Classify(hr, signer);
        var catalog = VerifyCatalog(path);
        return catalog is { } c ? Classify(c.Hr, c.Signer) : Classify(hr, null);
    }

    // ---- WinVerifyTrust -----------------------------------------------------

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WTD_UI_NONE = 2;
    private const uint WTD_REVOKE_NONE = 0;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_CHOICE_CATALOG = 2;
    private const uint WTD_STATEACTION_VERIFY = 1;
    private const uint WTD_STATEACTION_CLOSE = 2;
    private const uint WTD_REVOCATION_CHECK_NONE = 0x10;
    private const uint WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public nint pcwszFilePath;
        public nint hFile;
        public nint pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_CATALOG_INFO
    {
        public uint cbStruct;
        public uint dwCatalogVersion;
        public nint pcwszCatalogFilePath;
        public nint pcwszMemberTag;
        public nint pcwszMemberFilePath;
        public nint hMemberFile;
        public nint pbCalculatedFileHash;
        public uint cbCalculatedFileHash;
        public nint pcCatalogContext;
        public nint hCatAdmin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public nint pPolicyCallbackData;
        public nint pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public nint pUnion;
        public uint dwStateAction;
        public nint hWVTStateData;
        public nint pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public nint pSignatureSettings;
    }

    private static unsafe (int Hr, string? Signer) VerifyEmbedded(string path)
    {
        fixed (char* p = path)
        {
            var file = new WINTRUST_FILE_INFO { cbStruct = (uint)sizeof(WINTRUST_FILE_INFO), pcwszFilePath = (nint)p };
            return Run(WTD_CHOICE_FILE, (nint)(&file));
        }
    }

    private static unsafe (int Hr, string? Signer)? VerifyCatalog(string path)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        foreach (string algorithm in new[] { "SHA256", "SHA1" })
        {
            if (!CryptCATAdminAcquireContext2(out nint admin, 0, algorithm, 0, 0)) continue;
            nint catInfo = 0;
            try
            {
                uint size = 0;
                CryptCATAdminCalcHashFromFileHandle2(admin, file.DangerousGetHandle(), ref size, null, 0);
                if (size == 0 || size > 256) continue;
                var hash = new byte[size];
                fixed (byte* h = hash)
                {
                    if (!CryptCATAdminCalcHashFromFileHandle2(admin, file.DangerousGetHandle(), ref size, h, 0)) continue;
                    nint prev = 0;
                    catInfo = CryptCATAdminEnumCatalogFromHash(admin, h, size, 0, ref prev);
                    if (catInfo == 0) continue;

                    var ci = new CATALOG_INFO { cbStruct = (uint)sizeof(CATALOG_INFO) };
                    if (!CryptCATCatalogInfoFromContext(catInfo, ref ci, 0)) continue;

                    string tag = Convert.ToHexString(hash);
                    string catalogPath = new(ci.wszCatalogFile);
                    fixed (char* cp = catalogPath)
                    fixed (char* tp = tag)
                    fixed (char* mp = path)
                    {
                        var cat = new WINTRUST_CATALOG_INFO
                        {
                            cbStruct = (uint)sizeof(WINTRUST_CATALOG_INFO),
                            pcwszCatalogFilePath = (nint)cp,
                            pcwszMemberTag = (nint)tp,
                            pcwszMemberFilePath = (nint)mp,
                            hMemberFile = file.DangerousGetHandle(),
                            pbCalculatedFileHash = (nint)h,
                            cbCalculatedFileHash = size,
                            hCatAdmin = admin,
                        };
                        return Run(WTD_CHOICE_CATALOG, (nint)(&cat));
                    }
                }
            }
            finally
            {
                if (catInfo != 0) CryptCATAdminReleaseCatalogContext(admin, catInfo, 0);
                CryptCATAdminReleaseContext(admin, 0);
            }
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct CATALOG_INFO
    {
        public uint cbStruct;
        public fixed char wszCatalogFile[260];
    }

    /// <summary>One WinVerifyTrust pass, reading the signer's name from its state before closing it.</summary>
    private static unsafe (int Hr, string? Signer) Run(uint unionChoice, nint union)
    {
        var data = new WINTRUST_DATA
        {
            cbStruct = (uint)sizeof(WINTRUST_DATA),
            dwUIChoice = WTD_UI_NONE,
            fdwRevocationChecks = WTD_REVOKE_NONE,
            dwUnionChoice = unionChoice,
            pUnion = union,
            dwStateAction = WTD_STATEACTION_VERIFY,
            dwProvFlags = WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL,
        };
        Guid action = GenericVerifyV2;
        int hr = WinVerifyTrust(-1, ref action, (nint)(&data));
        string? signer = null;
        try
        {
            if (data.hWVTStateData != 0) signer = SignerName(data.hWVTStateData);
        }
        catch (Exception)
        {
            // The verdict stands without a name.
        }
        finally
        {
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(-1, ref action, (nint)(&data));
        }
        return (hr, signer);
    }

    private const uint CERT_NAME_SIMPLE_DISPLAY_TYPE = 4;

    private static unsafe string? SignerName(nint state)
    {
        nint prov = WTHelperProvDataFromStateData(state);
        if (prov == 0) return null;
        nint sgnr = WTHelperGetProvSignerFromChain(prov, 0, 0, 0);
        if (sgnr == 0) return null;
        nint cert = WTHelperGetProvCertFromChain(sgnr, 0);
        if (cert == 0) return null;
        // CRYPT_PROVIDER_CERT { DWORD cbStruct; PCCERT_CONTEXT pCert; ... }: pCert sits after the padded DWORD.
        nint context = Marshal.ReadIntPtr(cert, nint.Size);
        if (context == 0) return null;
        char* buf = stackalloc char[256];
        uint len = CertGetNameStringW(context, CERT_NAME_SIMPLE_DISPLAY_TYPE, 0, 0, buf, 256);
        if (len <= 1) return null;
        string name = new string(buf, 0, (int)len - 1).Trim();
        return name.Length == 0 ? null : name;
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(nint hwnd, ref Guid action, nint data);

    [LibraryImport("wintrust.dll")]
    private static partial nint WTHelperProvDataFromStateData(nint state);

    [LibraryImport("wintrust.dll")]
    private static partial nint WTHelperGetProvSignerFromChain(nint provData, uint signerIndex, int counterSigner, uint counterSignerIndex);

    [LibraryImport("wintrust.dll")]
    private static partial nint WTHelperGetProvCertFromChain(nint signer, uint certIndex);

    [LibraryImport("crypt32.dll")]
    private static unsafe partial uint CertGetNameStringW(nint certContext, uint type, uint flags, nint typePara, char* name, uint size);

    [LibraryImport("wintrust.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATAdminAcquireContext2(out nint catAdmin, nint subsystem, string hashAlgorithm, nint strongHashPolicy, uint flags);

    [LibraryImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CryptCATAdminCalcHashFromFileHandle2(nint catAdmin, nint file, ref uint hashSize, byte* hash, uint flags);

    [LibraryImport("wintrust.dll", SetLastError = true)]
    private static unsafe partial nint CryptCATAdminEnumCatalogFromHash(nint catAdmin, byte* hash, uint hashSize, uint flags, ref nint prevCatInfo);

    [LibraryImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATCatalogInfoFromContext(nint catInfo, ref CATALOG_INFO info, uint flags);

    [LibraryImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATAdminReleaseCatalogContext(nint catAdmin, nint catInfo, uint flags);

    [LibraryImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATAdminReleaseContext(nint catAdmin, uint flags);
}
