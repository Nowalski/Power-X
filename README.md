<p align="center">
  <img src=".github/banner.png" alt="PowerX - Windows Control Center" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/Nowalski/Power-X/releases/latest"><img src="https://img.shields.io/github/v/release/Nowalski/Power-X?sort=semver&label=release&color=1f6ff2" alt="Latest release" /></a>
  <a href="https://github.com/Nowalski/Power-X/releases"><img src="https://img.shields.io/github/downloads/Nowalski/Power-X/total?label=downloads&color=1f6ff2" alt="Downloads" /></a>
  <a href="https://github.com/Nowalski/Power-X/actions/workflows/ci.yml"><img src="https://github.com/Nowalski/Power-X/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Nowalski/Power-X?color=1f6ff2" alt="MIT licence" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6" alt="Windows 10 and 11" />
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10" />
</p>

<p align="center">
  <b><a href="https://github.com/Nowalski/Power-X/releases/latest">Download</a></b> &nbsp;&middot;&nbsp;
  <a href="https://nowalski.github.io/Power-X/">Website</a> &nbsp;&middot;&nbsp;
  <a href="https://github.com/Nowalski/Power-X/releases">What's new</a> &nbsp;&middot;&nbsp;
  <a href="docs/PRODUCT_SPEC.md">Product spec</a> &nbsp;&middot;&nbsp;
  <a href="docs/DECISIONS.md">Decisions</a>
</p>

---

**PowerX** is a native Windows control center: Task Manager, System Informer, Autoruns, a debloater and a tweak engine, unified into one WinUI 3 app. It treats deep system monitoring, *safe* configuration, and premium Windows-native design as equally important, and stays useful even if you never remove a single app.

> **Status: 0.1.37, an early milestone build.** Working today on real Windows data: `PowerX.Core` (telemetry, a declarative tweak engine, debloat / startup / services inventories, cleanup and repair engines, crash insights, reliability history, a system report, an append-only change history), the `powerx` CLI, and a WinUI 3 desktop app with live dashboards, one-click **profiles**, a network view with listening ports, a Security page and a diagnostics runner. Version 0.1.37 is a bug-fix and polish release: figures start over after sleep, failed readings say so instead of looking like good news, the dark theme has readable status colours and every page has the same width. Version 0.1.36 adds a live Disk page, GPU use per process, a process map, "what was busy then?" on the charts, a search for what is using a file, and a new look with one colour per resource. Version 0.1.35 fixes about 80 bugs found in a full review, two of them about files Cleanup could delete, and adds Back and Forward, a readout on the charts and Undo in Change history. Version 0.1.34 is a bug-fix and polish release: about 60 fixes across cleanup, storage, elevated launches and system readings, and a second look at every page. Version 0.1.33 rebuilt the Storage explorer (a fast whole-drive scan from the NTFS Master File Table, otherwise one parallel scan browsed instantly from memory, a treemap, largest files, file types, old files, duplicates, size on disk, OneDrive measured without downloading, Send to Recycle Bin) and reorganised Cleanup (groups with totals, caches of Teams, Discord, Slack, Spotify, Zoom, VS Code, Steam and driver installers, an opt-in developer group, Windows.old and other large items explained, recent and in-use files left alone).

<p align="center">
  <img src="site/assets/shot-home.png" width="49%" alt="Home: live CPU, memory and GPU with a top-processes list and recommendations" />
  <img src="site/assets/shot-processes.png" width="49%" alt="Processes: a dense table with resource-heat shading and a process tree" />
</p>
<p align="center">
  <img src="site/assets/shot-tweaks.png" width="49%" alt="Tweaks: one-click profiles above an evidence-backed tweak catalogue" />
  <img src="site/assets/shot-security.png" width="49%" alt="Security: Defender status and history, a scan, and an open hash lookup" />
</p>

## Download

Grab the latest build from the [releases page](https://github.com/Nowalski/Power-X/releases/latest).

| | |
|---|---|
| **Installer** | `PowerX-Setup-<version>-win-x64.msi`. Per-machine install to Program Files, a Start-menu entry and a desktop shortcut, clean uninstall, in-place upgrade. |
| **Portable** | `PowerX-<version>-portable-win-x64.zip`. Unpack and run `PowerX.App.exe`. Nothing is written outside the folder except a small change history and settings under `%LOCALAPPDATA%\PowerX`, and repair-job reports and downloaded updates under the administrator-only `%ProgramData%\PowerX`. |

Requirements: 64-bit Windows 10 build 19041 or Windows 11. PowerX runs as administrator because it manages system state. It is **not code-signed yet**, so SmartScreen shows an "unknown publisher" prompt: choose *More info*, then *Run anyway*. Each release lists a SHA-256 for every file so you can verify what you downloaded.

## What it does

| Area | |
|---|---|
| **Health check** | Scans everything below and lists what's worth doing, most impactful first: pending restart, no active antivirus, firewall holes, a hosts file that hijacks a well-known site or blocks security tools and Windows Update, disk space and health, broken startup entries, boot slowdown, driver age, battery wear, event-log criticals, recent crashes, System Protection turned off (no restore points to fall back on), unapplied recommended tweaks, and on genuinely weak hardware (a 4 GB, two-thread or hard-drive-only PC) a suggestion to try Potato mode. Every item just points at the page that fixes it; nothing here changes anything by itself. |
| **Monitor** | Real-time CPU (total, per-core, kernel time), memory (physical, commit, pools, cache), GPU (engine and VRAM via PDH, with a real per-adapter breakdown on a multi-GPU machine instead of one blended number), temperatures (ACPI thermal zones plus per-disk sensors; Windows exposes no CPU or GPU sensor without a vendor SDK, so those are left out rather than faked), network throughput and connections, the session minimum, average and peak and the last hour of history for CPU, memory, disk, GPU and network, a click on the CPU or Memory chart to see which programs were busy at that moment, live activity per disk (active time, read and write rate, response time), processes (single-syscall enumeration, per-process CPU, I/O, memory, GPU, handles, threads, a real tree, a mark on programs that stopped responding, a map of what the CPU time or memory goes to, and a plain-language "what is this" note), disks (SMART, temperature, endurance). |
| **Configure** | A **declarative, evidence-backed tweak engine** (57 tweaks, including Windows AI (Copilot, Recall, Click to Do), Microsoft Edge and Windows Update controls). Every tweak states what it does, why you might want it, the downside, restart needs, whether it is reversible, and whether it is recommended. Curated **profiles** (Recommended, Privacy, Potato mode, Gaming, Restore defaults) apply a visible set in one click with a preview diff. No folklore gamer tweaks ([why](docs/research/TWEAK_RESEARCH.md)). |
| **Debloat** | About 150 curated entries, Store, consumer and PC-maker apps only, no shell components, nothing pre-selected. Each entry states its removal class and how hard it is to reinstall. |
| **Startup & tasks** | Every autostart entry in one list with reversible toggles, a flag on entries whose program no longer exists (removable in one click), boot-performance data (last-boot duration, versus your average, per-entry impact from the same source Task Manager uses), a "delay after sign-in" option for a slow entry, and a curated Scheduled Tasks view with a stance on the well-known telemetry and updater tasks. `powerx startup` lists the same entries with their measured boot impact, and `powerx autoruns` (and the health check) flag the deeper locations malware hides in: a non-default Winlogon Shell or Userinit, Image File Execution Options debugger hijacks, AppInit_DLLs and AppCertDlls. |
| **Drivers & firewall** | A driver inventory that flags drivers three or more years old or unsigned (never installs anything), and a **read-only** firewall-rules view that flags a broad inbound-allow hole. |
| **Event log** | Recent Application, System and Setup errors grouped by source and id, with a plain-language note for the common ones. |
| **Reliability** | Restart and shutdown history (including which program asked for a restart), Windows' own Reliability Monitor records (app crashes and hangs, Windows failures, update and driver installs, failed updates) with the daily stability index, uptime, the last installed update and whether a restart is pending. Copy it all as a plain-text report, or `powerx reliability`. |
| **Clean and repair** | Disk cleanup grouped by kind (temporary files, Windows, apps and games, browsers, developer tools, diagnostic data), measured in parallel with each row filling in as it is done. Each location is labelled by how safe it is to clear and explains what goes and what that costs; caches of Teams, Discord, Slack, Spotify, Zoom, VS Code, Steam, Epic and driver installers appear only when installed, and npm, Yarn, pip, NuGet, Gradle, Cargo and Go caches sit in their own opt-in group. One click selects the Recommended set. Windows.old, the hibernation and page files, restore points and old downloads are sized and explained with a button to the right Windows tool, never deleted. Recent temp files and files in use are left alone and counted, the biggest files can be previewed, and every run records estimated against freed. A location that turns out to be a link to somewhere else is never followed. A component-store (WinSxS) analysis with the safe Microsoft cleanup, and a runner for SFC, DISM, chkdsk, network reset and Windows Update repair with streamed output that keeps running when you switch pages. |
| **Storage explorer** | Scans a drive or folder once and then browses it instantly from memory. A whole NTFS drive is read straight from its Master File Table (one sequential read, like WizTree; falls back to the normal scan on other drives or any error), a folder in parallel from the directory listings. Then: drill down and Up, every item with its share of the folder, an optional treemap, the largest files anywhere below, a file-type breakdown, files not changed for months or years, and duplicate files (same size, then a hash of the first and last 64 KB, then a full SHA-256). Shows size on disk as well, keeps OneDrive online-only files apart without downloading them, and never follows junctions or symlinks. Anything can be sent to the Recycle Bin after a confirmation; Windows, programs and profile folders are refused. The scan keeps running while you look at other pages. |
| **Files in use** | "What is using this file?" on the Tools page, or `powerx locks`: names the programs and services that have a file, or a file in a folder, open, so you can close the right one. Asks Windows' own Restart Manager. |
| **What changed** | A daily background snapshot of your configuration (startup entries, scheduled tasks, services, programs, drivers, tweaks) with an added / removed / changed diff between any two. Local-only JSON. |
| **Share this setup** | Export the tweaks you have applied to a small file, apply them on another PC behind a preview. |
| **Crash insights** | Reads what Windows already recorded (WER, event logs, and only on request the metadata inside a crash dump) and separates observed facts from likely cause, with a confidence level. Never downloads symbols, never opens a dump in a debugger, never uploads anything. |
| **Network** | Live up and down rate, per-process connections with remote address and state, a listening-ports view that flags what is reachable from the network, one search over both by port, program or address, closing a single connection, opt-in reverse DNS for public addresses, built-in ping / traceroute / DNS, (elevated) which process is using the bandwidth right now, and enabling or disabling an adapter. |
| **Security check** | PowerX is not an antivirus. This shows Microsoft Defender's real status and the threats it has caught, starts a Defender scan, and checks a file's SHA-256 against the open CIRCL hash database. |
| **System report** | `powerx report` or a Settings button writes hardware, OS, storage, applied tweaks, recent changes and an event-log and crash summary to one file for support. The user name, machine name and MAC addresses are redacted, and you see the full text first. Plus battery health and a pending-restart check. |
| **Safety** | Detect, record, plan, show, apply, **verify**, log, undo. An append-only change history. Per-tweak revert. Honest about what cannot be undone. |

## Try the CLI

```
git clone https://github.com/Nowalski/Power-X && cd Power-X
dotnet build
dotnet run --project src/PowerX.Cli -- status
dotnet run --project src/PowerX.Cli -- process list --sort cpu --top 20
dotnet run --project src/PowerX.Cli -- scan
dotnet run --project src/PowerX.Cli -- tweak show privacy.advertising-id
dotnet run --project src/PowerX.Cli -- profile apply lowspec --dry-run
dotnet run --project src/PowerX.Cli -- crashes --since 7d
dotnet run --project src/PowerX.Cli -- report --print
dotnet run --project src/PowerX.Cli -- security
dotnet run --project src/PowerX.Cli -- hash C:\Windows\System32\curl.exe
dotnet run --project src/PowerX.Cli -- changes
dotnet run --project src/PowerX.Cli -- storage scan C:\Users --top 20
dotnet run --project src/PowerX.Cli -- storage D:\ --types
dotnet run --project src/PowerX.Cli -- storage C:\Users --duplicates --json
dotnet run --project src/PowerX.Cli -- reboot
dotnet run --project src/PowerX.Cli -- battery
dotnet run --project src/PowerX.Cli -- sleep
dotnet run --project src/PowerX.Cli -- temps
dotnet run --project src/PowerX.Cli -- startup --broken
dotnet run --project src/PowerX.Cli -- autoruns
dotnet run --project src/PowerX.Cli -- tasks --telemetry
dotnet run --project src/PowerX.Cli -- drivers --old
dotnet run --project src/PowerX.Cli -- firewall
dotnet run --project src/PowerX.Cli -- hosts
dotnet run --project src/PowerX.Cli -- ports --exposed
dotnet run --project src/PowerX.Cli -- locks C:\Users\Me\report.docx
dotnet run --project src/PowerX.Cli -- events --24h
dotnet run --project src/PowerX.Cli -- config export my-setup.json
dotnet run --project src/PowerX.Cli -- doctor
dotnet run --project src/PowerX.Cli -- history
```

The CLI and the GUI call the **same** `PowerX.Core`. Tweak logic is never duplicated.

`powerx profile apply` prints the live plan and asks before changing Windows. Use `--dry-run` to print the plan without writing anything.

`powerx clean` sizes every cleanup location, one table per group (`--group developer`, `--list` for the catalogue without scanning). `powerx clean --run recommended` (or `--run user-temp,npm-cache`) deletes after a confirmation; `--dry-run` shows what would go, `--yes` skips the question in scripts. Report-only locations such as Windows.old are never deleted.

For scripts: `process list`, `ports`, `locks`, `reboot`, `sleep`, `startup`, `autoruns`, `drivers`, `tasks`, `events`, `doctor` and `clean` take `--json` (plain, indented JSON on stdout; camelCase keys, enum values as camelCase strings such as `"veryOld"`, times in ISO 8601, a missing value as `null`, never omitted). The top-level keys are stable: `startup` → `boot`, `entries`; `autoruns` → `findings`, `checked`, `errors`; `drivers` → `drivers`; `tasks` → `tasks`; `events` → `windowHours`, `includeWarnings`, `groups` (every group, not only the 40 the table shows); `doctor` → `scannedAt`, `deep`, `score`, `high`, `medium`, `low`, `notChecked`, `items`; `locks` → `path`, `filesChecked`, `filesNotChecked`, `capped`, `programs`; `clean` → `reclaimableBytes`, `recommendedBytes`, `locations` (with `--run`: `dryRun`, `estimatedBytes`, then `freedBytes`, `deleted`, `failed`, `inUse`, `keptRecent`, `items`). The filters (`--broken`, `--old`, `--telemetry`, `--24h`, …) apply to the JSON too. Exit codes are 0 for success, 1 when the command failed or what you asked for was not found, 2 for a usage error (unknown command or option, missing or invalid value) and 130 when stopped with Ctrl+C. `powerx help` lists every command and option.
For unattended scripts, pass `--yes` after reviewing the plan; redirected commands without `--yes` stop before applying.

## Build

- 64-bit Windows 10 build 19041 or Windows 11
- .NET SDK 10.0.400 or newer (`global.json` pins it; `rollForward: latestFeature`)
- `dotnet build` and `dotnet test` for Core and CLI, no Visual Studio required
- The WinUI app: `dotnet build src/PowerX.App/PowerX.App.csproj -p:Platform=x64` (no workload, no Visual Studio)

### Installer

The MSI is built from [`installer/PowerX.wxs`](installer/PowerX.wxs) with WiX 5:

```
dotnet tool install --global wix --version 5.0.2
wix extension add -g WixToolset.UI.wixext/5.0.2
powershell -NoProfile -ExecutionPolicy Bypass -File installer\build.ps1   # Windows PowerShell 5.1 or pwsh -> publish\PowerX-Setup-<version>-win-x64.msi
```

The app itself is unpackaged and unchanged. The MSI only lays down the self-contained publish folder, with the Visual C++ runtime bundled so it starts on a clean Windows install.

## Repository

```
src/PowerX.Core    telemetry, tweak engine, profiles, debloat, cleanup, repair, transactions, diagnostics   (no UI deps)
src/PowerX.Cli     powerx.exe
src/PowerX.App     WinUI 3 desktop app (unpackaged, x64), built separately from PowerX.sln
installer/         WiX 5 source for the MSI
site/              the homepage published to GitHub Pages
bench/             BenchmarkDotNet harness for telemetry hot paths
tests/             xUnit + FluentAssertions
docs/              spec, architecture, design system, decisions, research
```

## Principles

- **Tell the truth.** Real telemetry or "unavailable"; no fabricated zeros; no unverified FPS claims.
- **Least *unnecessary* software**, not the lowest process count.
- **Progressive disclosure.** Simple by default, deep on demand. Simple is not crippled.
- **Weakening a security boundary is never "optimization"** and never in a default profile.
- **The tool must not be the resource hog.**

## Updates

PowerX checks a small `version.json` in this repo once a day (opt-out in Settings). When a release has a hash-pinned installer it can download and run it after you confirm; otherwise it just points you at the releases page. It only ever fetches from this repo's own GitHub releases over HTTPS, downloads into a folder only administrators can write to, and verifies the size and SHA-256 before running anything.

## Support the project

PowerX is free and MIT-licensed, built in the open by one person. If it saved you time, [**GitHub Sponsors**](https://github.com/sponsors/Nowalski) helps pay for a code-signing certificate (so the SmartScreen warning goes away for everyone) and the time to keep building. Starring the repo and filing good bug reports helps just as much.

## Licence

**MIT.** See [`LICENSE`](LICENSE). No GPL or restricted code is imported; referenced projects are studied for behaviour and reimplemented from Microsoft documentation. Third-party components are listed in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

## Contributing

See [`CONTRIBUTING.md`](CONTRIBUTING.md), especially *Adding a tweak*, which has a hard checklist: evidence, build range, revert, test, docs.

<p align="center"><sub>Not affiliated with Microsoft. Windows is a trademark of Microsoft Corporation.</sub></p>
