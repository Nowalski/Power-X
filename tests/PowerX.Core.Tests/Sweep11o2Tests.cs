using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Crash;
using Xunit;

#pragma warning disable CA1416 // pure logic on Windows-only types

namespace PowerX.Core.Tests;

public class Sweep11o2Tests
{
    private static CrashInsight FromEvent(string app, string module) =>
        CrashScanner.Merge([],
            [new EventCrashRecord
            {
                Kind = EventCrashKind.AppError, When = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero),
                App = app, FaultModule = module, ExceptionCode = "0xc0000005",
            }],
            new CrashScanner.ScanOptions()).Should().ContainSingle().Subject;

    [Theory]
    [InlineData("ntdll.dll")]
    [InlineData("KERNELBASE.dll")]
    [InlineData("Microsoft.UI.Xaml.dll")]
    public void A_windows_dll_where_a_logged_crash_surfaced_is_not_its_culprit(string module) =>
        FromEvent("game.exe", module).Culprit.Should().BeNull();

    [Fact]
    public void A_logged_crash_in_the_apps_own_exe_does_not_blame_a_driver_or_overlay()
    {
        var i = FromEvent("Game.exe", "game.exe");

        i.Culprit.Should().BeNull();
        i.LikelyCauses.Should().ContainSingle().Which.Should().Contain("own code");
    }

    [Theory]
    [InlineData("nvwgf2umx.dll")]
    [InlineData("overlay64.dll")]
    public void A_driver_or_third_party_module_is_still_named(string module) =>
        FromEvent("game.exe", module).Culprit.Should().Be(module);

    [Fact]
    public void An_export_into_a_protected_folder_says_to_pick_another_one()
    {
        var ex = SafeFile.CreateError(5, @"C:\Protected\disks.csv");

        ex.Should().BeOfType<UnauthorizedAccessException>();
        FileSaveErrors.Describe(ex).Should().Contain(@"C:\Protected\disks.csv").And.Contain("Pick a folder you can write to");
    }

    [Fact]
    public void A_full_disk_keeps_its_windows_code_and_names_the_target()
    {
        var ex = SafeFile.CreateError(112, @"D:\disks.csv");

        ex.Should().BeOfType<IOException>().Which.HResult.Should().Be(unchecked((int)0x80070070));
        ex.Message.Should().Contain(@"D:\disks.csv");
        FileSaveErrors.IsFileInUse(ex).Should().BeFalse();
    }
}
