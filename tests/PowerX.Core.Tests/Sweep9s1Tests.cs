using FluentAssertions;
using PowerX.Core.Programs;
using PowerX.Core.Services;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep9s1Tests
{
    private static StartupEntry Entry(string name, string exe) => new()
    {
        Name = name, Command = exe, Source = StartupSource.RunUser, Enabled = true, ExecutablePath = exe,
    };

    private static BootItem Item(string name, string path) => new()
    {
        Name = name, Path = path, Kind = BootItemKind.App, TotalMs = 2000, DegradationMs = 1200, When = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public void A_shared_launcher_name_does_not_borrow_another_programs_boot_impact()
    {
        BootItem[] items = [Item("Update.exe", "C:/Users/u/AppData/Local/Discord/Update.exe")];

        BootPerformance.MatchEntry(items, Entry("com.squirrel.slack.slack", "C:/Users/u/AppData/Local/slack/Update.exe"))
            .Should().BeNull();
        BootPerformance.MatchEntry(items, Entry("Discord", "c:/users/u/appdata/local/discord/update.exe"))
            .Should().BeSameAs(items[0]);
    }

    private static InstalledProgram Program(string scope) => new()
    {
        Name = "Python 3.12.1", Version = "3.12.1", Scope = scope, UninstallCommand = "x.exe",
    };

    [Fact]
    public void A_per_user_copy_is_listed_beside_the_all_users_one()
    {
        InstalledPrograms.Dedupe([Program("machine"), Program("machine (32-bit)"), Program("user")])
            .Select(p => p.Scope).Should().Equal("machine", "user");
    }

    [Fact]
    public void Stopping_says_which_services_stop_with_it()
    {
        ServiceProvider.StopWarning(critical: false, [], restart: false).Should().BeNull();
        ServiceProvider.StopWarning(critical: false, ["Print Helper"], restart: false)
            .Should().Contain("stop too").And.Contain("Print Helper").And.NotContain("core Windows");
        ServiceProvider.StopWarning(critical: true, [], restart: true).Should().Be("This is a core Windows service.");
        var many = Enumerable.Range(1, 11).Select(i => $"S{i}").ToList();
        ServiceProvider.StopWarning(critical: true, many, restart: true)
            .Should().Contain("and 3 more").And.NotContain("S9");
    }
}
