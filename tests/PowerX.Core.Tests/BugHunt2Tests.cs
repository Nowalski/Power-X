using System.Reflection;
using System.Runtime.InteropServices;
using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// Second bug hunt over the parts that change the machine: what a removal backs up, what a
/// cleanup target owns, and when the start-up delay may be added or taken off.
/// </summary>
public class BugHunt2Tests
{
    [Fact]
    public void A_removed_expand_string_Run_value_is_backed_up_unexpanded_and_with_its_type()
    {
        var (value, kind) = StartupProvider.BackupOf(@"%ProgramFiles%\App\app.exe --tray", RegistryValueKind.ExpandString);
        value.Should().Be(@"%ProgramFiles%\App\app.exe --tray");
        kind.Should().Be(RegistryValueKind.ExpandString);

        StartupProvider.BackupOf("app.exe", RegistryValueKind.String).Kind.Should().Be(RegistryValueKind.String);
        // Anything a Run key should not hold is still kept, as text.
        StartupProvider.BackupOf(42, RegistryValueKind.DWord).Should().Be(("42", RegistryValueKind.String));
    }

    [Fact]
    public void The_thumbnail_target_owns_only_the_thumbnail_cache_files()
    {
        if (!OperatingSystem.IsWindows()) return;   // BuildTargets reads the shell's folders
        var targets = CleanupScanner.BuildTargets();
        targets.Single(t => t.Id == "thumb-cache").FilePattern.Should().Be("thumbcache_*.db");
        targets.Where(t => t.Id is not "thumb-cache" and not "nuget-cache").Should().OnlyContain(t => t.FilePattern == "*");
    }

    [Fact]
    public void Only_not_found_errors_count_as_the_delay_task_being_gone()
    {
        StartupDelay.IsNotFound(new FileNotFoundException()).Should().BeTrue();
        StartupDelay.IsNotFound(new COMException("gone", unchecked((int)0x80070002))).Should().BeTrue();
        StartupDelay.IsNotFound(new COMException("no folder", unchecked((int)0x80070003))).Should().BeTrue();
        StartupDelay.IsNotFound(new TargetInvocationException(new COMException("gone", unchecked((int)0x80070002))))
            .Should().BeTrue();

        StartupDelay.IsNotFound(new UnauthorizedAccessException()).Should().BeFalse();
        StartupDelay.IsNotFound(new COMException("busy", unchecked((int)0x80070020))).Should().BeFalse();
    }

    [Fact]
    public void A_switched_off_entry_is_not_delayed()
    {
        string exe = Path.Combine(Path.GetTempPath(), $"px-delay-{Guid.NewGuid():N}.exe");
        File.WriteAllText(exe, "");
        try
        {
            var entry = new StartupEntry
            {
                Name = "Test", Command = $"\"{exe}\"", Source = StartupSource.RunUser,
                Enabled = false, ExecutablePath = exe,
            };
            StartupDelay.CanDelay(entry).Should().BeTrue();

            var result = StartupDelay.Delay(entry, 30);

            result.Success.Should().BeFalse();
            result.Message.Should().Contain("switched off");
        }
        finally { File.Delete(exe); }
    }
}
