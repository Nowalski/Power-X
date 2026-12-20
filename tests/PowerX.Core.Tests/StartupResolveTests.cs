using FluentAssertions;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// How a Run entry's program is checked: an entry on a drive or share that is not connected is
/// "can't check", not Broken (Broken entries are offered for removal), and a 32-bit entry is
/// also looked for where a 32-bit installer meant it.
/// </summary>
public class StartupResolveTests
{
    private static readonly Dictionary<string, string> Env = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["windir"] = @"C:\Windows",
        ["ProgramFiles"] = @"C:\Program Files",
        ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
        ["CommonProgramFiles"] = @"C:\Program Files\Common Files",
        ["CommonProgramFiles(x86)"] = @"C:\Program Files (x86)\Common Files",
        ["ProgramW6432"] = @"C:\Program Files",
    };

    private static string? GetEnv(string name) => Env.TryGetValue(name, out var v) ? v : null;

    private static (string? Exe, bool Broken, bool Unavailable) Resolve(string command, bool wow32 = false,
        Func<string, bool>? exists = null, Func<string, bool>? rootUp = null)
        => StartupProvider.ResolveExe(command, wow32, exists ?? (_ => false), rootUp ?? (_ => true), GetEnv);

    [Theory]
    [InlineData(@"E:\PortableApps\sync.exe --tray", @"E:\")]
    [InlineData(@"""E:\Portable Apps\sync.exe"" --tray", @"E:\")]
    [InlineData(@"\\nas\apps\tools\agent.exe /background", @"\\nas\apps\")]
    public void A_program_on_a_disconnected_drive_or_share_is_unavailable_not_broken(string command, string root)
    {
        string? asked = null;
        var r = Resolve(command, rootUp: x => { asked = x; return false; });
        r.Broken.Should().BeFalse("a Broken entry is offered for removal, and this one may work once the drive is back");
        r.Unavailable.Should().BeTrue();
        r.Exe.Should().BeNull();
        asked.Should().Be(root);
    }

    [Fact]
    public void A_missing_program_on_a_connected_drive_is_still_broken()
    {
        var r = Resolve(@"C:\Program Files\Gone\gone.exe --tray");
        r.Broken.Should().BeTrue();
        r.Unavailable.Should().BeFalse();
    }

    [Fact]
    public void A_bare_command_is_neither_broken_nor_unavailable()
    {
        var r = Resolve("rundll32.exe shell32.dll,Something", rootUp: _ => false);
        r.Broken.Should().BeFalse();
        r.Unavailable.Should().BeFalse();
    }

    [Theory]
    [InlineData(@"C:\x\y.exe", @"C:\")]
    [InlineData(@"e:/y.exe", @"e:\")]
    [InlineData(@"\\server\share", @"\\server\share\")]
    [InlineData(@"\\server\share\dir\a.exe", @"\\server\share\")]
    [InlineData(@"\\?\C:\a.exe", null)]
    [InlineData(@"\\.\pipe\x", null)]
    [InlineData(@"\\server", null)]
    [InlineData(@"\\server\\x", null)]
    [InlineData(@"app.exe", null)]
    public void PathRoot_names_the_drive_or_share(string path, string? root)
        => StartupProvider.PathRoot(path).Should().Be(root);

    [Fact]
    public void A_32_bit_entry_using_ProgramFiles_is_found_in_Program_Files_x86()
    {
        const string real = @"C:\Program Files (x86)\Contoso\agent.exe";
        var r = Resolve(@"""%ProgramFiles%\Contoso\agent.exe"" /min", wow32: true, exists: p => p == real);
        r.Broken.Should().BeFalse();
        r.Exe.Should().EndWith(real);

        Resolve(@"""%ProgramFiles%\Contoso\agent.exe"" /min", wow32: false, exists: p => p == real)
            .Broken.Should().BeTrue("a 64-bit entry means the 64-bit Program Files");
    }

    [Fact]
    public void A_32_bit_entry_in_System32_is_found_in_SysWOW64()
    {
        const string real = @"C:\Windows\SysWOW64\helper32.exe";
        var r = Resolve(@"C:\Windows\System32\helper32.exe -s", wow32: true, exists: p => p == real);
        r.Broken.Should().BeFalse();
        r.Exe.Should().EndWith(real);

        r = Resolve(@"%windir%\system32\helper32.exe -s", wow32: true, exists: p => p == real);
        r.Exe.Should().EndWith(real);
    }

    [Fact]
    public void A_32_bit_entry_in_Sysnative_is_found_in_System32()
    {
        const string real = @"C:\Windows\System32\native.exe";
        var r = Resolve(@"%SystemRoot%\Sysnative\native.exe", wow32: true, exists: p => p == real);
        r.Broken.Should().BeFalse();
        r.Exe.Should().EndWith(real);
    }

    [Fact]
    public void The_path_Explorer_runs_as_written_wins_when_both_exist()
    {
        var r = Resolve(@"%ProgramFiles%\Both\both.exe", wow32: true, exists: _ => true);
        r.Exe.Should().EndWith(@"C:\Program Files\Both\both.exe");
    }

    [Fact]
    public void ProgramW6432_stays_64_bit_in_a_32_bit_entry()
        => StartupProvider.Wow32Candidates(@"%ProgramW6432%\App\a.exe", GetEnv).Should().BeEmpty();

    [Theory]
    [InlineData(@"%ProgramFiles%\A\a.exe", @"C:\Program Files\A\a.exe")]
    [InlineData(@"%Unknown%\a.exe", @"%Unknown%\a.exe")]
    [InlineData(@"50%off\%windir%\a.exe", @"50%off\C:\Windows\a.exe")]
    [InlineData(@"no vars", @"no vars")]
    [InlineData(@"%%", @"%%")]
    public void Expand_replaces_known_names_and_keeps_the_rest(string text, string expected)
        => StartupProvider.Expand(text, GetEnv).Should().Be(expected);
}
