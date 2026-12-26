using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Debloat;
using PowerX.Core.Diagnostics;
using PowerX.Core.Programs;
using PowerX.Core.Startup;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class ChangeLogRotationTests
{
    [Fact]
    public void Rotation_keeps_the_most_recent_lines_and_does_not_lose_the_file()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"px-rot-{Guid.NewGuid():N}.jsonl");
        var log = new ChangeLog(path);
        try
        {
            var rec = new ChangeRecord
            {
                TweakId = "t", TweakName = "t", Action = ChangeAction.Apply, Success = true,
                PreviousState = "Default", ResultingState = "Applied", Timestamp = DateTimeOffset.UtcNow,
                Message = new string('x', 600),
            };
            for (int i = 0; i < 4000; i++) log.Append(rec);   // ~3.4 MB before rotation

            var all = log.ReadAll();
            all.Should().NotBeEmpty();
            all.Count.Should().BeInRange(2000, 2900, "rotation trims to ~2000 and the file grows a little before the next trim");
            all.Count.Should().BeLessThan(4000, "without rotation it would be 4000");
            System.IO.File.Exists(path).Should().BeTrue();
        }
        finally
        {
            foreach (var p in new[] { path, path + ".tmp" })
                if (System.IO.File.Exists(p)) System.IO.File.Delete(p);
        }
    }
}

// Keep even the Run and RunOnce integration tests inside a disposable, non-startup key.
public sealed class StartupRunOnceTests : IDisposable
{
    private readonly string _path = $@"Software\PowerX.Tests\{Guid.NewGuid():N}";
    private readonly RegistryKey _root;
    private const string ValueName = "Sample";
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string BackupKey = @"SOFTWARE\PowerX\RemovedRunOnce";

    public StartupRunOnceTests() => _root = Registry.CurrentUser.CreateSubKey(_path);

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_path);
    }

    private StartupEntry ReadEntry(string command, StartupSource source = StartupSource.RunUser,
        RegistryValueKind kind = RegistryValueKind.String)
    {
        var subKey = StartupProvider.RegistryLocation(source)!.Value.SubKey;
        using var key = _root.CreateSubKey(subKey);
        key.SetValue(ValueName, command, kind);
        var entries = new List<StartupEntry>();
        StartupProvider.ReadRun(entries, _root, subKey, source, null, null);
        return entries.Single();
    }

    [Fact]
    public void RunOnce_cannot_be_toggled_but_can_be_removed_with_a_backup()
    {
        var entry = ReadEntry("sample.exe /once", StartupSource.RunOnceUser);
        StartupProvider.CanToggle(entry).Should().BeFalse();
        StartupProvider.SetEnabled(entry, false).Success.Should().BeFalse();

        StartupProvider.CanRemove(entry).Should().BeTrue();
        StartupProvider.Remove(entry, _root, _root).Success.Should().BeTrue();
        using var check = _root.OpenSubKey(RunKey + "Once");
        check!.GetValue(ValueName).Should().BeNull();
        using var bak = _root.OpenSubKey(BackupKey);
        bak!.GetValue($"HKCU\\{RunKey}Once\\{ValueName}").Should().Be(entry.Command);
    }

    [Fact]
    public void A_broken_Run_entry_is_flagged_and_can_be_removed()
    {
        var entry = ReadEntry($"\"{Path.GetTempPath()}{Guid.NewGuid():N}\\ghost.exe\" --flag");
        entry.Broken.Should().BeTrue();
        entry.ExecutablePath.Should().BeNull();
        StartupProvider.CanRemove(entry).Should().BeTrue();
        StartupProvider.Remove(entry, _root, _root).Success.Should().BeTrue();

        using var check = _root.OpenSubKey(RunKey);
        check!.GetValue(ValueName).Should().BeNull();
        using var bak = _root.OpenSubKey(BackupKey);
        bak!.GetValue($"HKCU\\{RunKey}\\{ValueName}").Should().Be(entry.Command);
    }

    [Fact]
    public void A_removed_REG_EXPAND_SZ_Run_value_is_stashed_raw_with_its_type()
    {
        string raw = $@"""%SystemRoot%\PowerXTestMissing\{Guid.NewGuid():N}\ghost.exe"" --flag";
        var entry = ReadEntry(raw, kind: RegistryValueKind.ExpandString);
        entry.Broken.Should().BeTrue();
        StartupProvider.Remove(entry, _root, _root).Success.Should().BeTrue();

        using var bak = _root.OpenSubKey(BackupKey)!;
        string backupName = $"HKCU\\{RunKey}\\{ValueName}";
        bak.GetValueKind(backupName).Should().Be(RegistryValueKind.ExpandString);
        bak.GetValue(backupName, null, RegistryValueOptions.DoNotExpandEnvironmentNames).Should().Be(raw);
    }

    [Fact]
    public void Startup_respects_the_same_protected_tasks_as_Scheduled_tasks()
    {
        var entry = new StartupEntry
        {
            Name = "Test task", Command = "", Enabled = true, Source = StartupSource.ScheduledTask,
            TaskPath = @"\Microsoft\Windows\UpdateOrchestrator\PowerXTest",
        };
        StartupProvider.CanToggle(entry).Should().BeFalse();
        StartupProvider.CanToggle(entry with { TaskPath = @"\ThirdParty\PowerXTest" }).Should().BeTrue();
    }

    [Fact]
    public void Removal_stops_if_the_backup_cannot_be_saved()
    {
        var entry = ReadEntry("old.exe", StartupSource.RunOnceMachine);
        using var readOnlyUser = Registry.CurrentUser.OpenSubKey(_path, writable: false)!;
        StartupProvider.Remove(entry, readOnlyUser, _root).Success.Should().BeFalse();
        using var check = _root.OpenSubKey(RunKey + "Once");
        check!.GetValue(ValueName).Should().Be("old.exe");
    }

    [Fact]
    public void A_replacement_command_is_not_deleted_after_a_scan()
    {
        var old = ReadEntry("old.exe", StartupSource.RunOnceUser);
        ReadEntry("new.exe", StartupSource.RunOnceUser);
        StartupProvider.Remove(old, _root, _root).Success.Should().BeFalse();
        using var check = _root.OpenSubKey(RunKey + "Once");
        check!.GetValue(ValueName).Should().Be("new.exe");
    }

    [Fact]
    public void A_reinstalled_program_keeps_its_entry()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.exe");
        var old = ReadEntry($"\"{path}\"");
        old.Broken.Should().BeTrue();
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1, FileOptions.DeleteOnClose);
        StartupProvider.Remove(old, _root, _root).Success.Should().BeFalse();
        using var check = _root.OpenSubKey(RunKey);
        check!.GetValue(ValueName).Should().Be(old.Command);
    }

    [Fact]
    public void A_bare_command_name_that_does_not_resolve_is_not_flagged_broken()
    {
        var entry = ReadEntry("rundll32.exe shell32.dll,SomeEntryPoint");
        entry.Broken.Should().BeFalse();
        StartupProvider.CanRemove(entry).Should().BeFalse();
    }
}

public class UninstallCommandParsingTests
{
    [Theory]
    // quoted path with spaces + args
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /SILENT", "C:\\Program Files\\App\\unins000.exe", "/SILENT")]
    // UNQUOTED path with spaces (the regression) — must not split mid-path
    [InlineData("C:\\Program Files\\App\\uninstall.exe /S", "C:\\Program Files\\App\\uninstall.exe", "/S")]
    // MSI product code
    [InlineData("MsiExec.exe /X{2D6D5E9C-1111-2222-3333-444455556666}", "MsiExec.exe", "/X{2D6D5E9C-1111-2222-3333-444455556666}")]
    // bare exe, no args
    [InlineData("C:\\Windows\\System32\\wusa.exe", "C:\\Windows\\System32\\wusa.exe", "")]
    // rundll32 form
    [InlineData("rundll32.exe advpack.dll,LaunchINFSection foo.inf,Uninstall", "rundll32.exe", "advpack.dll,LaunchINFSection foo.inf,Uninstall")]
    public void SplitCommand_separates_executable_from_arguments(string command, string file, string args)
    {
        var (f, a) = InstalledPrograms.SplitCommand(command);
        f.Should().Be(file);
        a.Should().Be(args);
    }
}

public class DebloatCatalogTests
{
    [Fact]
    public void Entries_are_well_formed_and_unambiguous()
    {
        var entries = DebloatCatalog.Entries;
        entries.Should().OnlyContain(e =>
            !string.IsNullOrWhiteSpace(e.FamilyNameContains) &&
            !string.IsNullOrWhiteSpace(e.DisplayName) &&
            !string.IsNullOrWhiteSpace(e.Category) &&
            !string.IsNullOrWhiteSpace(e.Description));

        // Match keys must be unique (case-insensitive) so a package resolves to one stance.
        entries.Select(e => e.FamilyNameContains.ToLowerInvariant())
            .Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void No_entry_key_is_a_substring_of_another_different_entry()
    {
        var keys = DebloatCatalog.Entries.Select(e => e.FamilyNameContains).ToList();
        foreach (var a in keys)
            foreach (var b in keys)
                if (!ReferenceEquals(a, b) && a != b)
                    b.Contains(a, StringComparison.OrdinalIgnoreCase)
                        .Should().BeFalse($"'{a}' is a substring of '{b}' — Match() would be order-dependent");
    }
}

public class AbsentValueDefaultTests
{
    [Fact]
    public void Absent_registry_value_reads_as_default_not_custom()
    {
        string keyPath = $@"Software\PowerX.Tests\{Guid.NewGuid():N}";
        // Windows default for this tweak is "value absent"; DefaultValue is the concrete 0.
        var op = new RegistryTweakOperation(
            new RegistryValueSpec(RegistryHive2.CurrentUser, keyPath, "Flag", RegistryValueKind.DWord, 1, 0));
        var ctx = TweakContext.Detect();

        try
        {
            op.Detect(ctx).Should().Be(TweakState.Default);   // key/value absent

            op.Apply(ctx).Success.Should().BeTrue();
            op.Detect(ctx).Should().Be(TweakState.Applied);

            op.Revert(ctx).Success.Should().BeTrue();
            op.Detect(ctx).Should().Be(TweakState.Default);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
    }
}

public class ProfileTests
{
    [Fact]
    public void Every_profile_tweak_id_resolves_and_is_safe()
    {
        var catalog = TweakCatalog.Default.ToDictionary(t => t.Id);
        foreach (var profile in Profiles.All)
        {
            profile.Id.Should().NotBeNullOrWhiteSpace();
            foreach (var id in profile.TweakIds)
            {
                catalog.Should().ContainKey(id, $"profile '{profile.Id}' references '{id}'");
                var t = catalog[id];
                t.Risk.Should().NotBe(TweakRisk.SecurityTradeoff, $"'{id}' in profile '{profile.Id}'");
                t.Risk.Should().NotBe(TweakRisk.Destructive, $"'{id}' in profile '{profile.Id}'");
            }
        }
    }

    [Fact]
    public void Profile_ids_are_unique()
        => Profiles.All.Select(p => p.Id).Should().OnlyHaveUniqueItems();
}

public class CleanupScannerTests
{
    [Fact]
    public void Targets_have_stable_ids_and_at_least_one_path_or_are_special()
    {
        var targets = CleanupScanner.BuildTargets();
        targets.Select(t => t.Id).Should().OnlyHaveUniqueItems();
        targets.Should().OnlyContain(t => t.IsRecycleBin || t.ReportOnly || t.Paths.Count > 0);
        targets.Should().OnlyContain(t =>
            !string.IsNullOrWhiteSpace(t.Name) && !string.IsNullOrWhiteSpace(t.Description));
    }

    [Fact]
    public void Measure_never_throws_on_the_current_machine()
    {
        var act = () =>
        {
            foreach (var t in CleanupScanner.BuildTargets()) CleanupScanner.Measure(t);
        };
        act.Should().NotThrow();
    }
}
