using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using PowerX.Core.Processes;

namespace PowerX.Core.Diagnostics;

public sealed record DownloadResult(bool Ok, string? Path, string? Error);

/// <summary>
/// Downloads the update MSI named in <c>version.json</c>, verifies its size and SHA-256 against
/// the manifest, and launches it. It will only fetch from the project's own GitHub Releases over
/// HTTPS, into an admin-only folder, and refuses to run anything whose hash or length does not
/// match — so this is not "download and run a mystery binary", it is the project's own
/// hash-pinned release.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>
    /// %ProgramData%\PowerX\update, writable by SYSTEM and Administrators only. It used to live
    /// in %LOCALAPPDATA%, where any program of the user could swap the folder for a junction and
    /// steer PowerX's elevated deletes and writes, or replace the MSI between the hash check and
    /// msiexec opening it. Null when the folder is a link or cannot be secured.
    /// </summary>
    private static string? SecureCacheDir() => DataFolder.MachineFolder("update");

    /// <summary>Only names this class writes are ever deleted from the cache folder.</summary>
    internal static bool IsCacheFileName(string name) =>
        (name.StartsWith("PowerX-Setup-", StringComparison.OrdinalIgnoreCase) &&
         name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) ||
        name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase);

    public static async Task<DownloadResult> DownloadVerifiedAsync(
        UpdateCheckResult update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!update.HasVerifiedInstaller || update.InstallerUrl is null || update.InstallerSha256 is null)
            return new DownloadResult(false, null, "This update has no hash-pinned installer to download.");

        try
        {
            string? cacheDir = SecureCacheDir();
            if (cacheDir is null || SafeFolder.Check(cacheDir, out string? cacheFinal) is not null)
                return new DownloadResult(false, null,
                    $"The update folder {Path.Combine(DataFolder.MachineRoot, "update")} is a link or could not be secured, so nothing was downloaded.");
            string root = CleanupScanner.WithTrailingSeparator(cacheFinal!);
            string dest = Path.Combine(cacheDir, $"PowerX-Setup-{update.Latest}.msi");
            string tmp = dest + ".partial";

            // Clear out earlier downloads, this version's included, through handles that delete
            // a link as a link. A previous copy is not reused: it is cheaper to fetch it again
            // than to prove nobody had a write handle on it in the meantime.
            foreach (var stale in Directory.EnumerateFiles(cacheDir))
                if (IsCacheFileName(Path.GetFileName(stale)))
                    CleanupScanner.TryDeleteContained(stale, isDirectory: false, root, out _);

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PowerX-Updater");

            using var resp = await http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            // A manifest can name an asset that was never uploaded (or was taken down): say so
            // plainly rather than surfacing HttpClient's generic status-code message.
            if (!resp.IsSuccessStatusCode)
                return new DownloadResult(false, null,
                    $"The installer could not be downloaded (HTTP {(int)resp.StatusCode}). Get it from the releases page instead.");

            long total = resp.Content.Headers.ContentLength ?? update.InstallerBytes;
            if (total > 0 && total != update.InstallerBytes)
                return new DownloadResult(false, null, $"The download is {total} bytes but the manifest expects {update.InstallerBytes}. Aborting.");

            // CreateNew: the stale copy was deleted above, so anything already at this name was
            // put there since, and is not ours to write into.
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!await CopyUpToAsync(src, fs, update.InstallerBytes, progress, StallTimeout, ct))
                {
                    await fs.DisposeAsync();
                    CleanupScanner.TryDeleteContained(tmp, isDirectory: false, root, out _);
                    return new DownloadResult(false, null, $"The download is larger than the {update.InstallerBytes} bytes the manifest expects. Aborting.");
                }
            }

            if (new FileInfo(tmp).Length != update.InstallerBytes)
            {
                CleanupScanner.TryDeleteContained(tmp, isDirectory: false, root, out _);
                return new DownloadResult(false, null, "The downloaded file's size does not match the manifest.");
            }
            if (!await HashMatchesAsync(tmp, update.InstallerSha256, ct))
            {
                CleanupScanner.TryDeleteContained(tmp, isDirectory: false, root, out _);
                return new DownloadResult(false, null, "The downloaded file's SHA-256 does not match the manifest. It was NOT run.");
            }

            File.Move(tmp, dest);
            progress?.Report(1);
            return new DownloadResult(true, dest, null);
        }
        catch (OperationCanceledException)
        {
            return new DownloadResult(false, null, ct.IsCancellationRequested
                ? "The download was cancelled."
                : "The download server did not answer in time. Check the connection and try again.");
        }
        catch (Exception ex)
        {
            return new DownloadResult(false, null, ex.Message);
        }
    }

    /// <summary>How long a download may go without a single byte arriving before it counts as lost.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Copy <paramref name="src"/> to <paramref name="dst"/>. False as soon as more than
    /// <paramref name="limit"/> bytes arrive: the manifest's size holds even when the server sent no
    /// Content-Length, so a bad mirror or proxy cannot stream an endless file onto the disk.
    /// <para>
    /// Each read has its own time limit, <paramref name="stall"/>. HttpClient's timeout ends with
    /// the response headers, so a connection that died part way (Wi-Fi gone, the PC slept) left
    /// this waiting for ever, with the update bar stuck and its buttons disabled.
    /// </para>
    /// </summary>
    /// <exception cref="TimeoutException">Nothing arrived for <paramref name="stall"/>.</exception>
    internal static async Task<bool> CopyUpToAsync(Stream src, Stream dst, long limit, IProgress<double>? progress, TimeSpan stall, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long read = 0;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            int n;
            idle.CancelAfter(stall);
            try { n = await src.ReadAsync(buffer, idle.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"The download stopped: nothing arrived for {stall.TotalSeconds:0} seconds. Check the connection and try again.");
            }
            idle.CancelAfter(Timeout.InfiniteTimeSpan);   // writing to disk is not the network's time
            if (n == 0) return true;
            if (read + n > limit) return false;
            await dst.WriteAsync(buffer.AsMemory(0, n), ct);
            read += n;
            if (limit > 0) progress?.Report(Math.Clamp((double)read / limit, 0, 1));
        }
    }

    /// <summary>Whether msiexec ending at once with this code means the update is on its way: done,
    /// or done with a restart to follow.</summary>
    internal static bool InstallerAccepted(int exitCode) => exitCode is 0 or 1641 or 3010;

    /// <summary>
    /// Launch the verified MSI. It carries the same UpgradeCode, so Windows Installer does an
    /// in-place major upgrade (and prompts for elevation itself). The caller should close PowerX
    /// right after — the running exe would otherwise block the file replace.
    ///
    /// The file's SHA-256 is checked again here, immediately before it runs. The download folder
    /// is admin-only now, so this is a second line of defence rather than the only one. The file
    /// stays locked against writes from that check for as long as PowerX runs (see below).
    /// </summary>
    public static ActionResult Launch(string msiPath, string expectedSha256)
    {
        if (!File.Exists(msiPath)) return ActionResult.Fail("The installer file is missing.");

        // Hold the file open for the whole check-and-launch, sharing it for reading only. While
        // this handle is open nothing can write, rename or delete the MSI, so the bytes that were
        // hashed are the bytes Windows Installer opens.
        FileStream locked;
        try
        {
            locked = new FileStream(msiPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex)
        {
            return ActionResult.Fail("Could not open the installer to verify it: " + ex.Message);
        }

        try
        {
            string actual = Convert.ToHexString(SHA256.HashData(locked));
            if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                locked.Dispose();
                return ActionResult.Fail("The installer on disk no longer matches the verified hash. It was NOT run.");
            }
        }
        catch (Exception ex)
        {
            locked.Dispose();
            return ActionResult.Fail("Could not re-verify the installer: " + ex.Message);
        }

        try
        {
            // By full path: started by bare name, Windows would look in PowerX's own folder and
            // the current directory before System32.
            string msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            using var msi = Process.Start(new ProcessStartInfo(msiexec, $"/i \"{msiPath}\"") { UseShellExecute = true });
            if (msi?.WaitForExit(4000) == true && !InstallerAccepted(msi.ExitCode))
            {
                // Another installation in progress, a policy that forbids it, cancelled at once:
                // nothing will be installed, so do not report success (the caller closes PowerX).
                int code = msi.ExitCode;
                locked.Dispose();
                return ActionResult.Fail(code switch
                {
                    1602 => "The installation was cancelled.",
                    1618 => "Another installation is already in progress. Finish it, then try again.",
                    1625 => "This installation is forbidden by system policy.",
                    _ => $"Windows Installer ended without installing the update (code {code}).",
                });
            }

            // Keep the read-only lock instead of releasing it here. Waiting for msiexec to exit is
            // not possible: the upgrade has to replace PowerX's own files, so it waits for PowerX
            // to close, and the caller exits PowerX right after this returns. Holding the handle
            // until then (Windows closes it when the process ends) keeps the MSI unwritable for
            // as long as PowerX can vouch for it, which covers the whole time msiexec is reading
            // it from this folder while PowerX is still running.
            HeldInstaller?.Dispose();
            HeldInstaller = locked;
            return ActionResult.Ok;
        }
        catch (Exception ex)
        {
            locked.Dispose();
            return ActionResult.Fail(ex.Message);
        }
    }

    /// <summary>The launched MSI, held open read-only until PowerX exits (see <see cref="Launch"/>).</summary>
    private static FileStream? HeldInstaller;

    private static async Task<bool> HashMatchesAsync(string path, string expectedHex, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).Equals(expectedHex, StringComparison.OrdinalIgnoreCase);
    }

}
