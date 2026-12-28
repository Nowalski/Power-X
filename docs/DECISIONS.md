# Decision log

Running record of significant choices. Newest first. Each entry: context → decision → why → status.

---

## D-059 - Optional Blood animation on the homepage
**Date** 2026-12-28

The homepage experiment uses Blood 0.0.26 to calculate motion in a small WebAssembly
module. The site keeps its HTML, demo, release lookup and download links independent of
that module. The compiler is pre-alpha, so the module has no browser imports and handles
only animation. Its source, tests and compiled output travel together. GitHub Pages can
still serve the folder directly. Rebuild steps are in `site/README.md`.

Checked the module and its tests locally. Browser checks covered desktop and phone
layouts, keyboard navigation, reduced motion, a blocked module request and the download
fallbacks. Physical touch devices and a live Pages deployment were not tested.

## D-058 - Review of 0.1.38
**Date** 2026-12-27

In the first round, four reviewers read the changes of 0.1.38 and the code around them. The choices worth knowing:
- **A setting that already has the requested value is not a mismatch.** `TweakEngine.Execute` with an expected state writes nothing and records success without a change, so Undo is not offered for it. Any other difference is still refused, as in D-057.
- **Startup and Scheduled tasks change entries off the UI thread.** One change per entry at a time. A click made meanwhile is ignored, and a row that is rebuilt meanwhile shows the position asked for.
- **Delete and Enter on Processes act on the highlighted process.** Only keyboard focus on another row or a heading stops them. The question names the process.
- **CLI profiles skip tweaks the Windows build does not have** and name them, as the app does. Any other failed preview still stops the profile.
- **An error from deprovisioning an app counts only if Windows still lists the app for new accounts**, or that list cannot be read.


A second round the same day looked at less-read code and at screens without demo data:
- **The firewall reset saves the rules first** to `%ProgramData%\PowerX\firewall` and stops if that fails. Rules too damaged to export therefore cannot be reset from PowerX.
- **Creating a restore point turns System Protection on** for the Windows drive when it is off. The page and the health check already said so.
- **A GPU without one engine counter is unavailable**, not idle.
- **Snapshots taken with and without administrator rights do not compare scheduled tasks**, because Windows leaves some out without an error.
- **A bare `MsiExec /I{product}` uninstall command becomes `/X{product}`**. Any longer command runs as written.
- **A button that disables itself keeps the keyboard focus** (`AllowFocusWhenDisabled`), so a second Enter does not reach its neighbour.
- **The release workflow can finish a run whose version.json push failed**, only for the same commit and the same files.

**Not verified** Windows 10, real app removal, a restore point on a PC with System Protection off, deleting a real online-only file, an adapter being unplugged, and an event log that breaks off.

---

## D-057 - Pre-release review for 0.1.38
**Date** 2026-12-26

- **Startup and navigation** open the selected page directly. Startup reads the PowerX task folder once per scan. An unreadable folder blocks changes to Run entries until a rescan, since enabling a delayed program could launch it twice. Undo still checks the live task.
- **Pinned commands and search** keep the action the button showed. The tweak engine checks that the original state still matches before writing. Custom and unreadable settings stay out of these shortcuts. Setup import checks only requested tweaks, lists all pending changes and treats Cancel at either confirmation as cancelling the entire import.
- **Change history** uses a single log read to match Undo to the actual change, even when the clock moved backwards. Single switches and Undo also check the displayed state before writing. Demo history and tweak switches use the same sample changes so screenshots do not show the user's log.
- **Services and Debloat** refuse changes when the information needed for a safe decision is missing. A service restart checks indirect dependents and restores them in dependency order. Packages with unknown protection stay installed.
- **Processes** uses start times to reject reused parent IDs. A missing sample can recover in the inspector when the original start time is known. Single-process groups no longer need a search for their main process.
- **Storage and Cleanup** compare files at the scanned size, bound the reads, reuse buffers and limit progress updates. A duplicate result still describes files at scan time. Cleanup checks Stop again after measuring the Recycle Bin.

Tests use isolated data and simulated failures. Demo windows do not verify real service restarts, scheduled task changes, package removal, emptying the Recycle Bin or behavior across physical GPUs.

---

## D-056 - Review after 0.1.37, safer actions and clearer readings
**Date** 2026-12-26

- **Startup** identifies a delay by the full Run value name, registry view and, for a per-user entry, the account. New tasks never overwrite another task. Older tasks stay in place until undo, which checks the original name in the task description. Removing a broken entry checks the command again and requires a backup.
- **Processes** refuses changes when a start time cannot be verified. Ending a tree requires an identifiable snapshot of the whole tree before the first action.
- **Services, Scheduled tasks and monitoring** keep missing readings distinct from stopped, success and zero. The one-hour chart includes each disk. Network cards keep their order as traffic changes. Firewall labels are resolved only from numeric references to Windows' own FirewallAPI.dll.
- **Debloat** runs one removal batch across page changes. Removing for current accounts and preventing installation for new accounts can have different outcomes. Report both. Setup import lists each matching app once and leaves removal to Debloat.
- **Exports** use a fresh file beside the destination, then rename it into place. A hard link at the selected name must never redirect an elevated write. Demo settings stay in memory and actions such as applying tweaks, running repairs and emptying the Recycle Bin are blocked in the demo.
- **Layout** uses the same content width after accounting for the scrollbar gutter. Tools pairs cards where both fit. Interactive map blocks are buttons with a single tab entry into the map. Process map updates pause for keyboard focus as well as the pointer.

**Limits** Demo data and isolated tests do not exercise real service restarts, package removal, scheduled task registration, long-path shortcuts on disk, hot-plugging hardware, or a real sleep and wake cycle.

---

## D-055 - Tenth review: one page width, own status colours in the dark theme, and rates that start over after sleep
**Date** 2026-12-23
**Decision** Seven reviewers (two for the elevated and live-data code, five for the pages) went through the app after 0.1.36. The choices worth knowing:
- **Rates start over after sleep** (`SamplingGap`). The first sample after waking averaged the whole night and stayed as the session's minimum. Per-process rates also use a clock that only moves forward.
- **"Show the peak" means the chart's own highest point**, not the moment whose programs add up to the most, and the chart marks the moment that is listed.
- **Unread is not "none"**, in more places: crash sources, reliability, sleep and wake, restore points, scheduled tasks, snapshots, and driver signatures (Windows giving no answer is not "unsigned"). In the CLI an unread list is an error with exit code 1, and `drivers --json` gives `signed: null` for no answer.
- **One blue screen is one crash.** Windows logs it twice; the two entries are merged.
- **The dark theme has its own status colours** (`Design.DarkStatusColor`). Windows' set is a pure yellow on a brown close to the card's grey. The light theme's colours are Windows' own.
- **One page width** (`PageLayout.ContentWidth`). It was 1000, 1120 or 1500 by page. Settings stays a narrow form.
- **Folders open in Explorer itself**, with the user's normal rights where possible. The shell would run whatever the user's own registry names for folders, as administrator.
- **Demo mode touches nothing**: Services, Programs, Debloat and Tools now have sample data, and their buttons refuse.
**Not verified on real hardware**: the first sample after a real sleep, chkdsk and Windows Update repair, more than one graphics card, hot-swapped disks.
**Status** Done. Tests in the `Sweep10...Tests` files.

---

## D-054 - Ideas from a look at Argus: one colour per resource, what was busy then, who has this file open
**Date** 2026-12-22
**Decision** We studied Argus, another open-source task manager, for features and design. It is AGPL-3.0 and PowerX is MIT, so nothing was copied: no code, text, icons or images. Everything here is written from Microsoft's documentation. The choices worth knowing:
- **No AI features.** They are a large part of Argus and not what PowerX is for.
- **One colour per resource** (`Design.ResourceColor`) in every chart, gauge, tile and column. A gauge only turns amber at 75 percent and red at 90; amber at 40 made ordinary work look like a fault.
- **"What was busy then?"** `ActivityHistory` keeps the top programs of each ten seconds for the last hour, in memory only. Nothing is written to disk.
- **Disk page** from Windows' `PhysicalDisk` performance counters, opened by their English names, so it works in every display language. (This entry first said `IOCTL_DISK_PERFORMANCE`, which is not what was built.) Rates per disk; Windows does not report per-process disk use without a trace, so the Processes column is named I/O and says that it includes network and devices.
- **GPU per process is the busiest engine**, as in Task Manager, not a sum over engines.
- **"Not responding"** is Windows' own answer (`IsHungAppWindow`), and the window Windows shows in place of a stuck one is traced back to its program.
- **The process map uses private memory.** Working sets count shared pages once per process, so as areas they would add up to more than there is.
- **"What is using this file?"** asks the Restart Manager. Its limits are stated in the app: it does not know about drivers or about a program that only has the folder open. It refuses network paths, because PowerX is elevated and opening one signs in to the server it names. A service is not ended from there, since other services can share its process.
- **Closing a connection** is offered only where Windows can do it: open IPv4 TCP. The owner is checked again first.
**Left out**: replacing Task Manager system-wide, a tray monitor, history on disk, automatic rules per program.
**Not verified on real hardware**: disk rates on RAID, Storage Spaces and USB disks, GPU use per process with more than one graphics card.
**Status** Done. Tests in `LiveInsightTests`.

---

## D-053 - Nine-part review: restore only what PowerX changed, unread is not empty, charts show only samples
**Date** 2026-12-22
**Decision** Nine parallel reviews after 0.1.34, one per area. The choices worth knowing:
- **Restore uses the change history** (`TweakEngine.RestoreTargets`) in the app too, not every tweak that reads as applied. An Apply that found the value already set does not make it PowerX's to undo.
- **Cleanup scope is narrower.** `inet-cache` is only `INetCache\IE` and `Low\IE`, because `Content.Outlook` can hold the only copy of an edited attachment. `SoftwareDistribution\DataStore\Logs` is out: they are database transaction logs. Driver installer leftovers have the 24-hour age rule of the temp folders. New target `wu-reset-backups` matches exact names only.
- **A failed read is a `ProviderResult` without a value** for firewall rules, drivers and threat history, and `HealthReport.NotChecked` names the checks that did not run.
- **The boot-time disk check goes through `Win32_Volume.Chkdsk`.** Answering chkdsk's prompt needs the yes letter of the display language.
- **Links with UAC off.** Without split tokens (`TokenElevationTypeDefault` while elevated) nothing of the user's runs unelevated, so `ShellLauncher` may then use an elevated parent, of the same user only. With UAC on, nothing changed.
- **Network totals count hardware interfaces only** (`MIB_IF_ROW2.HardwareInterface`), or whatever is up when none is.
- **Charts are not seeded.** `MetricRing` keeps the time of each sample, so the pointer readout is right across sleep and slower background sampling. The axis still counts samples, not time.
- **Back and Forward** (`PageTrail`) took the place of the second logo in the sidebar; the title bar keeps logo and name.
**Not verified on real hardware**: VPN and Hyper-V totals, an unplugged eGPU, displays with different scales, UAC off, non-English Windows. Demo mode still reads the real services, programs and packages.
**Status** Done. Tests in `Sweep9*Tests`.

---

## D-052 - Visual polish: one label, words for every state, the accent on the safe choice
**Date** 2026-12-21
**Decision** A second pass over every page, in three parallel reviews from real screenshots in both themes and at 1024x700.
- **Labels come from one place** (`Design.Chip` with a `ChipTone`). A label states something the row needs to be judged by; IDs, logs and other plain facts are plain text.
- **A state is always said in words**, with colour only as support. Unknown is neither green nor red.
- **The accent marks the safe choice.** On Tweaks it moved from the most aggressive profile to Recommended.
- **No dead controls.** Debloat packages that Windows keeps are listed last, without a tick box. Rare actions (Firewall export, Windows' own console) sit in a More menu.
- **A flipped switch updates its own row**, so the list keeps its place and the keyboard focus.
**Status** Done.

---

## D-051 - Bug hunt: exact names, no user-level overrides for elevated launches, unknown is not off
**Date** 2026-12-21
**Decision** Three parallel reviews (cleanup and storage, system data and CLI, app) after 0.1.33. The rules that came out of it:
- **A path from a listing is opened literally** (`CleanupScanner.VerbatimPath`): Win32 drops trailing dots and spaces and treats names like `nul` as devices, so a plain path can open a neighbour. Send to Recycle Bin refuses such names, because the shell has no literal form, and refuses any folder that contains a protected one.
- **Nothing elevated is started by bare name.** The shell looks bare names, `.msc` files and protocols up in HKCU, which any program of the user can write. Windows tools go by full path (`SystemTools` in the app; consoles through `mmc.exe`), Settings links through `ShellLauncher.Open`.
- **Process actions take the start time** read when the row was picked, so a reused process ID is refused for suspend, resume, priority and efficiency mode too.
- **Unknown is its own state** (`FirewallProfileState.Known`, `DefenderMode.NotAvailable`), never shown as on or off. Another active antivirus, from Windows Security Center, counts as protection.
- **Steam libraries on other drives** are a target of their own (`steam-library-cache`, not recommended): `libraryfolders.vdf` can be rewritten by any program, so each library passes `AcceptEnvRoot` and only numbered folders under `steamapps\shadercache` are taken.
**Not verified on real hardware**: more than 64 logical processors, crash reports from non-English Windows, third-party antivirus states.
**Status** Done. Tests in `Hunt8CoreTests` and `Hunt8SystemTests`.

---

## D-050 - Cleanup: drive overview, result card, history with totals, and the details of what was left alone
**Date** 2026-12-20
**Decision** Second polish pass on the D-048 page.
- **Drive overview** at the top: the system drive's used and free space on one bar, with the part the ticked locations would give back drawn in green. Only targets whose folders are all on that drive count (a Steam library on D: does not add to C:); Recycle Bin and restore points, which have no folders of their own, count as system drive. A link opens Storage explorer for finding big files by hand.
- **Result card** instead of an InfoBar: freed (or "stopped"), free space before and after on a bar, the three biggest wins, and a Details disclosure listing, per location, the files that could not be deleted with the reason (in use / denied), how many more there were, recent temp files kept and refused folders. `CleanupOutcome.Problems` keeps the first 25 per target (`MaxProblemsPerTarget`); the count stays exact. The session keeps the result until it is dismissed, so a run that ended while another page was open still shows its summary on the next visit.
- **History**: runs now record `FreeBefore`/`FreeAfter` and `Problems` (older lines read as null). The card shows the all-time total (`CleanupInsights.Totals`), the last five runs as expandable rows (each location's freed against the estimate, in use, protected, recent kept) and "Show more". The CLI records the same.
- **Behaviour**: Rescan becomes Stop while measuring; unmeasured rows then say "not measured" and are never cleaned (a row counts as ticked only once measured). Stop during a clean turns into "Stopping…" and progress counts locations. Admin-only locations, when PowerX is not elevated, show "Needs admin", cannot be ticked and say why, instead of failing. Recommended's tooltip names what it ticks and what it leaves alone.
- **Polish**: safety chips use the theme's status fill and background brushes (success, caution, attention, neutral); a pulsing placeholder stands in for each size until measured (static with animations off); a group whose locations are all empty shows one line instead of a list of "empty" rows; with a row focused, Space ticks it and Enter opens it; rows and history entries have screen-reader names with size, safety and state. The reclaimable bar no longer replays its grow-in animation every time a row fills in.
- **Research check** of the "(verify)" app and developer paths in the storage research: the catalogue matched the documented layouts (Electron caches, new Teams' EBWebView profiles, Slack and Spotify Store packages, Epic webcache folders, Yarn, pip, npm, Gradle, Cargo, Go, NuGet). Added Delivery Optimization's cache in the NetworkService profile (`ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache`), which some builds use; only its Cache folder. Zoom's `data\Cache`/`GPUCache` could not be confirmed and are harmless when absent.
**Status** Done. Tests cover the problem list and its cap, the history round trip with the new fields and old lines, totals, drive placement by path text and the bytes counted per drive.

---

## D-049 - Storage: fast scan of whole NTFS drives from the Master File Table
**Date** 2026-12-20
**Decision** Owner request: make whole-drive Storage scans several times faster, as WizTree does. PowerX always runs elevated, so for the root of a local NTFS drive `StorageScan` now reads the drive's Master File Table directly (`MftScan`, `MftParser`, `MftIndex` in Core) and builds the same `StorageTree`; every view works unchanged.

- **Raw MFT read, not `FSCTL_QUERY_FILE_LAYOUT`.** The raw read is one sequential pass over a format that has been stable since NTFS 3.1, and every rule in it (fixups, attributes, run lists, attribute lists) is a pure function tested on Linux with FILE records built byte by byte. `FSCTL_QUERY_FILE_LAYOUT` is documented but its output (per-file name and stream entries, its own restart and buffer rules) can only be tested on Windows, has no public speed figures, and still needs the same tree building; it would not have removed the hard part.
- **How.** Open `\\.\C:` read-only with read/write sharing; `FSCTL_GET_NTFS_VOLUME_DATA` gives record size, cluster size, the MFT's start and its used length; record 0 gives the MFT's run list (through its attribute list when the MFT is fragmented). The MFT is then read 4 MB at a time by four reader threads, each with its own handle so several reads are in flight, and parsed on one thread into parallel arrays by record number (an extension record may come before its base). The tree is built breadth first from record 5. About 40 bytes a record plus names while scanning, nothing per record is an object, and the MFT is never held whole.
- **Same rules as the walk.** Hard links: one entry per name, each with the full size (as Explorer and the walk count them; D-047); the DOS 8.3 alias of a long name is skipped. Junctions, symbolic links and mount points (folders with a non-cloud reparse tag) are counted and their contents not listed; OneDrive folders are followed. Online-only cloud files (Offline or RecallOnDataAccess, or a cloud placeholder with no cluster) are kept apart. In `$STANDARD_INFORMATION` bit 0x40000 is NTFS's "has extended attributes" flag (driver files carry code-integrity EAs), not RecallOnOpen as a directory listing reports it; treating it as a cloud flag hid 14 GB of C:\Windows on the CI runner until it was caught. Sizes come from the unnamed `$DATA`; size on disk is exact (clusters really taken, also for compressed and sparse files; a file resident in its MFT record takes none). The MFT is fresher than a directory listing, so files open for writing (logs) read their current size.
- **NTFS metadata** ($MFT, $LogFile, $Bitmap, the change journal and the rest of $Extend, plus every folder's index) is not among the user's folders, as a listing hides it, but goes into one `<NTFS metadata>` pseudo-folder (`StorageTree.MetadataFolder`) sized by the clusters it takes, so totals come close to the drive's used space. Angle brackets cannot occur in a real Windows name; Send to Recycle Bin refuses the path, and its files are never offered as old or duplicate.
- **When.** Windows, elevated, the scan root is the root of a fixed or removable NTFS drive. `StorageScanOptions.Method`: `Auto` (default), `Walk`, or `Mft` (also for a folder: the drive is read and the folder shown; used by the tests). Anything else, and any error at all (ReFS, FAT, exFAT, network, a BitLocker-locked drive, an unexpected record layout), falls back to the walk silently; `StorageTree.Method` and `FallbackReason` say which ran and why. Progress reports records read of total (`StorageScanProgress.Fraction`). Stopping returns a partial tree marked incomplete. CLI: `powerx storage C:\` prints the method; `--walk` forces the walk; JSON has `method` and `fallbackReason`.
- **Measured** (GitHub `windows-latest`, C: with 1.24 million files in 216,000 folders, 1.4 GB MFT): first scan in a fresh process 9.2 to 12.3 s against 259 to 396 s for a cold walk (about 30x); with the walk's metadata already cached 3.6 to 5.4 s against 4.3 to 7.1 s. The fast scan is bound by reading the 1.4 GB MFT (about 350 to 480 MB/s on the runner's disk; parsing 0.35 s, building the tree 0.25 s), so a local NVMe drive should read it in well under a second. Both found the same 1,235,4xx files; Program Files, Program Files (x86) and the tool caches agree to the byte, and the 18 files that differ under C:\Windows are logs open for writing, which the MFT reports at their current size. The tree takes 91 MB. On disk the fast scan reads 140 GB for 131 GB used (hard links counted per name), the walk's estimate 171 GB, mostly because the walk cannot see that WOF-compressed files (C:\Program Files\dotnet: 13.6 GB, 57 MB of clusters in the main streams) keep their data in another stream.
**Status** Shipped.

---

## D-048 - Cleanup: app, developer and upgrade caches, report-only space hogs, parallel scan that fills in row by row
**Date** 2026-12-20
**Decision** Owner request: make Cleanup an organised, fast "free up space" tool. Researched against Disk Cleanup, Storage Sense and BleachBit; every new location keeps the D-041/D-045 guards (no link at or above a root, containment-checked delete by handle).

- **New locations, listed only when present.** Apps: Microsoft Teams classic and new (web caches only, not the whole folder Microsoft's article deletes, so sign-in and support logs stay), Discord, Slack (also the Store build), Spotify (Data and Storage; offline songs re-download, so not Recommended), Zoom (data\Cache, GPUCache, logs), VS Code (Cache, CachedData, CachedExtensionVSIXs, Code Cache, GPUCache; never User or workspaceStorage), Steam (appcache\httpcache, depotcache, steamapps\shadercache, htmlcache; the folder must hold steam.exe), the Epic launcher's webcache folders, and the NVIDIA/AMD driver installers' extraction folders (C:\NVIDIA\DisplayDriver, C:\AMD\ folders with known installer names). Shader caches gained NVIDIA GLCache, AMD DxcCache/GLCache/VkCache, Intel and the LocalLow PerDriverVersion caches; crash reports gained the system WER queues. Windows: $Windows.~BT, $Windows.~WS, $GetCurrent, $WINDOWS.~Q, $SysReset ("Read first": not while an update is staged).
- **Developer group, never Recommended:** npm (_cacache, _npx, _logs), Yarn (Cache\vN, Berry cache), pip (http, http-v2, wheels), NuGet http-cache and plugins-cache (*.dat only; not global packages), Gradle caches, Cargo registry cache and src (not bin), Go build cache (recognised by trim.txt). Their variables (npm_config_cache, YARN_CACHE_FOLDER, PIP_CACHE_DIR, NUGET_HTTP_CACHE_PATH, NUGET_PLUGINS_CACHE_PATH, GRADLE_USER_HOME, CARGO_HOME, GOCACHE) live in HKCU\Environment, which any user process can rewrite while PowerX runs elevated, so a value is accepted only as a full path that is not a drive root, the Windows folder or below it, the profile or an AppData folder itself, and, on the system drive, only inside the profile. A refused value disables the target rather than falling back. Only named sub-folders are cleaned.
- **pnpm is report-only.** Its store is content-addressed and hard-linked into projects: deleting it frees little and breaks the links. The row shows the size and copies `pnpm store prune`.
- **Report-only items (Large items to review):** Windows.old (opens Disk Cleanup by full path, which removes it through its "Previous Windows installation(s)" handler; taking ownership and deleting is what we avoid), hiberfil.sys (copies `powercfg /hibernate off`), pagefile/swapfile (Virtual memory settings), System Restore usage from `Win32_ShadowStorage` (System Protection), the component store (jumps to the WinSxS card), Downloads older than 90 days (opens the folder, never deletes). Recycle Bin shows its size per drive.
- **Not added:** Prefetch, registry cleaning, C:\Windows\Installer, anything in Documents, Defender history, the font and icon caches (rebuilding needs services or Explorer stopped), and the Office file cache (OfficeFileCache can hold changes not yet uploaded to OneDrive/SharePoint).
- **Temp files younger than 24 hours are kept** (the newest of created and modified, since an extracted archive keeps old write times), in Measure, Preview and Clean alike, and counted as "kept on purpose", not failures.
- **Files in use are counted separately.** A sharing or lock violation is reported as "N files in use were skipped"; other failures as protected. Runs and history record both.
- **Speed.** Sizes come from the directory listing (FileSystemEnumerable) instead of a FileInfo per file, and targets are measured a few at a time (2 to 6 by core count) with each row reported as it finishes; cancelling stops the walks. On the Linux test tree (12 x 1,500 files, warm cache, 4 cores) the scan went from 41 ms to 29-32 ms; on Windows the saved per-file call matters more.
- **Page.** One card per group with totals and the selected part, expandable rows (description, folders, largest files, the tool), safety and Admin chips, "Select recommended", a results line with what freed the most. CLI: `powerx clean [--group G] [--list] [--json]` and `--run recommended|ids [--dry-run] [--yes]`.

**Status** Done. Tests cover path resolution for every new target with injected folders and variables, the variable guards, link and outside-root refusals, the age filter, in-use accounting, report-only safety and the parallel scan.

---

## D-047 - Storage explorer: one scan, browsed from memory
**Date** 2026-12-20
**Decision** Owner request: make the Storage explorer a fast, organized "where did my space go" tool. It used to size the children of one folder by enumerating each subtree, and rescanned on every drill-down and every Up.
- **`StorageScan`** (Core, `Diagnostics/Storage`) lists every folder under the root once, with a bounded set of worker threads (2 to 8, depth first), using `FileSystemEnumerable` with a predicate that copies each entry's name, size, attributes and modified time straight out of the listing buffer (64 KB `NtQueryDirectoryFile` buffer on Windows). No file is opened or stat'ed and nothing is allocated per file. Stopping returns a partial tree marked incomplete rather than throwing.
- **`StorageTree`** keeps the result as struct arrays (72 bytes per folder, 32 per file) plus names as pooled UTF-8, about 67 bytes per file measured (some 130 MB for two million files). A folder's files and sub-folders are contiguous, so every query (children sorted by size, name, file count or date; largest files; file types; old files; duplicate candidates) walks only the subtree it is asked about. `MarkRemoved` takes a recycled item out and lowers every total above it, so no rescan is needed.
- **Links and cloud files.** Junctions and symbolic links to folders are counted and never followed. OneDrive folders are reparse points too; for a folder with a reparse point the scan reads its tag (`FileAttributeTagInfo`, opening the folder itself with `FILE_FLAG_OPEN_REPARSE_POINT`) and follows cloud tags only. The old `FolderSizer` skipped every reparse point and so missed OneDrive entirely. Online-only cloud files (Offline, RecallOnOpen or RecallOnDataAccess attributes) are never opened, which would download them; their size is kept apart as "online-only" and counts as nothing on disk. On Windows a file with a reparse point is still counted (a hydrated OneDrive file is one; a file symlink lists as 0 bytes).
- **Size on disk** is estimated by rounding each file up to whole clusters (the volume's cluster size), and asked of Windows (`GetCompressedFileSize`) only for compressed or sparse files. Files small enough to live inside the MFT read one cluster high.
- **Hard links are counted once per name**, as Explorer does. Telling them apart needs a handle per file or the MFT, several times slower; it mostly inflates C:\Windows (WinSxS). The duplicate finder does fold hard links (it opens the files anyway). Reading the MFT directly (admin-only, NTFS-only) would be faster still and was left out: it is a raw-volume parser with its own failure modes. (Added later for whole drives: D-049.)
- **`DuplicateFinder`**: same size (free, from the tree), then SHA-256 of the first and last 64 KB, then the full SHA-256 for what is still tied; 1 MB and up by default; files opened read-only with full sharing; online-only files never offered. It only lists.
- **`StorageSafety`**: Send to Recycle Bin goes through the shell with undo (`FOF_ALLOWUNDO`, and `FOF_WANTNUKEWARNING` so Windows asks before anything would be deleted for good). Drive roots, Windows, Program Files (both), System32, the Users folder, the profile root, ProgramData and the profile's well-known folders themselves are refused, as are pagefile/hiberfil/swapfile and the root system folders.
- **Page**: scan state lives in `StorageSession` (survives navigation, like the cleanup and WinSxS work). Breadcrumb with Up (Alt+Up), views Folders | Largest files | File types | Old files | Duplicates, an optional squarified treemap (`TreemapLayout`, Core, tested) for folders and file types, proportional bars with the share of the folder, and a ... menu and context menu per row (Open in Explorer / Show in folder, Copy path, Send to Recycle Bin with a confirmation naming the item and its size).
- **Page, second pass**: while a scan runs, the folders directly under the root fill in with what has been measured below each (`StorageScanProgress.Live`, kept per top-level folder in `StorageTree.Commit` at one parent walk per folder, nothing per file; the page redraws at most four times a second). A badge after the scan says "Fast scan (MFT)" or "Standard scan" (`StorageTree.ScanMethod`, `FallbackReason` in its tooltip) with the time and files per second. Folders and Largest files filter by type (a folder is then sized by its files of that type, `ChildrenOfCategory`), minimum size and name (`FindFiles`); every view exports to CSV in bytes. The last root and view are remembered, and Rescan stays in the folder you were in. Two scan requests at once start one scan (the later). Send to Recycle Bin runs one at a time, with a bar saying it is running and then what it did. Map labels are white on fills darkened to at least 4.5:1, and hover draws a ring instead of fading the block (which washed the labels out in the light theme).
- **CLI**: `powerx storage [scan] [path] [--top N] [--files | --types | --old DAYS | --duplicates] [--min-mb N] [--json]`.
- **Measured** (Linux, 4 cores, warm cache, `bench -- --storage`): 400,000 files in 40,000 folders, whole tree in 0.30 s against 0.35 s for one level of the old `FolderSizer`; three drill-downs and three Ups then cost the old page another 0.43 s and the tree under 20 ms.
**Status** Shipped.

---

## D-046 - Tweaks and debloat entries borrowed from a Win11Debloat comparison; polish of long names
**Date** 2026-12-08
**Decision** Owner request: compare PowerX with Raphire/Win11Debloat and take what is useful. Every item was re-expressed as a declarative, reversible `TweakDefinition` with its downside and a source, so it goes through the same detect, apply, verify, log and undo path as the rest.

- **Taken (22 tweaks).** Windows AI: Copilot, Recall snapshots, Click to Do, AI in Notepad and Paint (policies, MinBuild 22621 or 26100). Microsoft Edge: shopping, Rewards, recommendations and news feed; the Copilot sidebar and page context (documented Edge policies; the downside names the "managed by your organisation" notice). Taskbar End task and last-active click, phone panel in Start, Home and Gallery in Explorer's sidebar (the per-user CLSID override is removed on undo), Sticky Keys shortcut, dark mode, Fast Startup. Privacy: silent installs of promoted apps (Recommended), tips and setup screens, app-launch tracking, activity history, feedback prompts, Microsoft 365 ads in Settings. Windows Update: peer-to-peer sharing (policy DODownloadMode 0), companion apps for new devices.
- **Not taken.** Hiding Settings Home (`SettingsPageVisibility` is one shared string other tools and admins also write, so undo could wipe their value). Disabling the AI service by its `Start` value (would create a service key on machines without it). BitLocker auto-encryption, Storage Sense, location and Find My Device (security or recovery trade-offs PowerX would rather leave to Settings). Applying changes to another user or the default profile (Sysprep mode), which is a deployment tool's job.
- **Debloat.** About 65 entries: new Teams, Bing apps, Sway, Journal, PC Manager, AI Hub, preinstalled games and trials, and PC-maker apps. Vendor tools that control fans, batteries or lighting (Lenovo Vantage, OMEN Gaming Hub, MSI Center) are Advanced, support tools Optional, only welcome and registration apps RecommendedRemovable. The Family and Instagram entries never matched their real package family names and were fixed.
- **Polish.** Restart needs read as words (`RestartScopeText`). Tweak, Cleanup and Storage rows wrap or trim long names instead of clipping. Debloat keeps its category after Refresh.
- **Packages:** servicing only, the four .NET 10 libraries 10.0.15 to 10.0.16. Everything else available is a new major or, for Windows App SDK, see D-043.

**Status** Active (0.1.27).

---
## D-045 - Reliability and Cleanup pages, work that survives navigation, lower idle CPU, elevated-write hardening
**Date** 2026-11-30
**Decision** A round of new features, reliability and security work, audited before and reviewed after by separate passes. Done:

- **New pages.** *Reliability* (Diagnose) reads restart and shutdown history from the System log (6005/6006/6008, Kernel-Power 41, User32 1074 with the requesting program and reason), Reliability Monitor's records and daily stability index (`Win32_ReliabilityRecords`, `Win32_ReliabilityStabilityMetrics`, readable unelevated), the last installed update and pending restart, and copies it all as text (`ReliabilityHistory`, `powerx reliability`). MSI installs are judged by the status in their message, since Windows Installer logs a failed install as event 1033 with a non-zero status. *Cleanup* replaces the Tools page's cleanup card: locations grouped and labelled by safety (`CleanupInsights`), a preview of the largest files a location would delete, estimate against freed, skipped (in use) and refused (link) locations reported, and a JSON-lines history. The run lives in `CleanupSession`.
- **Monitoring.** `SessionStats` (min / mean / max since start or Reset) and `BucketedRing` (an hour of 10-second averages) in `TelemetryHub`; `ChartToolbar` shows both under the CPU, Memory, GPU and Network charts. Storage explorer collects the 50 largest files while it sizes folders (`LargestFiles`, no second pass). Temperatures keep a low and high per sensor.
- **Finding things.** The palette matches words and keywords in any order, lists more Windows settings, keeps pins and recents by a stable key, and pinned commands appear on Home. Ctrl+F focuses the page's filter box; Ctrl+1..6 open each sidebar group. Home's cards can be hidden; Home shows uptime, system drive space and pending restart. The sidebar is grouped Monitor, Diagnose, Optimize, Configure, Clean & repair. A first-run welcome (not shown to upgrading users) says nothing changes without an explicit action.
- **Work survives navigation** (owner request): repair jobs (`RepairSession`), Defender scans, disk cleanup, WinSxS and Storage explorer scans keep running when you switch pages; only Stop cancels; closing the window while one runs asks first. Paired repair steps (release/renew, stop/start services) always finish. Exit codes are read per tool (3010 means restart needed). Services are stopped through the SCM because `net stop` exits 2 for both "already stopped" and real failures. SFC output is UTF-16. DISM runs one at a time (`DismGate`). Tweak changes go through `TweakSession`; dialogs through a queue (`Dialogs`).
- **Idle CPU.** Measured with the process's own CPU time over 30 to 40 s per page, 0.5 s sampling, 1400x900, unelevated: Home 15.4 to 10.5 % of one core, CPU 15.2 to 10.4 %, Network 28.3 to 4.3 %, Processes 8.7 to 8.3 %, minimised 1.37 to 0.27 %. Causes found with an EventPipe sample trace (`bench`, `--analyze`): the Network page rebuilt up to 400 connection rows every refresh (now `ListSync` in place plus `ItemsRepeater`), gauges ran a dependent animation for every tick of idle noise (now they snap under 3 points and honour "Animation effects"), and pages redrew while the window was minimised (`TelemetryHub.Visible`).
- **Security.** PowerX always runs elevated, so every write into a user-owned location is treated as hostile: cleanup refuses roots that are links or sit under one and builds per-user roots from the known-folder API inside the real profile; the data folder is checked (`DataFolder`) and single files are written through `SafeFile`, which refuses symbolic and hard links; the updater downloads into an admin-only `%ProgramData%\PowerX\update`, caps the size, keeps the MSI locked until exit and runs `msiexec` by full path; only this repository's GitHub URLs are opened from the manifest; nothing but `ms-settings:` falls back to an elevated shell open; imported setups do not apply security-lowering tweaks without a separate opt-in; the installer no longer offers a (possibly user-writable) install folder; system tools start by full path.
- **Packages:** none changed. Every available NuGet update is a new major (the .NET 11 libraries, TraceEvent 4, Spectre.Console 0.57, test SDK 18, xunit runner 4, FluentAssertions 8), TraceEvent 3.2 could not be exercised here (its only user is the elevated per-process network ETW session), and Windows App SDK stays on 1.8.250907003 (see D-043). GitHub Actions moved to their current majors.

**Status** Active (0.1.26).

---
## D-044 - Polish round: one divider everywhere, even spacing, start page and system info
**Date** 2026-11-13
**Decision** Owner feedback after 0.1.24: features are good, the look should be smoother and more consistent, with dividers like the one above the version in the navigation pane. Done:

- **Dividers.** One line, the navigation footer's own (`DividerStrokeColorDefaultBrush`), used in four places through styles in `App.xaml` (see DESIGN_SYSTEM.md, "Dividers and spacing"): under every page's title block (`PageHeaderStyle`, all 25 pages including Settings), edge to edge under 38 card headers (`CardDividerStyle`), between rows of Settings and the shortcut groups in Tools (`RowDividerStyle`), and between the navigation groups.
- **Spacing.** Network, Settings, Tools and Change history had a bare title with no subtitle, so their content started higher than on every other page; they have a one-line description now. Processes and Change history used their own title styles. Pages use 16 px between blocks (Settings and Tweaks used 14), list grids 12 px (Processes used 10), and Home's Quick actions card had 14 px padding instead of 18. On Home, the side-by-side cards left an empty grid row whose spacing opened 16 px more between card rows than anywhere else; the stacked card carries its own margin instead.
- **Repair & diagnostics, reworked** (the owner singled it out). The recommended repair is its own card with a one-line explanation and its button, instead of a bare button row. The 24 jobs were 24 separate cards in one long column; they are now one card per category (Integrity, Disk, Network, Windows Update, Reports) with an icon, a tool count and the header divider, and the jobs as rows split by `RowDividerStyle`. The console has a normal card header (divider, not a grey band) with a status line (idle, running since, finished or stopped with the duration) and its own Stop and Clear buttons; the running job's button reads "Running…". Run buttons are tracked in a list instead of found by walking the visual tree.
- **New:** Settings > General > "Open PowerX on" (Overview, Last page used, Health check, Processes, Tweaks). "Copy system info" on Home and in the command palette copies Windows, CPU, memory, GPU(s), driver and uptime as plain text for a forum post or support chat, without the machine or user name. The palette also reaches Security and Settings, which it did not list. Home's quick actions wrap on a narrow window instead of clipping.
- **Packages:** every available update is a new major version (the .NET 11 libraries on a .NET 10 app, TraceEvent 4, Spectre.Console 0.5x, test SDK 18, xunit runner 4, FluentAssertions 8 with its paid licence), so none was taken in a polish round.

**Status** Active (0.1.25).

---

## D-043 - Third sweep: fixes that never reached this repo, 32-bit startup entries, critical processes, layout and the website
**Date** 2026-11-13
**Decision** A third pass over the app and the first full pass over the website. Fixed together:

- **Three older fixes had never reached this repository's source** (the same class D-041 found). "Generate a system diagnostics report" still ran `perfmon.exe /report`, which opens the Performance Monitor window, streams nothing and never says where the report went; it now drives the System Diagnostics collector set directly (`SystemDiagnosticsReport`) and opens the finished report. Report jobs only open a report written by that run (`CommandRunner.IsFresh`): `powercfg /batteryreport` exits 0 and claims success even when it wrote nothing, so an old report used to be opened as if it were new. `ProcessProvider` could free its buffer twice if growing it failed.
- **Startup lists 32-bit entries.** Programs that register under `HKLM\SOFTWARE\WOW6432Node\...\Run` (Discord's machine installer, for one) were missing although Task Manager shows them. They are listed, switched through `StartupApproved\Run32` and removed from the right key. A snapshot records which startup sources it read, so "What changed" does not report every existing 32-bit entry as newly added after the update.
- **Service start type goes through the Service Control Manager.** It was a direct registry write, which the SCM does not see until the next boot: services.msc kept the old start type and a service set to Disabled could still be started. `ChangeServiceConfig` applies it at once.
- **Critical processes.** PowerX is elevated, so End task can end a process Windows marks as critical, which stops the PC. End task and End process tree now warn about that even when confirmations are switched off in Settings. End process tree never includes PowerX itself or what it started.
- **Debloat says what it does.** The page and its confirmation said apps are removed "for your user account"; removal is for every account and the app is deprovisioned for new ones. The text now says so.
- **Reports and documents open with normal rights.** HTML reports (Repair, battery), the saved system report and the notices file were opened by the elevated app, so the browser or editor ran as administrator. They go through `ShellLauncher.Open` like web links do since D-042.
- **Smaller fixes:** a failed update check is no longer recorded as a check (it used to hold off the retry for 20 hours); the system report dialog was wider than a dialog can be and lost its right edge; the God Mode shortcut no longer creates a folder in `%TEMP%`; plurals.
- **New:** the window remembers its size, position and maximized state, and has a minimum size. The Processes filter also matches a PID.
- **Layout** (every page screenshotted in demo mode at 1024x700 and 1600x1000, before and after): every page now starts at the same left edge (capped pages were centred, so the title moved sideways between pages; `PageLayout.LeftCap` replaces `CenterCap`); header rows and list cards share one right edge on the pages where they differed by the scrollbar gutter; the Processes headers line up with their values and "Threads" is no longer cut at 1024 px (saved column widths are squeezed to fit a narrow window); Scheduled tasks no longer truncates names with room to spare or clips its chips; Startup and Debloat title rows wrap; the GPU video-memory bar and per-GPU cards, the Windows Update status dot and the Repair console hint are fixed.
- **Website:** a dead menu link, a section label that covered ten unrelated features, two claims that were not true (no desktop shortcut; "never faster than once per second"), share metadata that pointed at a relative image, small text and the primary button below WCAG AA contrast, heading order, a menu that did nothing without JavaScript. Download buttons now point straight at the current files using the repo's `version.json` and fall back to the releases page. Added `404.html`, `robots.txt`, `sitemap.xml`.

- **Follow-up the same day, after the owner tried the build (0.1.24 was republished with these):** the Processes list showed only the top 300 processes and re-sorted by moving rows, so rows kept entering, leaving and being rebuilt. It is now a slot model: row i shows the i-th process of the sort, values change in place, and rows are only added or removed at the end when a process really starts or exits. Selection is tracked by PID, because the ListView's own selection scrolled the list after the selected process. The component store analysis shows DISM's progress and elapsed time and lives in an app-lifetime holder (`ComponentStoreSession`), so leaving the Tools page neither loses the result nor orphans the run. Repair and the list pages have a width cap, so the console and rows no longer stretch across an ultrawide window. Memory test is a fixed card instead of an expander, so opening or starting it no longer resizes the page.

**Not verified on a real system:** DISM's progress output during the analysis (it needs elevation; if DISM prints no percentage the bar stays indeterminate with the elapsed time). The minimum window size assumes `OverlappedPresenter.PreferredMinimumWidth/Height` are physical pixels (the API reference gives no unit; checked at 100% scale only). The start type change, switching a 32-bit startup entry and the critical-process warning were not exercised against real services, HKLM or a real critical process, since tests must not change the machine.
**Still open:** as in D-042 (update MSI staging, code signing). The start-up delay task is named by entry name only, so two entries with one name in different sources would share a delay task.
**Status** Active (0.1.24).

---

## D-042 - Second sweep: unelevated launches, other display languages, leftovers from D-041
**Date** 2026-11-12
**Decision** A second pass over the repo, plus the items D-041 left open. Fixed together:

- **Things PowerX starts no longer inherit its administrator rights unless they need them.** New `ShellLauncher` starts a program with an unelevated process of the same user in the same session (normally Explorer) as its parent, so the program gets that process's normal token. A program whose manifest requires elevation still gets the usual UAC prompt (CreateProcess cannot show one, so it is handed to an unelevated `powershell Start-Process` with a base64-encoded script). A console program always gets its own console: with a borrowed parent it cannot attach to the caller's and fails with STATUS_DLL_INIT_FAILED (found by the smoke test on Windows). Used for: uninstallers from per-user (HKCU) entries, which any program the user runs can write, so they were a silent route to administrator rights (D-041 left this open); web links (the process "search online" action, update and GitHub links), which opened an elevated browser; and the Explorer restart fallback.
- **Restart Explorer could leave an elevated desktop.** It waited 400 ms for Windows to restart the shell, then started Explorer itself, elevated. Windows' own restart usually takes longer than that, so the user often got an administrator Explorer and every program opened from the taskbar afterwards ran elevated. It now waits up to 6 s, and only then starts Explorer unelevated.
- **Uninstall could pick the wrong program.** The button looked the program up by name, so a second version or a per-user copy of the same program could get the other one's uninstaller. It now uses its own row.
- **Power plans and the WinSxS analysis work on any display language.** `powercfg /list` was matched on the English label "Power Scheme GUID", so on other languages the page showed "unknown" and Ultimate Performance was created again on each click. Plans are now matched by GUID and name only, and PowerX creates Ultimate Performance with a fixed GUID it can find again. DISM runs with `/English`, and sizes with a decimal comma ("7,95 GB") are no longer read as 795 GB.
- **Crash evidence is no longer ticked for cleanup by default** (crash dumps, kernel and live dumps). Crash insights reads them, and deleting them first leaves nothing to diagnose (D-041 left this open).
- **Cleanup removes read-only files.** Deletion uses `FILE_DISPOSITION_INFO_EX` with "ignore read-only" and POSIX semantics where available, so read-only temp files no longer count as failures and their emptied folders are removed in the same pass. Older builds fall back to the previous call.
- **Environment variables:** deleting one now asks for confirmation (D-041 left this open). List-style variables (`Path`, `PATHEXT`, `PSModulePath`) are edited one entry per line, and a line break can no longer end up inside a stored value.
- **Packages:** servicing updates only. Microsoft.Extensions.Logging.Abstractions, System.Diagnostics.EventLog, System.Management and System.ServiceProcess.ServiceController 10.0.0 to 10.0.15; TraceEvent 3.1.16 to 3.1.30; Windows SDK build tools 10.0.26100.1742 to 10.0.26100.9457; Microsoft.NET.Test.Sdk 17.14.1 to 17.14.2. Major versions (TraceEvent 4, Extensions 11, Spectre.Console 0.57, xunit.runner 4, Windows App SDK 2) still wait for a dedicated release. Windows App SDK stays on 1.8.250907003: the 1.8.260921001 servicing release also ships the Windows ML runtime (onnxruntime and DirectML, about 40 MB) that PowerX does not use, which grew the MSI from 56 to 71 MB.
- **Layout** (checked by screenshotting every page in demo mode at 1024x700 and 1600x1000): Repair job titles did not wrap at narrow widths, so cards were laid out wider than their column and clipped; the title row is now a grid and titles wrap. The Tweaks profile caption floated centred on wide windows; it is left-aligned now. Known and minor: at 1024 px the Processes table's last column is cut at the edge, and a few long scheduled-task names are truncated.

**Still open:** the update MSI is still staged in `%LOCALAPPDATA%`; the hash check under a write-denying lock still protects the launch. Code signing remains the real fix.
**Status** Active (0.1.23).

---

## D-041 - Sweep: elevated cleanup, environment edits, import safety and update URLs
**Date** 2026-11-12
**Decision** A whole-repo audit found a handful of issues that matter because PowerX runs elevated. Fixed together:

- **Cleanup deletes by handle, inside the root only.** `CleanupScanner.Clean` used path-based `File.Delete`. `C:\Windows\Temp` and `%TEMP%` are writable by unprivileged processes, so a sub-folder swapped for a junction mid-walk could steer an elevated delete into System32. Each item is now opened with `FILE_FLAG_OPEN_REPARSE_POINT`, its final path checked against the resolved root, and deleted through that same handle. The "Kernel & live dumps" target pointed at `%LOCALAPPDATA%\..\SystemTemp` (a folder that does not exist) and never covered the `MEMORY.DMP` its description promised; it now covers `%WINDIR%\MEMORY.DMP`.
- **Environment variables keep REG_EXPAND_SZ.** `Environment.SetEnvironmentVariable` reads values expanded and writes REG_SZ, so editing `Path` froze every `%SystemRoot%` reference. Reads and writes now go to the registry directly, unexpanded, preserving the value kind, then broadcast `WM_SETTINGCHANGE`.
- **Imported setup files are treated as untrusted.** The plan warns about security-trade-off and destructive tweaks, and only offers removal for curated, removable debloat entries (an empty or arbitrary fragment used to match any package).
- **Two 0.1.20 release-note items had never reached this repository's source**: the updater holding the MSI locked across its final hash check and launch, and the import warning for a setup file written by a newer PowerX. Both are now implemented and tested.
- **Update installer URL** must be a `.msi` under `github.com/Nowalski/Power-X/releases/download/`, not any github.com file; the hash must be hex.
- **Restart Explorer** only restarts this session's shell (elevated, it used to kill every signed-in user's Explorer). **End process tree** guards against PID-reuse cycles. **Disable Windows Update** continues past the protected WaaSMedicSvc key instead of stopping halfway with a misleading "administrator rights" message, and Restore does the same. chkdsk and System Restore use the real system drive instead of `C:`. DISM output capture is thread-safe. The system report also scrubs the profile folder name. `crash.log` is capped at 1 MB.
- Unused `YamlDotNet` and dead central package versions removed; test packages bumped within their major versions (FluentAssertions stays on 6.x for licensing). CI runs with a read-only token and the audit job now fails on vulnerable packages.

**Consequence** No behaviour change for normal use. Cleanup now reports an item as failed when it resolves outside its root.
**Status** Active (0.1.22).

---

## D-040 - Failure reporting, profile confirmation and process-wide history coordination
**Date** 2026-09-29
**Decision** Keep profile batches sequential and best-effort, but never describe them as atomic. Each failed registry batch attempts reverse-order compensation for values changed by that attempt, preserving original registry kinds and absent values. Compensation leaves values that no longer match the attempted write untouched and reports any incomplete recovery. After an attempted operation, the engine records the state it can actually observe; if history cannot be written, the returned result identifies the live state and the missing history entry.

- The CLI now previews the live profile plan before applying. Interactive runs require confirmation; redirected runs require `--yes`, and `--dry-run` never writes. The GUI and CLI continue to use the shared `TweakEngine` operations.
- Profile and restore dialogs show the returned failure details immediately; an individual tweak switch follows the state observed after an unsuccessful attempt.
- Change-history append, read and rotation use a mutex named from the normalized log path, coordinating GUI and CLI processes. The log remains JSONL with its current retention policy.
- Hidden telemetry samples against elapsed `BackgroundInterval`, independent of the foreground interval and loop wake count.
- `TargetReleaseOperation` applies and reverts its three policy values with the same compensation and observed-state reporting.

**Consequence** A failed batch can still leave a value changed if another process modified it during compensation or Windows denies the rollback; the result reports that state. This decision does not add persisted before-images or promise exact undo of older history records. Those recovery semantics remain a separate design item.
**Status** Active (0.1.21).

---

## D-036 — Inspector clipping fixed, sampling tick halved, CPU temperature answered properly
**Date** 2026-09-05
**Decision** Driven by a user report ("in Processes right click About it's cut off") plus a question about CPU temperature and a request to spend less background CPU.
- **The process inspector was clipping every value, not just "About".** `ProcessInspector` declared a fixed `Width="700"`, but a `ContentDialog` clamps its content to `ContentDialogMaxWidth`, which is **548** by default. The content was therefore laid out at 700 px and then cut off at the dialog edge, so long values lost their right-hand side mid-word with no scrollbar to reveal them: "That al[one does not mean anything is] wrong", and the image path likewise. It read as a wrapping bug but was a clipping one. Fixed by removing the hard-coded width so the control stretches to whatever the dialog gives it, and raising that dialog's `ContentDialogMaxWidth` to 760. Stretching rather than widening the control matters: on a window too narrow for 760 the dialog shrinks and the text simply wraps, instead of clipping again. **Reproduced before and after by driving a real double-click on a process row and screenshotting the dialog**, since this is precisely the class of defect that reading the XAML does not reveal (the template already said `TextWrapping="Wrap"`).
- **Three em-dashes in `PowerX.Core` user-facing strings** (two in `ProcessKnowledge`, one in `ScheduledTaskCatalog`). D-034's sweep covered the App and CLI projects but not Core, and the "About" text made one visible on screen. Rephrased, not escaped.
- **CPU temperature: asked, investigated, and the answer is no, with evidence.** Every temperature source Windows itself exposes was queried on this machine: `MSAcpi_ThermalZoneTemperature` (root\WMI), `Win32_TemperatureProbe`, `Win32_Fan`, `Win32_HeatPipe`, and both the formatted and raw `ThermalZoneInformation` performance counters. **All report zero instances.** On a modern AMD desktop the die temperature lives in the CPU's own SMU and is reached over SMN/PCI config space, which needs a kernel-mode driver (LibreHardwareMonitor ships WinRing0, HWiNFO ships its own) or a vendor SDK; ACPI thermal zones would be the in-box route but this board's firmware does not populate them, which is common on desktops and rarer on laptops. PowerX ships neither a driver nor a vendor SDK, so there is nothing honest to show. **One legitimate option is recorded but not taken**: LibreHardwareMonitor and OpenHardwareMonitor publish their sensors to a WMI namespace (`root\LibreHardwareMonitor` / `root\OpenHardwareMonitor`), so PowerX could surface CPU and GPU temperatures *when the user already runs one of those*. That is reading data another program the user chose to install already publishes, not shipping a driver, so it does not cross the line D-034 drew around `nvidia-smi`. It is still a new dependency on third-party software and belongs to the owner as a decision, not to an audit pass; neither namespace exists on this machine today (both queried, absent).
- **A sampling tick went from ~20.6 ms to ~9.6 ms, and network from 12.3 ms to 0.9 ms.** Timing the tick's parts showed `NetworkMetricsProvider` was 60% of it, and timing *inside* that showed the cost was `NetworkInterface.GetAllNetworkInterfaces()` alone (~10-12 ms; this machine has 55 adapters once virtual and filter ones are counted), not the per-interface property reads, which are almost free because .NET serves them from the enumeration snapshot. Since `GetIPStatistics()` on an already-enumerated interface still queries the adapter live, the enumeration is now kept for 5 seconds and only the counters are read each tick. **Verified two ways**: cached interfaces do keep reporting advancing counters while traffic flows (4 then 8 of 20 live interfaces moved across successive samples), and the Network page still shows correct live rates with the traffic spike visible in the chart. The trade is that a change to the adapter set or to link state can be up to 5 seconds stale, which is documented at the cache.
- **Default sampling interval 1 s to 2 s.** With the tick at ~10 ms this takes idle cost from about 2.06% of one core to about 0.48%, roughly a quarter of what it was before this pass. Only new or unset installations are affected, since the setting persists, and Settings still offers 0.5 s through 5 s.
**Status** Active (0.1.17). 158 tests.

---

## D-035 — Snapshot capture parallelized; the driver-query question closed for good
**Date** 2026-09-05
**Decision** A measurement-first audit pass. Rather than guessing at targets, every significant provider was timed elevated and ranked, which changed what was worth doing.
- **`SystemSnapshot.Capture` collects its six categories concurrently.** Startup entries, scheduled tasks, services, installed programs, drivers and applied tweaks come from six unrelated sources that share no state, and were being read one after another; the ~1 s driver query was being *added* to everything else rather than overlapped with it. Now `Task.Run` each plus `Task.WaitAll`, still individually wrapped in `Safe()` so one failing source leaves the rest intact. Measured across three fresh runs: **~1940 ms to ~1120 ms**, and the remainder is essentially the driver query alone, which is the floor. Output verified byte-identical by dumping every category's items (key, label, state) before and after and diffing. This is the same pattern as D-030 through D-034; `SystemSnapshot` was simply the last big sequential holdout.
- **The `Win32_PnPSignedDriver` cost is now settled rather than flagged a fourth time.** D-032 and D-033 both recorded it at ~1-1.7 s and deferred it. Measured properly this pass: it is **~1000 ms on every call, not warm-up** (three consecutive calls: 1077/1018/983 ms), and the cost is **the class itself, not the projection** — selecting seven columns, one column, only `IsSigned`, or dropping the `WHERE` clause all land within noise of each other (~930-1090 ms). A SetupAPI enumeration of the same devices (`SetupDiGetClassDevs` + `DEVPKEY_Device_DriverVersion`/`DriverProvider`/`DeviceDesc`/`Class`) returns the equivalent data in **421 ms cold and 104 ms warm**, roughly 10x faster.
  **Not adopted, deliberately.** SetupAPI has no property for driver signing, and `IsSigned` is what the Drivers page flags and what `HealthCheck` counts. Swapping to a source that cannot answer that question would either drop a security-adjacent signal or force PowerX to infer one, and inferring "unsigned" is exactly the kind of accusation D-025 established this app does not make. The query is already off the UI thread at every call site and is now overlapped rather than serialized inside the snapshot, so the remaining cost is background time, not a stall. Revisit only if a documented, reliable signing property becomes available; the measurements above are recorded so nobody has to redo them.
- **Two suspicions checked and cleared, so they stop looking like open bugs.** `BootPerformance.Read` returning nothing on this machine is not a parsing failure: the `Microsoft-Windows-Diagnostics-Performance/Operational` log genuinely contains zero events with ids 100-103 (verified by querying the log directly), which is normal where that log is disabled, and the Startup page correctly hides the boot card rather than showing an empty one. Separately, the Processes row accent bar is correct: it tracks the greater of CPU% and a scaled memory share above ~4%, so a memory-heavy idle process legitimately gets one; an earlier note claiming a CPU-only threshold was wrong.
- **`SystemSnapshot.Diff` gained the regression tests it never had** — added/removed/changed, case-insensitive state comparison, the same key in two categories not cancelling out, duplicate keys collapsing instead of throwing, a category absent from one side, stable ordering, and timestamp propagation. All ten passed first run, so this is protection for the core of "What changed" rather than a bug found.
- **`StorageInfo.PhysicalDisks` is not slow.** It measured 821 ms in the first ranking and 111 ms immediately after; that was WMI provider warm-up attributed to whichever call happened to be first, not a per-call cost. Recorded so it is not "optimized" later on the strength of a misleading number.
**Status** Active (0.1.16). 158 tests (was 148).

---

## D-034 — Task Scheduler reads go through the definition XML; a UI text and correctness pass
**Date** 2026-09-05
**Decision** A performance/bug/UI pass with no new features.
- **Both Task Scheduler readers now ask each task for its definition XML once instead of walking the COM object model.** D-033 flagged the duplicated full walks in `ScheduledTasks.Enumerate` (logon/boot subset, for Startup) and `TaskInventory.Enumerate` (every task, for Scheduled tasks) and proposed either a shared cache or a restructure, both of which needed a design decision. Measuring first showed the duplication was not actually the expensive part: the bare folder walk over 262 tasks is ~50 ms, while the shipped readers took ~950 ms and ~1520 ms. The cost was the *per-task* property reads. Every `dynamic` property access on a Task Scheduler COM object is a late-bound IDispatch call that round-trips out of process to the scheduler service, and reading `Definition`, then `Triggers`, then `Actions`, then `RegistrationInfo`, then `Settings` is a dozen or more of those per task. `IRegisteredTask.Xml` returns the whole definition in exactly one call, and parsing it locally is free by comparison. New `TaskXml` (Core, `Startup/`) parses it; both readers use it. Measured across fresh processes, three runs each: `ScheduledTasks` ~950 ms to ~460 ms, `TaskInventory` ~1520 ms to ~780 ms, both about 2x. Output verified byte-identical to the old readers by dumping every field of all 262 tasks before and after and diffing. **This removes the need for the D-033 cache decision entirely** rather than answering it, which is the better outcome: two cheap walks beat one cached expensive one, with no staleness to reason about.
  - **A regression the diff caught before it shipped**: the COM object model resolves MUI resource references, the XML does not. Windows' own tasks store their author and description as `$(@%SystemRoot%\system32\foo.dll,-100)`, which the object model returns as "Microsoft Corporation" but the raw XML returns verbatim. The first version of this change would have put DLL paths on screen where publisher names belong, on roughly half of all tasks. `TaskXml` now resolves those through `SHLoadIndirectString` (the documented API for exactly this, cached because the same handful of resource ids repeat across dozens of tasks, falling back to the raw string when a reference cannot be resolved). Only after that did the before/after dumps match. Runtime state (enabled, last run, next run, last result) is not in the definition XML and is still read off the registered task.
- **Never-run tasks no longer claim to have run.** `TaskInventory` guarded its timestamps with `year > 1900`, which let through the Task Scheduler's own "never ran" sentinel (30/11/1999 on this build), so the Scheduled tasks page showed "last ran 30.11.1999 (result 0x41303)" where 0x41303 is literally `SCHED_S_TASK_HAS_NOT_RUN`. Timestamps before 2000 are now treated as the sentinel, since Task Scheduler 2.0 postdates Vista. The `SCHED_S_*` result codes are also successes rather than failures, so the page spells the documented ones out ("still running", "no more runs scheduled") and keeps a raw hex code only for a genuine failure.
- **User-facing text swept for the project's own rules**, which had drifted: four sentence-level em-dashes (Health check's subtitle and empty state, Startup's InfoBar, a Settings dialog), and fourteen curly quotes across four pages' confirmation dialogs (Processes end-task, Services stop/restart/disable, Debloat remove, Tweaks apply). The quotes were rephrased away rather than escaped, per the note in the de-AI pass about `"` breaking string and attribute delimiters. Standalone `—` used as a "no value" placeholder is left alone; that is established prior art here.
- **Twenty-five "thing(s)" template plurals** across the app and CLI replaced with real singular/plural, matching what the rest of the codebase already did. Added `Fmt.S(int)` for the regular cases; irregular ones are written out at the call site.
- **Two layout/display fixes found by reading the rendered pages rather than the code**: the Tweaks profile cards had a fixed 204 px height that silently trimmed the two longest descriptions mid-sentence (Gaming lost "...fewer background interruptions and no constant capture", Potato mode lost its reversibility note), now sized to fit; and `Fmt.Bytes` used `0.#`, which dropped the decimal whenever a value happened to be whole, so a right-aligned column read "377.3 GB / 5.2 GB / 3 GB / 1.1 GB" with one row visibly out of step. One decimal from MB up, none below.
- The Services list stopped repeating the service's short name directly under its display name when the two are identical, which looked like a rendering fault on a good third of rows.
**Status** Active (0.1.15). 148 tests (was 126): `TaskXmlTests` covers every trigger mapping, the logon/boot detection, the COM-handler action case, unparseable input, and the MUI passthrough/fallback.

---

## D-033 — Audit: disk-cleanup scan parallelized; two duplicate-COM-walk costs found and flagged
**Date** 2026-09-05
**Decision** A solo follow-up audit pass (batching/performance, plus a fresh look for missing features, polish, and new ideas), continuing straight on from D-032.
- **`ToolsPage`'s disk-cleanup scan measured its 13 independent cleanup targets (temp folders, caches, logs, dumps) one after another inside a single `Task.Run`.** Same shape as every other fix in D-030 through D-032: no shared state between targets, so they scan in parallel now (`Parallel.ForEach` in place of `foreach`). Measured on the dev machine: 698ms sequential to 377ms concurrent for the same 13 targets and identical sizes/counts.
- **Two real, verified, but *not* fixed this pass — each needs a bigger decision than an audit-pass change:**
  - `DriverInventory.Read()`'s single `Win32_PnPSignedDriver` WMI query measured **~1.0-1.7s** elevated on its own (already flagged in D-032; re-confirmed here). Inherent to the WMI class itself (both `System.Management` and `Microsoft.Management.Infrastructure` are equally slow against it), not a coding bug. A real fix means replacing WMI with SetupAPI/`CM_Get_*` native device enumeration.
  - **`StartupProvider.Enumerate()` (used by the Startup page and `HealthCheck`'s startup check) and `TaskInventory.Enumerate()` (used by the Scheduled tasks page and `HealthCheck`'s tasks check) each do their own independent full recursive Task Scheduler COM walk of the same ~260 tasks** — `StartupProvider` calls `ScheduledTasks.Enumerate()` (filtered to logon/boot triggers) purely to find startup-relevant tasks, while `TaskInventory.Enumerate()` separately walks every task in full detail (and already computes each task's trigger types as part of that walk — including whether it fires "at boot" or "at logon", exactly the information `ScheduledTasks` recomputes from scratch). Measured on the dev machine: `TaskInventory.Enumerate()` ~1.7s, `StartupProvider.Enumerate()` (dominated by its internal `ScheduledTasks.Enumerate()` call) ~1.3s — two near-full-second-plus COM walks of the same tree, on two different call paths, whenever both Startup and Scheduled Tasks data are wanted together (which is exactly what `HealthCheck.ScanAsync` does, in its `CheckStartup` and `CheckScheduledTasks` checks). **Not fixed here** because the honest options both carry real risk for an audit-pass change: (a) have `ScheduledTasks`'s startup-subset filter `TaskInventory`'s already-collected trigger data instead of re-walking, which removes the duplicate work only when both are read through one call path, not when either is used alone (and makes standalone `StartupProvider.Enumerate()` slightly *slower*, since `TaskInventory`'s per-task read does more than `ScheduledTasks`'s filtered one); or (b) a short-TTL shared cache in front of the Task Scheduler walk, which needs a real invalidation story (a user who just toggled a task's enabled state must see that change immediately, not a cached stale one) that is more design than an audit pass should decide unilaterally. Either is a legitimate follow-up; recorded here rather than rushed.
- **Missing/incomplete features, cross-checked against `docs/research/ROADMAP_IDEAS.md`** (nothing here is new — restating what's still open there so it's visible from the decision log too): #6 per-process drill-down parity (handles/modules/threads/token groups, the largest remaining item), #7 memory drill-down (RAMMap-lite), #8 a unified resource timeline correlating CPU/mem/disk/net/GPU with the change log, #9 winget-backed app updates, #11 hardware-aware "Potato mode" auto-suggest (still Effort S, still not built — and now has an obvious home: a `HealthCheck` recommendation rather than a standalone feature, since that page exists now and #11 predates it).
- **Polish observed, not acted on**: nothing rising to the level of a decision-log item this pass — no correctness bugs, no confusing UI states found in the pages read.
**Status** Active (0.1.14). 126 tests (unchanged — the fix has no new pure-logic branch to unit-test; verified by direct before/after timing instead, same method as D-032's `SystemReport`/`EventLogBrowser` fixes).

---

## D-032 — Two-agent audit: SystemReport/EventLogBrowser batching, a real disk-temperature bug
**Date** 2026-09-05
**Decision** Ran two parallel audits (each in its own git worktree, non-overlapping file scopes, merged after independent verification) following up on D-031: one general performance/batching sweep, one specifically hunting for more real temperature data.
- **`SystemReport.BuildMarkdown`'s seven sections now run concurrently** (System/Hardware/Storage/Applied tweaks/Recent changes/Event-log errors/Crashes), same pattern as `HealthCheck.ScanAsync` — each section extracted into its own function, run via `Task.Run`, results stitched back in a **fixed order** (not completion order — a new test, `BuildMarkdown_keeps_sections_in_a_fixed_order_even_though_they_run_concurrently`, pins this down). Measured on the dev machine: ~232ms sequential to ~120ms concurrent. Already always called via `Task.Run` at both its call sites (Settings page, CLI), so this was wasted wall-clock time, not a UI freeze.
- **`EventLogBrowser.Read` and `SystemReport.EventErrors`** each read the Application/System(/Setup) event logs one after another; both now read every log concurrently and merge the per-log results after (safe: every dictionary key is already log-qualified, so two logs' entries can never collide). `EventLogBrowser`: ~90ms to ~55ms. This directly speeds up `HealthCheck.CheckEventLog`, `EventLogPage`, and `powerx events`.
- **`CrashScanner.Scan` was tried the same way and reverted.** WER reads are near-free on the dev machine (a handful of report folders) while the event-log read already dominates, so running them concurrently only added a thread-pool hop with nothing to overlap against (measured slower: ~74ms vs ~54ms sequential). Left sequential with a comment explaining why, so a future pass doesn't retry blindly. This is the useful negative result of the audit: not every "these look independent" pair is worth parallelizing — measure, don't assume.
- **Flagged, not fixed**: `DriverInventory.Read`'s single `Win32_PnPSignedDriver` WMI query measured **~1.0-1.2 seconds** elevated on its own (confirmed via both `Get-CimInstance` and `Get-WmiObject`, so it's inherent to the WMI class, not a coding bug) — almost certainly the long pole inside `HealthCheck.ScanAsync`'s ~1.5s total. A real fix means replacing the query mechanism entirely (SetupAPI/`CM_Get_*` native device enumeration instead of WMI), which is a bigger, riskier rewrite than an audit pass should do opportunistically. Worth a dedicated follow-up.
- **Real bug found and fixed**: `StorageInfo.PhysicalDisks()` matched each disk to its `MSFT_StorageReliabilityCounter` through a `Dictionary<FriendlyName, …>` side table. Two identically-modeled drives (confirmed on the dev machine: two Samsung SSD 990 PRO 4TB NVMe drives) share the same `FriendlyName`, so the second disk's reliability data silently overwrote the first's — both drives showed the same temperature. Fixed by reading each disk's own reliability counters directly off its live WMI association (`disk.GetRelated("MSFT_StorageReliabilityCounter")`) inside the same enumeration loop, instead of joining through a name-keyed table built from a separate query. Verified before (37.0°C twice) and after (44.0°C / 37.0°C, matching a raw WMI probe) via `powerx temps`. This bug predates the Temperatures page — it also silently affected the Health check's disk-health check and the Storage explorer wherever a disk's own temperature was shown next to another with the same model name.
- **`ThermalInfo` gained a second-attempt ACPI source**: `Win32_PerfFormattedData_Counters_ThermalZoneInformation`, a separate WMI provider over the same underlying ACPI thermal-zone data as `MSAcpi_ThermalZoneTemperature` (whole Kelvin, not tenths — confirmed against Microsoft's published counter description), tried only when the primary class returns zero instances. Also empty on the dev machine (confirmed), so this is unverified-but-harmless here; it may catch a machine whose firmware/driver stack populates one provider but not the other. The existing "no CPU/system sensor" messaging is unchanged and still fires when both are empty.
- **Investigated and declined**: `MSFT_StorageReliabilityCounter.TemperatureMax` (returns the UInt8 sentinel `255` on both drives here, not a real threshold, so not shown), battery temperature (`BatteryStatus`/`BatteryTemperature` WMI classes aren't even registered in the CIM schema on this battery-less desktop, so this could not be verified at all and was left out entirely rather than shipped unverified), SATA-specific temperature handling (no SATA drive on the dev machine to verify against; the existing bus-agnostic `MSFT_PhysicalDisk` path is Microsoft's documented unified replacement for raw-SMART parsing, so left as-is on reasoning rather than verified behavior).
- **The `nvidia-smi` question, decided here rather than left to code**: `nvidia-smi.exe` (ships with the NVIDIA driver, not something PowerX installs) works and returns real GPU temperature with no elevation needed — confirmed on the dev machine (39°C, correct). **Declined anyway.** It is mechanically similar to `CommandRunner`'s existing shell-outs to `sfc`/`dism`/`chkdsk`/`powercfg`, but those are in-box Windows tools; `nvidia-smi` is NVIDIA's own vendor tool, functionally equivalent to reaching into NVAPI, which is exactly the line `GpuMetrics`'s doc comment and this log have drawn on purpose more than once. It would also only ever help NVIDIA users: there is no AMD equivalent CLI for consumer/integrated Radeon GPUs on this machine (AMD's `amd-smi` targets Instinct/ROCm datacenter cards). Showing GPU temperature for one vendor and not others needs its own decision if it ever happens, not an audit-pass add. No code for this was added anywhere.
**Status** Active (0.1.13). 126 tests (was 125). Both audits verified independently (own build+test+elevated-CLI runs) before merging, on top of each sub-agent's own verification.

---

## D-031 — Multi-GPU breakdown, network adapter enable/disable, Temperatures page, parallel health scan
**Date** 2026-09-05
**Decision** Four items from a follow-up conversation about the Network/GPU pages and general responsiveness.
- **GPU page now shows every real adapter, not just one blended reading.** `GpuMetricsProvider` previously summed `\GPU Engine` counter values across every adapter by engine type alone, discarding the LUID embedded in each instance name (`…luid_0xHHHHHHHH_0xLLLLLLLL…`) — on a machine with an integrated and a discrete GPU, both cards' usage silently blended into one number, and the static "Adapter" spec card only ever named the highest-VRAM card. Fixed by parsing each counter instance's LUID (`GpuMetricsProvider.ParseLuid`, unit-tested against real captured instance names) and grouping by adapter. Adapter identity/VRAM comes from DXGI (`Interop/Dxgi.cs`, `IDXGIFactory1::EnumAdapters1` + `IDXGIAdapter1::GetDesc1`) rather than WMI's `Win32_VideoController`, which has no LUID and whose `AdapterRAM` saturates at 4 GB on anything with more VRAM (the previous registry-`qwMemorySize` workaround for that is no longer needed). Software/remote adapters (DXGI's own `Flags`) and virtual-adapter LUID duplicates of the same physical card (seen in testing behind a VR compositor driver) are filtered out. GPU page gained an adapter picker (Combined / each GPU by name, defaulting to the highest-VRAM card, matching what the page always showed before this existed) plus an always-visible per-GPU card row. `TelemetryHub` keeps one history ring per adapter LUID.
- **Network page can now enable/disable an adapter.** `NetworkAdapterControl` (`Telemetry/`) reads and toggles `InterfaceAdminStatus` via `MSFT_NetAdapter` (`root\StandardCimv2`) — the same class `Enable-NetAdapter`/`Disable-NetAdapter` use. Deliberately **not** `System.Management` (classic WMI): querying `MSFT_NetAdapter` through it silently returns the base `CIM_NetworkPort` shape with none of this class's own properties populated (no error — confirmed by direct comparison against `Get-NetAdapter`'s real values), because it is a native CIM/MI class and the legacy DCOM WMI bridge does not fully realize it. Needed the `Microsoft.Management.Infrastructure` package (the same client `Get-CimInstance`/`Invoke-CimMethod` use) instead. Shown as a separate "Network adapters" list sourced from this class rather than added to the live-throughput interface cards, because an administratively-disabled adapter disappears entirely from `NetworkInterface.GetAllNetworkInterfaces()` (confirmed empirically) — putting the toggle there would strand a disabled adapter with no way back from the same page. Disabling asks for confirmation; enabling does not.
- **New Temperatures page** (`ThermalInfo`, Core) — ACPI thermal zones (`MSAcpi_ThermalZoneTemperature`, `root\WMI`) and per-disk sensors (already read by `StorageInfo.PhysicalDisks`). On most desktops the ACPI class reports no instances at all (motherboard-firmware-dependent, confirmed on the dev machine); CPU and GPU temperature are not exposed by any in-box Windows API at all, and — same reasoning as GPU engine/clock data (see the `GpuMetrics` doc comment) — PowerX does not reach for a vendor SDK (NVAPI, ADL) or a kernel driver to get them, so the page says so plainly instead of showing nothing unexplained. `powerx temps`.
- **`HealthCheck.ScanAsync`'s eleven checks now run concurrently** instead of one after another — they share no state (each returns its own list; a "Safe" wrapper still isolates one check's exception from the rest). Measured on the dev machine: 4.2s sequential → 1.5s concurrent for the same 7 findings/score. This was the first fix this pass looked for after 0.1.11's "why does X take a bit" audit turned up a real one; the same shape (several independent slow calls made one after another for no dependency reason) is worth checking for again in `SystemReport.BuildMarkdown`, which was not changed this pass because it is already off the UI thread everywhere it is called from and so does not have the freeze problem, only a slower-than-it-needs-to-be one.
**Status** Active (0.1.12). 125 tests (was 119). Verified live against real hardware: a dev machine with an NVIDIA RTX 5080 and an AMD integrated GPU, and a network adapter set with a mix of enabled/disabled entries.

---

## D-030 — Audit: network throttled to half rate, Health check froze the UI
**Date** 2026-09-04
**Decision** Two fixes prompted by a report that the Monitor pages, network in particular, "take a bit to show something".
- **`TelemetryHub` sampled network on every other tick** (`_tick % 2 == 0`), a P2 fix from an earlier audit pass meant to save the ~10-20 ms `NetworkInterface.GetAllNetworkInterfaces()` costs. That sampling already runs entirely on the background loop thread, never the UI thread, so the saving bought nothing visible and cost real responsiveness: the Network page's down/up rate stuck at its old value for a full extra second between updates, and read blank for up to 2 seconds after the app opened (nothing to show until the first network sample landed). Reverted to sampling network every tick like CPU/memory/GPU; `Commit` and `SampleOnce` simplified now that a network sample is always present.
- **`HealthCheck.ScanAsync` ran fully synchronously** — fourteen checks including a `powercfg /batteryreport` process spawn, WMI, COM firewall/task enumeration, and a 7-day event-log read — with no `Task.Run` anywhere in the non-`deep` path. `async Task<HealthReport>` with no `await` reached before the checks run just executes them on the caller's thread, and the Health check page calls it directly from `OnNavigatedTo`/a button click, so opening the page (it also auto-scans on first load) froze the whole app for a second or more. Fixed by wrapping the check batch in `await Task.Run(...)` inside `HealthCheck.ScanAsync` itself, so every caller (the page and `powerx doctor`) benefits without having to remember to offload it.
**Status** Active (0.1.11). Verified: build clean, 119 tests, elevated smoke launch on the Network page. No behaviour change to what is reported, only when and how fast.

---

## D-029 — Health check, broken-startup cleanup, "explain this process", CSV export
**Date** 2026-09-04
**Decision** 0.1.10, four features that round off the recent inventory work.
- **Health check** (new page, nav right under Home). `HealthCheck.ScanAsync(deep)` runs fourteen checks against providers PowerX already had — pending restart, antivirus status, firewall profile/rules, disk space and health, broken startup entries, boot degradation, enabled telemetry tasks, driver age, battery wear, event-log criticals, recent crashes, unapplied recommended tweaks — and turns them into one prioritised list (High/Medium/Low), each item pointing at the page that handles it. It changes nothing itself. `deep` additionally runs the WinSxS analysis (slow, off by default). A 0-100 score is cosmetic, not a target to chase. `powerx doctor [--deep]`.
- **Broken startup entries**. `StartupProvider` now flags a Run/RunMachine entry as `Broken` when its command names a specific path (drive letter or UNC) that does not exist — almost always left behind by an uninstalled app. `CanRemove`/`Remove` now cover this case too (previously RunOnce only); `Remove` was generalised to operate on either the Run or RunOnce key and stash the backup under a key-qualified name. A bare command name PowerX did not resolve (e.g. `rundll32.exe`) is deliberately *not* flagged — no evidence it is actually broken.
- **"Explain this process"**. `ProcessKnowledge.Explain(name, path, company)` — ~45 curated notes for common Windows/third-party processes, a Microsoft-signed-and-in-System32 heuristic for the rest, and an honest "not in the list, check its hash" for anything else. Shown as the first row of the Process inspector's Overview tab. Never a verdict on a specific running instance — only what the name normally means.
- **CSV export**. A shared `Services.CsvExport` helper and an "Export CSV" button on Drivers, Firewall, Scheduled tasks and Event log.
**Status** Active (0.1.10). 119 tests.

## D-028 — Scheduled-tasks curator, drivers, firewall viewer, event log, config export, per-process net, delayed startup
**Date** 2026-09-04
**Decision** 0.1.7, seven features. Six read-only, one (config import) applies tweaks behind a preview.
- **Scheduled tasks** page (`TaskInventory` + `ScheduledTaskCatalog`, ~40 curated stances matched by path substring: Telemetry / Optional / KeepSystem / Unreviewed). Toggling reuses `ScheduledTasks.SetEnabled` (reversible, never deletes). KeepSystem tasks can't be toggled. `powerx tasks`.
- **Drivers** page (`DriverInventory`, `Win32_PnPSignedDriver`). Flags drivers ≥3y (`Old`) / ≥5y (`VeryOld`) and unsigned; Microsoft inbox drivers are never flagged (deliberately old). Never installs anything. `powerx drivers`.
- **Firewall** page (`FirewallRules`, `HNetCfg.FwPolicy2` COM, **read-only**). Profile on/off per profile + all rules, with a `WorthReviewing` flag for an enabled inbound-allow rule that opens a port for any program on the public profile and has no owner SID (i.e. an admin-punched hole, not a Store-app rule). `powerx firewall`.
- **Event log** page (`EventLogBrowser`, `EventLogReader` over Application/System/Setup, grouped by source+id, ~25 hand-written plain-language notes for common ids). `powerx events`.
- **Config export/import** (`ConfigBundleService`, Settings card). Exports applied tweak ids as `powerx.config/1` JSON (no machine detail); import shows a per-item plan and applies the tweak half via `ApplyMany` behind a confirm. `powerx config export|import [--apply]`.
- **Per-process network** card on the Network page (`NetworkUsageEtw`). Private ETW real-time session on `Microsoft-Windows-Kernel-Network` via the `Microsoft.Diagnostics.Tracing.TraceEvent` package (new dep — the hand-rolled `EVENT_TRACE_LOGFILEW` marshalling was too crash-prone to ship untested; DIA/symbol/ETL-merge native extras are trimmed from publish). Needs elevation; card hidden if the session can't start. Page-local lifecycle.
- **Delayed startup**: the Startup page `…` menu on an eligible Run entry offers "Delay after sign-in" (30s–3min). `StartupDelay` creates a `\PowerX\Delayed - <name>` scheduled task with a delayed logon trigger and disables the original entry; undo removes the task and re-enables.
**Nav** now 22 items: Firewall under Monitor; Scheduled tasks + Drivers under Software; Event log under Optimize & fix.
**Status** Active (0.1.7). 112 tests.
**0.1.8** Storage explorer streams results per folder instead of measuring the whole tree before drawing anything; default root is the user profile.
**0.1.9** Fixed the per-process network card, which had never actually worked: `NetworkUsageEtw` was reading the PID and byte count via `TraceEvent.ProcessID`/`PayloadByName`, neither of which resolves for `Microsoft-Windows-Kernel-Network`'s send/recv events (ProcessID is the kernel logging context, almost always 4; the provider's manifest fields do not surface through the generic parser). Fixed to read both as the first two UInt32 fields of the raw event payload; verified against live traffic. Also: TaskInventory/StartupDelay/FirewallRules release the COM collection objects they enumerate, and a delayed-startup logon trigger is scoped to its own user.

## D-027 — Config-drift snapshots, storage explorer, battery, pending-reboot, WinSxS
**Date** 2026-09-04
**Decision** 0.1.5, four read-only features plus an audit pass.
- **`SystemSnapshot`** (Core): a daily background JSON snapshot of startup entries, scheduled tasks, auto-start services, installed programs, `Win32_PnPSignedDriver` drivers and applied tweaks under `%LOCALAPPDATA%\PowerX\snapshots` (keep 40, prune oldest). `Diff(from, to)` → added/removed/changed. New **"What changed"** page (nav, above Change history — which stays PowerX's own action log) with two snapshot pickers; `powerx changes [--snapshot]`. Nothing leaves the machine.
- **`FolderSizer`** (Core): sizes the immediate children of a folder, sub-folders measured recursively in parallel, `AttributesToSkip = ReparsePoint` so junctions/symlinks aren't followed or double-counted. New **"Storage explorer"** page (nav) with drill-down; `powerx storage <path>`.
- **`PendingReboot`** (Core): reads the documented CBS / Windows Update / `PendingFileRenameOperations` / computer-rename keys and says *why* a restart is owed. Tools page InfoBar; `powerx reboot`.
- **`ComponentStore`** (Core): `DISM /Online /Cleanup-Image /AnalyzeComponentStore` parse + `/StartComponentCleanup` (never `/ResetBase` — that permanently blocks uninstalling updates). Tools card.
- **`BatteryHealth`** (Core): wear %, cycle count and runtime from `powercfg /batteryreport /xml` + live state from `GetSystemPowerStatus`. Tools card, hidden on desktops; `powerx battery`.
- Startup boot card gained a 12-boot trend sparkline (`BootTimeline.Recent`).
- New `Interop/ShellLink` (`IShellLinkW`) so Startup-folder `.lnk` entries resolve to a target, publisher and boot-impact match.
**Audit pass (same release):** `UpdateInstaller.Launch` re-hashes the MSI against the manifest SHA-256 immediately before running it (closes the verified→executed gap for a file in a user-writable folder). `StartupProvider.ResolveExe` uses the `.exe`-boundary splitter for unquoted spaced paths. `HashLookup` never flags a falsy `KnownMalicious`. `SystemReport` scrubs the user/machine name on whole-word boundaries. `HashLookup` reuses one static `HttpClient`. `Defender` sorts Platform folders by parsed `Version`. `ReverseDns` skips IPv6 ULA + multicast. `NetworkPage` refreshes the interface throughput line in place. `ProcessesPage.Report` can't crash on a double dialog. CA1001 suppressed with a note. `Fmt.Rate` prints `0/s` not an em dash.
**Status** Active (0.1.5; hardened 0.1.6). 97 tests.

## D-026 — Startup impact from the Diagnostics-Performance log; audit fixes
**Date** 2026-09-04
**Decision** 0.1.4. `BootPerformance` (Core) reads `Microsoft-Windows-Diagnostics-Performance/Operational` events 100 (boot total, main-path time, degradation flag) and 101/102/103 (slow app/driver/service, with the added milliseconds). That log needs elevation to read; without it the result is empty, never an exception. The Startup page shows a boot-time card and a High/Medium/Low impact chip on matched entries. This is exactly Task Manager's "Startup impact" data source; PowerX shows the real numbers where Windows recorded them and says nothing where it did not (no fabricated per-app score).
**Audit pass fixes (same release):** `ReverseDns` now records that an address was *attempted* so a name with no PTR record is not re-queried on every 3-second refresh. `SystemReport` dropped a lookahead-heavy "serial" regex (ReDoS risk, and it scrubbed nothing the report actually emits) and put a 250 ms timeout on the remaining scrubs. A shared `Clip.SetText` retries the clipboard and never lets a transient `COMException` surface. `SecurityPage` guards every post-await UI write with `_onPage`. Small dead-code and disposal cleanups in `HashLookup`, `Defender`, `NetworkPage`.
**Status** Active (0.1.4). 83 tests.

## D-025 — Security page: surface Defender, never be the antivirus
**Date** 2026-09-03
**Decision** A "Security" page (nav, under Optimize & fix) + `powerx security` / `powerx hash`. It does three things and refuses to do more:
1. **Defender status** via its WMI provider (`root\Microsoft\Windows\Defender`, `MSFT_MpComputerStatus` + `MSFT_MpPreference`): running mode (Normal / Passive / EDR), real-time / cloud / behavior / tamper / network protection, PUA setting, definition version + age, last scan times, exclusion count. A red bar when there is no active real-time AV at all (`DefenderStatus.Unprotected`).
2. **Threat history** via `MSFT_MpThreat` + `MSFT_MpThreatDetection` joined on `ThreatID`: what Defender has already caught (name, severity, date, state, the file). Read what Windows recorded, same pattern as crash insights.
3. **Scan**: launches `MpCmdRun.exe -Scan -ScanType 1|2` (resolved from Program Files or the versioned Platform folder), streams output, cancel kills it + `-CancelScan`.
4. **Hash check** (`HashLookup`): SHA-256 of a file looked up against **CIRCL hashlookup** (`hashlookup.circl.lu`, free, open, no key, ~40B known files from NSRL and clean-software sources). Reports "known good (trust N/100)", "low trust", "known malicious" (`KnownMalicious` field), or "not catalogued, which proves nothing". Only the hash leaves the machine, over HTTPS, on an explicit click; results cached.
**Why** People asked for "malware scanning". A half-working AV that users trust *instead of* Defender is actively harmful, so PowerX will not build one: no signatures, no quarantine, no "you are clean" all-clear, no auto-removal. What is safe and useful is showing the protection that is already there, what it caught, and an open second-opinion hash lookup. VirusTotal / MalwareBazaar were considered but both now need an API key; CIRCL needs none. The "suspicious indicator" heuristic scan (Autoruns-style) was scoped out for now to avoid the app making accusations.
**Status** Active (0.1.2). `powerx help` markup-escape bug fixed along the way (a `[--flag]` in a description crashed Spectre). +6 tests.
**0.1.3** the "Check a file" Browse button used WinUI `FileOpenPicker`, which silently does nothing in an unpackaged elevated app. Replaced with the classic `GetOpenFileNameW` (comdlg32) in `App/Services/NativeFileDialog.cs`. The COMDLG filter is a double-null-terminated multi-string, so it is built by hand rather than left to the `LPWStr` marshaller.

## D-024 — `powerx report` and network deep-dive: read-only, redacted by default, no automatic lookups
**Date** 2026-09-03
**Decision** Two "Understand" features shipped in 0.1.1.
`SystemReport.BuildMarkdown(ReportOptions)` collects OS, hardware, storage/SMART, applied tweaks (with dates from the change log), recent change history, an event-log error summary (Application + System, Level 1-2, grouped by source+id) and a crash summary (via `CrashScanner`). **Redaction is on by default**: user name, machine name, MAC addresses and serial-looking strings are scrubbed from the final text. Every section is best-effort — a section that fails says so instead of failing the report. Surfaces: `powerx report [--out PATH] [--no-redact] [--print]` and a Settings button that shows the full text in a dialog before it is saved.
Network page: a **Listening ports** view (port, process, bound address, and whether it is reachable from the network — bound to something other than loopback), a connection-state summary, **opt-in reverse DNS** (`ReverseDns`, only after the user turns "Resolve names" on, cached, public routable addresses only — never private/loopback/link-local, never automatic), and a copy-to-clipboard for the connection list. `NetworkConnection` gained structured `LocalAddress`/`LocalPort`/`RemoteAddress`/`RemotePort`/`IsListening`/`Exposed`.
**Why** The support bundle is the highest-value item for the "Understand" pillar and for the project's own bug reports, but a report that leaks identifiers is worse than none. Reverse DNS answers "what is this program talking to", but doing it automatically would be a passive data-exfil pattern and generate constant DNS traffic. Same stance as D-017 (updater) and D-022 (crash insights): read what is there, never phone out without consent.
**Status** Active (0.1.1). 68 tests.

## D-023 — Distribution: a WiX MSI installer is the primary channel; portable exe secondary
**Date** 2026-09-03
**Decision** The main way to get PowerX is **`PowerX-Setup-<ver>-win-x64.msi`** (WiX 5, `installer/PowerX.wxs`, built by `installer/build.ps1`). One 53 MB file → per-machine install to `Program Files\PowerX`, a Start-menu shortcut and a desktop shortcut, Add/Remove Programs entry, in-place major upgrade (shared `UpgradeCode`), clean uninstall. The WinUI app stays **unpackaged and unchanged** — the MSI only lays down the self-contained publish folder (with the bundled VC++ runtime). WiX 5 (not 7 — v7 needs the paid OSMF EULA) as a `dotnet tool`, build-time only. A single-file self-contained `PowerX.exe` remains available as a no-install portable option but is not the recommended one (slow first launch, AV false positives).
**Why** The 500-file self-contained folder is the correct WinUI 3 unpackaged layout but reads as junk to users. MSIX would mean re-architecting storage/`ms-appx`/elevation. An MSI is one file, standard, reproducible in CI, and needs no app changes.
**Status** Active. Not code-signed yet → SmartScreen "unknown publisher". Elevated end-to-end install verified only by payload inspection + running the app from the extracted layout (the CI/dev shell can't elevate).

## D-022 — Crash insights: read what Windows recorded, never analyse dumps with a debugger
**Date** 2026-09-03
**Decision** `PowerX.Core/Diagnostics/Crash` reads the WER `Report.wer` store, the Application + System event logs (1000/1001/1002/1026, WER-SystemErrorReporting 1001, EventLog 6008), `Win32_ReliabilityRecords` (deferred), and — only when the user ticks the box, only elevated — the *metadata* streams of a user-mode minidump (`MinidumpReader`: header + directory + SystemInfo/ModuleList/Exception, every RVA bounds-checked, no memory streams, no pointer-following). It does **not** download debugging symbols, load a dump into `dbgeng`/`dbghelp`, or upload anything. `CrashScanner` produces `CrashInsight` records that keep *observed facts* separate from *likely causes*, tag a `CrashConfidence` (Insufficient/Low/Moderate/High), and list *what's missing* — it says "insufficient evidence", it does not guess. `BugcheckCatalog` is ~24 hand-curated stop codes. Kernel dumps are never parsed (needs a debugger engine + symbols). New first-party dependency `System.Diagnostics.EventLog`. Surfaces: `powerx crashes` and a "Crash insights" page under Optimize & fix.
**Why** The evidence Windows already keeps answers most "why did it crash" questions without symbols or a debugger. Doing more would mean a large dependency, a security surface (`dbgeng` loads plugins), and a symbol-server EULA — for diminishing returns. Design investigation: `docs/research/CRASH_DIAGNOSTICS.md`.
**Status** Active (v1). Fast-follow: minidump `ModuleList` fault attribution in the default (non-elevated) path where the dump is user-readable; `Win32_ReliabilityRecords` timeline.

## D-021 — Portable distribution: self-contained folder build, VC++ runtime bundled
**Date** 2026-09-03
**Decision** The "send a friend" build is `dotnet publish -c Release -r win-x64 --self-contained -p:WindowsAppSDKSelfContained=true -p:WindowsPackageType=None` — a **folder** (not single-file). An `IncludeVcRuntime` MSBuild target copies `vcruntime140*`/`msvcp140*`/`concrt140` next to the exe from the VS redist dir (System32 fallback). Zipped inside one `PowerX/` folder with a `READ ME FIRST.txt`. Not code-signed yet (SmartScreen "Run anyway").
**Why** A self-contained WinUI 3 publish does **not** include the VC++ 2015-2022 runtime that native `Microsoft.UI.Xaml.dll` links against; on a clean PC the app dies silently during MainWindow XAML load. Single-file publish *works* but is fragile across machines (extraction to `%TEMP%\.net`, AV interference) — a friend's first report was exactly this failure mode. The 500-file folder is uglier but reliable, and the user only ever double-clicks one exe.
**Status** Active. `src/PowerX.App/PowerX.App.csproj` `IncludeVcRuntime` target. Revisit when the app is code-signed and an installer exists.

## D-020 — RunOnce startup entries: never a fake toggle
**Date** 2026-09-03
**Decision** `StartupProvider.SetEnabled` refuses RunOnce entries (returns a failure explaining they run once at next sign-in and aren't governed by `StartupApproved`); `CanToggle()` lets the UI disable the switch. `Remove(entry)` / `CanRemove(entry)` deletes a RunOnce value (stashing name+value+hive to `HKCU\SOFTWARE\PowerX\RemovedRunOnce` for manual recovery) — surfaced as a confirm-gated "Remove entry" in the Startup page's … menu.
**Why** Windows ignores `StartupApproved\Run` for `RunOnce`, so the previous code wrote a "disabled" marker that did nothing while the UI claimed success — a fake-success violation of the honesty rules. Deleting the value is the only real way to stop it; the backup keeps it recoverable.
**Status** Active.

## D-019 — Theme options: window material + accent, no UI-density toggle (yet)
**Date** 2026-09-02
**Decision** Settings ▸ Appearance offers theme (System/Light/Dark), **window material** (Mica / Acrylic / None-solid) and an **accent colour** from 8 presets. Material applies live via `Window.SystemBackdrop`; when "None", `ApplyBackdrop` paints the root panel with an opaque theme brush so the content area isn't left unpainted. Accent (`Services/AccentTheme`) derives the six `SystemAccentColor{Light,Dark}{1..3}` shades the way Windows does (same hue and saturation, HSL lightness stepped; `Core/Appearance/AccentPalette`, fitted to Windows' own shades of #0078D4), writes them as the app's colour resources, and also sets the colour of every accent brush XamlControlsResources already created (`AccentFillColor*Brush`, `AccentTextFillColor*Brush`, `SystemControl*Accent*Brush`, the accent acrylics, the focused text box line) in place, in both the dark and light theme dictionaries. That in-place write is what makes a change in Settings instant: those brushes are built once and every control style reaches them through StaticResource aliases (ToggleSwitchFillOn, AccentButtonBackground, NavigationViewSelectionIndicatorForeground...), so replacing the colour resources and flipping the theme (the 0.1.29 attempt) never recoloured them. "System" writes Windows' own accent shades (`UISettings`) and follows `UISettings.ColorValuesChanged`. No compact/comfortable density toggle — WinUI 3 has no supported compact metrics and hand-scaling every control is fragile.
**Why** Material + accent are the high-impact, low-risk parts of "theming". Density is deferred until there's a supported mechanism.
**Status** Active. `AppSettings.Backdrop` / `.Accent`.

## D-018 — Optimization profiles are visible tweak sets, never hidden scripts
**Date** 2026-09-02
**Decision** `OptimizationProfile` is `(Id, Name, Description, Tone, TweakIds[])`. Built-ins: `recommended`, `privacy`, `lowspec` ("Potato mode"), `gaming`, `restore` (empty list — special-cased to revert everything currently applied). Applying one always shows a preview diff (what will change vs. the live machine state), offers an optional restore point, then runs `TweakEngine.ApplyMany` as one transaction. A test asserts every referenced tweak resolves and is not `SecurityTradeoff`/`Destructive`, so no profile can ever weaken a security boundary. Same model drives `powerx profile list|show|apply`.
**Why** Prompt §§ safety: detect→show→apply→verify→log→undo. A profile is a convenience, not a black box; the user sees and confirms every change.
**Status** Active. `src/PowerX.Core/Tweaks/OptimizationProfile.cs`.

## D-017 — Update check: a version.json in the repo, no auto-download
**Date** 2026-09-02
**Decision** `version.json` at the repo root holds `{version, published, notes, url, minimumWindowsBuild, installerUrl, installerSha256, installerBytes}`. `UpdateChecker` fetches it from `raw.githubusercontent.com/Nowalski/Power-X/main/version.json`, compares to the running assembly version, and surfaces the result — a dismissible `InfoBar` in the app, `powerx update` in the CLI. Auto-check is once/day, opt-out in Settings, dismissed version not re-nagged.
**Updated (D-023):** when the manifest carries a hash-pinned installer (`installerUrl` on `github.com`/`objects.githubusercontent.com` over HTTPS, a 64-hex `installerSha256`, a positive `installerBytes`), the app offers **Download & install** — `UpdateInstaller` downloads to `%LOCALAPPDATA%\PowerX\update`, verifies size + SHA-256, refuses to run on any mismatch, then launches `msiexec /i` (self-elevating in-place upgrade) and exits. CLI: `powerx update --download`. Without those fields it still just opens the releases page. This is not "download a mystery binary" — the URL host is allow-listed, the hash is pinned in a manifest served over HTTPS from the project's own repo.
**Why** A passive link is safe but the folder-vs-MSI switch (D-023) made a proper in-app updater worth the small, well-bounded surface: allow-listed host + pinned hash + explicit user consent + verify-before-run.
**Status** Active. The check 404s until `version.json` lands on `main`; installer fields are empty until the first tagged release.

## D-015 — Registry-tweak "absent value" means default, not "Custom"
**Date** 2026-09-02
**Decision** `RegistryTweakOperation.Detect` treats a missing registry value as matching the Windows default (unless the tweak's *applied* state is itself "value absent"). Previously an absent value matched neither the concrete `AppliedValue` nor the concrete `DefaultValue` and reported `Custom`, which the UI left un-togglable.
**Why** Most Windows toggles ship with the value absent; the old behaviour made ~half the catalog appear stuck.
**Status** Active. Multi-value tweaks can still legitimately be `Custom` when partially set.

## D-016 — Debloat removes for all users + deprovisions (we run elevated)
**Decision** Curated non-`KeepSystem` entries use `RemovePackageAsync(RemoveForAllUsers)` + `DeprovisionPackageForAllUsersAsync`. Un-catalogued packages fall back to the system-signature gate. A small `KeepSystem` list (Store, Security, shell frameworks, Terminal/Notepad/Paint/Snipping) is never removable.
**Why** Inbox consumer apps are system-signed; per-user removal alone left them greyed out and they'd return. This is the DISM-equivalent path, done safely per-package with confirmation.
**Status** Active.

## D-014 — App runs elevated (manifest `requireAdministrator`)
**Date** 2026-09-02
**Decision** `app.manifest` requests `requireAdministrator`. PowerX manages system state (process control, services, HKLM tweaks) — a split broker is still the long-term goal (D-ARCH) but until it exists the app runs elevated so every feature works. Every launch shows one UAC prompt.
**Status** Active. `ProcessActions` / `QuickActions` still surface access-denied gracefully for protected processes.

## D-013 — Migrated to .NET 10 (SDK 10.0.400) once installed on the build host
**Date** 2026-09-02
**Decision** All projects target `net10.0-windows` (`net10.0-windows10.0.19041.0` for `PowerX.App`); `Microsoft.Extensions.*` → 10.0.0; `Microsoft.WindowsAppSDK` → 1.8.250907003. `global.json` pins 10.0.400 with `rollForward: latestFeature`.
**Why** D-004 always planned this; .NET 10 is the intended target from the brief (§35). Build + 14 tests + WinUI x64 Release all green on 10.
**Note for local dev:** the machine also has an SDK-less `C:\Program Files (x86)\dotnet` that can win PATH order and produce "No .NET SDKs were found". Put `C:\Program Files\dotnet` first on PATH (or remove the x86 entry).
**Status** Active.

## D-012 — WinUI 3 app builds unpackaged via `dotnet build` (no VS, no workload)
**Date** 2026-09-02
**Decision** `PowerX.App` targets `net9.0-windows10.0.19041.0`, `WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`, `Platforms=x64;arm64`. It restores and builds green on this host with only the .NET 9 SDK — the WindowsAppSDK NuGet carries its own XAML compiler.
**Consequence** `PowerX.App` is **not** in `PowerX.sln` (the solution stays AnyCPU for Core/CLI/Tests). CI builds it as a separate `-p:Platform=x64` step. INPC rows are hand-rolled (the CommunityToolkit source-gen for partial properties didn't emit under this SDK; plain `[ObservableProperty]` fields warn MVVMTK0045 for WinRT marshalling, so we dropped the dependency).
**Status** Active. App builds with 0 warnings. Runtime visual QA still pending a desktop session.

## D-011 — CLI ships first, WinUI shell scaffolded alongside
**Date** 2026-09-02
**Decision** Milestone 1 delivers a working `PowerX.Core` + `powerx` CLI on real Windows telemetry, with the WinUI 3 app added as a scaffold that consumes the same Core services.
**Why** The build host has the .NET 9 SDK but no Visual Studio and no interactive desktop session, so a GUI cannot be visually QA'd here. The Core/CLI slice is fully buildable, testable and runnable now; it also satisfies the prompt's rule that GUI and CLI call the same underlying functionality. GUI polish happens on a machine where it can be seen.
**Status** Active. Core + CLI build green, 11 tests pass, `powerx status/process/tweak/scan/history` verified against live data.

## D-010 — Tweak state model: Default / Applied / Custom / NotApplicable / Unknown
**Decision** Detection compares the live registry value against both the shipped Windows default and our desired value. Anything else is `Custom` (do not silently overwrite).
**Why** Users and other tools also change these keys. Reporting `Custom` honestly and requiring an explicit apply is safer than assuming.
**Status** Implemented in `RegistryTweakOperation`.

## D-009 — Every mutation goes through `TweakEngine.Execute` and is logged
**Decision** No registry writes in UI/CLI handlers. `Execute` does detect → privilege check → build check → apply → verify → append `ChangeRecord` to `%LOCALAPPDATA%\PowerX\change-history.jsonl`.
**Why** Enables undo, history timeline, CLI parity, dry-run, and testability. Single audited path.
**Status** Implemented.

## D-008 — Providers return `ProviderResult<T>` with an explicit quality signal
**Decision** `Reliable` / `Approximate` / `Unavailable`. Consumers must render "unavailable", never fabricate `0`.
**Why** Prompt §58/§10 — no fake `0°C`, no fake precision.
**Status** Implemented for CPU and memory.

## D-007 — Process enumeration via a single `NtQuerySystemInformation(SystemProcessInformation)`
**Decision** One syscall per refresh, delta-based CPU% and I/O rate against the previous snapshot, rather than per-process Win32 handles.
**Why** This is how Task-Manager-class tools stay cheap under process storms (prompt §38). Opening thousands of handles per second does not scale.
**Trade-off** Struct layout is community-documented, not fully in `winternl.h`. Guarded by tests that assert the current process is found and all values are in range. Per-process image path / signature / user need a follow-up handle and are resolved lazily.
**Status** Implemented; 4 telemetry tests green.

## D-006 — CPU%: `GetSystemTimes` for total, `NtQuerySystemInformation(ProcessorPerformance)` for per-core
**Why** Documented, cheap, no PDH/WMI dependency or counter-corruption risk. PDH stays available as a later provider for counters these APIs don't expose.
**Status** Implemented.

## D-005 — Central package management + `Directory.Build.props`; pin SDK via `global.json`
**Status** Done. SDK 9.0.200.

## D-004 — Language/runtime: C# on .NET (now .NET 10 — see D-013)
**Why** `net10.0-windows` gives full Win32/registry access and source-generated P/Invoke (`LibraryImport`) with zero extra packages. No native C++/Rust component until profiling justifies one (prompt §35).
**Status** Superseded by D-013.

## D-003 — Hand-written `LibraryImport` P/Invoke, not CsWin32 (for now)
**Why** Keeps the interop surface tiny, readable and reviewable (prompt §64 "no unexplained constants"). CsWin32 can be introduced if the surface grows large.
**Status** Active. See `src/PowerX.Core/Interop/`.

## D-002 — License: MIT for our code (pending final confirmation), with a hard rule against importing GPL/restricted code
**Why** Maximises reuse and contribution. Winhance's no-compete clause and GPL projects mean we study behaviour/UX only and reimplement from Microsoft docs. See `docs/research/LICENSE_REVIEW.md`.
**Status** Proposed — needs sign-off before first tagged release.

## D-001 — Product framing: "Windows Control Center", not "debloater"
**Why** Prompt §7. Monitor / Diagnose / Optimize / Configure / Clean / Repair / Manage / Understand. The tool must be useful to someone who never debloats.
**Status** Active — drives the information architecture in `docs/PRODUCT_SPEC.md`.
