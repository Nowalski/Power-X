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

    [Fact]
    public void Online_only_files_are_not_promised_back_from_the_recycle_bin()
    {
        StorageSafety.RestoreNote(5_000, 0).Should().StartWith("You can restore it from the Recycle Bin").And.NotContain("cloud");
        StorageSafety.RestoreNote(0, 2048).Should().Contain("All of it (2 KB) is online-only").And.NotContain("You can restore it");
        StorageSafety.RestoreNote(5_000, 2048).Should().Contain("Another 2 KB is online-only").And.Contain("other devices")
            .And.Contain("For the rest: you can restore it");
    }

    [Fact]
    public void A_duplicate_whose_other_copy_went_or_changed_is_the_only_one_left()
    {
        string a = Path.Combine(_root, "a.bin"), b = Path.Combine(_root, "b.bin");
        File.WriteAllBytes(a, new byte[10]);
        File.WriteAllBytes(b, new byte[10]);
        var group = new DuplicateGroup(10, [a, b]);
        DuplicateFinder.AnotherCopyRemains(group, a).Should().BeTrue();
        File.WriteAllBytes(b, new byte[11]);
        DuplicateFinder.AnotherCopyRemains(group, a).Should().BeFalse();
        File.Delete(b);
        DuplicateFinder.AnotherCopyRemains(group, a).Should().BeFalse();
    }

    [Fact]
    public void The_firewall_is_saved_before_it_is_reset()
    {
        var job = CommandRunner.Jobs.Single(j => j.Steps.Any(s => s.Arguments == "advfirewall reset"));
        job.Steps[0].InProcess.Should().NotBeNull();
        job.Steps[^1].Arguments.Should().Be("advfirewall reset");
        job.Destructive.Should().BeTrue();
    }

    [Fact]
    public void A_firewall_save_that_wrote_nothing_stops_the_reset()
    {
        var lines = new List<string>();
        CommandRunner.SaveFirewall(null, DateTime.Now, (_, _) => 0, lines.Add).Should().NotBe(0);
        CommandRunner.SaveFirewall(_root, DateTime.Now, (_, _) => 0, lines.Add).Should().NotBe(0);
        CommandRunner.SaveFirewall(_root, DateTime.Now, (_, _) => 5, lines.Add).Should().Be(5);
        lines.Should().OnlyContain(l => l.Contains("not reset"));

        string? file = null;
        CommandRunner.SaveFirewall(_root, DateTime.Now, (args, _) =>
        {
            file = args.Split('"')[1];
            File.WriteAllText(file, "rules");
            return 0;
        }, lines.Add).Should().Be(0);
        lines[^1].Should().Contain($"netsh advfirewall import \"{file}\"");
    }
}
