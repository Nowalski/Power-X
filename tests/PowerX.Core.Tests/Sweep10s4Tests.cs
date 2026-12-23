using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep10s4Tests
{
    [Fact]
    public void Scrubbing_a_generic_account_name_keeps_ordinary_words()
    {
        string text = SystemReport.Scrub(
            @"`ui.uac` User Account Control. C:\Users\User\AppData on DESKTOP-9Q1", "User", "DESKTOP-9Q1", "User");

        text.Should().Contain("User Account Control").And.Contain(@"\<user>\AppData").And.Contain("<machine>");
    }

    [Fact]
    public void Scrubbing_a_personal_name_still_replaces_the_word()
    {
        SystemReport.Scrub("installed by marta", "Marta", "PC1", "marta").Should().Be("installed by <user>");
    }

    [Fact]
    public void Sleep_summary_does_not_count_what_it_could_not_read_as_none()
    {
        var report = new SleepWakeReport { RequestsRead = true, TimersRead = false, WakesRead = false };

        report.Summary(7).Should().Contain("wake timers could not be read").And.Contain("wake history could not be read")
            .And.NotContain("0 wake");
    }

    [Fact]
    public void Sleep_summary_says_when_there_were_more_wakes_than_listed()
    {
        var wake = new WakeEvent { WokeAt = DateTimeOffset.Now };
        var report = new SleepWakeReport { RequestsRead = true, RecentWakes = [wake], MoreWakes = true };

        report.Summary(7).Should().Contain("1 or more wakes in the last 7 days");
    }
}
