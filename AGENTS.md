# PowerX: notes for coding agents

PowerX is a Windows control center: a WinUI 3 app and the `powerx` CLI on top of one library, `PowerX.Core`. It runs as administrator on other people's PCs, so a mistake here can delete their files or hand admin rights to another program.

This file holds what the code doesn't show. Read the document for the area you are changing:

| Changing | Read |
|---|---|
| Structure, sessions, error handling | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) |
| Any page or control | [docs/DESIGN_SYSTEM.md](docs/DESIGN_SYSTEM.md) |
| A tweak or a metrics provider | [CONTRIBUTING.md](CONTRIBUTING.md) |
| The website | [site/README.md](site/README.md) |
| Why something is the way it is | [docs/DECISIONS.md](docs/DECISIONS.md), about 100 KB: search it for the feature or class name |

## Build and test

The SDK version is pinned in `global.json`. On Windows:

```
dotnet build PowerX.sln
dotnet test PowerX.sln
dotnet build src/PowerX.App/PowerX.App.csproj -p:Platform=x64
```

`PowerX.sln` holds Core, the CLI and the tests. The app and `bench/` are not in it, so a green solution build says nothing about the app.

On Linux, Core, the CLI and the tests compile, but the app does not:

- Pass `-p:EnableWindowsTargeting=true`. If the installed SDK is older than the pinned one, run `dotnet` from a folder outside the repository with full paths, so that `global.json` is not picked up. Don't edit `global.json` for this.
- Tests that need real Windows APIs fail there. Compare the failures with an unmodified checkout.
- Most `powerx` commands fail there, `powerx tweak docs` included, because they call Windows libraries. Regenerate the tweak catalogue on Windows.
- CI is the real check. It runs on Windows, builds the app too, and can be started on any branch: `gh workflow run ci.yml --ref <branch>`, or `gh api -X POST repos/Nowalski/Power-X/actions/workflows/ci.yml/dispatches -f ref=<branch>`.

To look at a page without touching the PC it runs on, start the app with these environment variables: `POWERX_DEMO=1` (sample data), `POWERX_START_PAGE=network`, `POWERX_THEME=Light` or `Dark`, `POWERX_WINDOW_SIZE=1024x700`. Check a layout change at 1024x700 and 1600x1000, in both themes.

## Rules for the code

**Where things go**
- System logic lives in `PowerX.Core`. The app and the CLI call it and show the result.
- Tweaks are applied only by `TweakEngine`, which detects, applies, verifies, logs and can undo.
- Work that takes longer than a moment lives in a session class in `src/PowerX.App/Services`, because pages are re-created on navigation. DISM goes through `DismGate`, dialogs through `Dialogs.ShowAsync`.

**Telling the truth**
- Providers return `ProviderResult<T>` and don't throw across the boundary. Something that can't be read is shown as unavailable or unknown: not as `0`, not as "off", and not as an empty list that looks like good news.
- A failed or partial action says so, and says what was left undone.

**Running as administrator.** Anything under the user's profile, `%TEMP%` or HKCU can be rewritten by a program without admin rights, so treat it as untrusted input:
- Start Windows tools by full path (`SystemTools` in the app). Start links and anything that comes from a user-level entry without elevation, through `ShellLauncher`.
- Write to fixed file names in the user's folders through `DataFolder` and `SafeFile`, which refuse links.
- Cleanup deletes only through `CleanupScanner`, which opens each item by handle and checks that it is inside its root. Storage explorer only sends to the Recycle Bin, after `StorageSafety` agrees. Neither follows junctions or symbolic links.
- Check the start time as well as the process ID before acting on a process, because IDs are reused.
- Don't parse the English text of a Windows tool. Use an API, a GUID or an exit code, or ask for English output (`dism /English`).

**Tests** must not change the machine they run on. Registry tests use `HKCU\Software\PowerX.Tests\<guid>`, file tests a temp folder. Fix a bug together with a test that fails without the fix, where the bug is testable.

**Packages:** updates within the current major version are fine once CI passes. A new major version is its own change. FluentAssertions stays on 6.x because later versions need a paid licence.

## Writing

App text, release notes and the website are for people who use PowerX, not for developers: plain words, what changed for them, no claim that wasn't checked. In a decision entry or a report, name what was not verified, such as hardware you didn't have or a page you didn't see.

Two files are generated, so don't edit them by hand:
- `docs/TWEAK_CATALOG.md`: `dotnet run --project src/PowerX.Cli -- tweak docs > docs/TWEAK_CATALOG.md`. CI fails when it is stale.
- `version.json`: the release workflow writes it. The in-app updater reads it from `main`, so a wrong value there offers users a broken download.

## Commits and releases

- The subject is an area and what changed, in plain words: `cleanup: files in use are counted separately`.
- An architectural or behavioural choice gets an entry at the top of `docs/DECISIONS.md` with the next number.
- The maintainer commits straight to `main`, without pull requests, and keeps the history linear. Everyone else opens a pull request.
- Test work on a branch with CI first. Pushing to `main` and releasing reach users, so do either only when the maintainer has asked for it.
- The release steps are in [CONTRIBUTING.md](CONTRIBUTING.md#releasing). Releases are built by GitHub Actions, not on a PC.
