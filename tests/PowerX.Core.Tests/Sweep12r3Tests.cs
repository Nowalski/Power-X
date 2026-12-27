using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;
using PowerX.Core.Programs;
using Xunit;

#pragma warning disable CA1416 // pure logic on Windows-only types

namespace PowerX.Core.Tests;

public class Sweep12r3Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("powerx-r3-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Product = "{90160000-008C-0000-1000-0000000FF1CE}";

    [Theory]
    [InlineData("MsiExec.exe", "/I" + Product, "/X" + Product)]
    [InlineData("msiexec", "/i " + Product, "/X" + Product)]
    [InlineData(@"C:\Windows\System32\msiexec.exe", "/I" + Product, "/X" + Product)]
    [InlineData("MsiExec.exe", "/X" + Product, "/X" + Product)]
    [InlineData("MsiExec.exe", "/I" + Product + " REMOVE=ALL", "/I" + Product + " REMOVE=ALL")]
    [InlineData("MsiExec.exe", "/I\"C:\\a.msi\"", "/I\"C:\\a.msi\"")]
    [InlineData(@"C:\App\setup.exe", "/I" + Product, "/I" + Product)]
    public void Uninstall_of_an_msi_asks_for_a_removal_not_for_its_setup(string file, string args, string expected) =>
        InstalledPrograms.UninstallArguments(file, args).Should().Be(expected);

    [Fact]
    public void A_program_is_gone_once_its_uninstaller_removed_the_entry()
    {
        string sub = @"Software\PowerX.Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (Registry.CurrentUser.CreateSubKey(sub + @"\App")) { }
            InstalledPrograms.IsListed(Registry.CurrentUser, sub, "App").Should().BeTrue();
            Registry.CurrentUser.DeleteSubKey(sub + @"\App");
            InstalledPrograms.IsListed(Registry.CurrentUser, sub, "App").Should().BeFalse();
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(sub, throwOnMissingSubKey: false); }
    }
}
