using System.Text.Json;
using FluentAssertions;
using PowerX.Cli;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

public class SleepWakeTests
{
    private const string Requests = """
        DISPLAY:
        None.

        SYSTEM:
        [DRIVER] Realtek High Definition Audio(SST) (INTELAUDIO\FUNC_01&VEN_10EC&DEV_0236&SUBSYS_102808B0&REV_1000\5&2d7d7c8f&0&0001)
        An audio stream is currently in use.

        AWAYMODE:
        None.

        EXECUTION:
        [PROCESS] \Device\HarddiskVolume3\Program Files (x86)\Microsoft\Edge\Application\msedge.exe
        Playing audio
        [SERVICE] \Device\HarddiskVolume3\Windows\System32\svchost.exe (wuauserv)

        PERFBOOST:
        None.

        ACTIVELOCKSCREEN:
        None.

        """;

    [Fact]
    public void Requests_are_read_per_category_with_their_reason()
    {
        var list = SleepWake.ParseRequests(Requests.Replace("\n", "\r\n"));

        list.Should().HaveCount(3);
        list[0].Category.Should().Be("SYSTEM");
        list[0].Kind.Should().Be(PowerRequesterKind.Driver);
        list[0].DisplayName.Should().Be("Realtek High Definition Audio(SST)");
        list[0].Reason.Should().Be("An audio stream is currently in use.");

        list[1].Category.Should().Be("EXECUTION");
        list[1].DisplayName.Should().Be("msedge.exe");
        list[1].Reason.Should().Be("Playing audio");

        list[2].Kind.Should().Be(PowerRequesterKind.Service);
        list[2].DisplayName.Should().Be("svchost.exe (wuauserv)");
        list[2].Reason.Should().BeNull("a requester with no reason line must not borrow the next one");
        list.Should().OnlyContain(r => r.BlocksSleep);
    }

    [Fact]
    public void A_localised_empty_report_yields_no_requests()
    {
        // "None." is localised ("Keine." on German Windows); it must never be read as a requester.
        const string german = "DISPLAY:\nKeine.\n\nSYSTEM:\nKeine.\n\nPERFBOOST:\n[PROCESS] \\Device\\HarddiskVolume3\\x\\game.exe\n";
        var list = SleepWake.ParseRequests(german);
        list.Should().ContainSingle().Which.BlocksSleep.Should().BeFalse("PERFBOOST does not stop sleep");
    }

    [Fact]
    public void Wake_timers_name_the_requester_the_time_and_the_scheduled_task()
    {
        const string output = """
            Timer set by [SERVICE] \Device\HarddiskVolume4\Windows\System32\svchost.exe (SystemEventsBroker) expires at 2:13:05 AM on 12/21/2026.
              Reason: Windows will execute 'NT TASK\Microsoft\Windows\UpdateOrchestrator\Universal Orchestrator Start' scheduled task that requested waking the computer.

            Timer set by [PROCESS] \Device\HarddiskVolume4\Program Files\Vendor\agent.exe expires at 6:00:00 AM on 12/21/2026.
            """;
        var list = SleepWake.ParseWakeTimers(output);

        list.Should().HaveCount(2);
        list[0].Kind.Should().Be(PowerRequesterKind.Service);
        list[0].DisplayName.Should().Be("svchost.exe (SystemEventsBroker)");
        list[0].Expires.Should().Be("expires at 2:13:05 AM on 12/21/2026");
        list[0].Reason.Should().StartWith("Windows will execute");
        list[0].TaskPath.Should().Be(@"\Microsoft\Windows\UpdateOrchestrator\Universal Orchestrator Start");

        list[1].DisplayName.Should().Be("agent.exe");
        list[1].Reason.Should().BeNull();
        list[1].TaskPath.Should().BeNull();
    }

    [Fact]
    public void No_wake_timers_message_yields_an_empty_list()
    {
        SleepWake.ParseWakeTimers("There are no active wake timers in the system.\r\n").Should().BeEmpty();
    }

    [Fact]
    public void Wake_armed_NONE_means_no_devices()
    {
        SleepWake.ParseDeviceList("NONE\r\n").Should().BeEmpty();
        SleepWake.ParseDeviceList("HID Keyboard Device\r\nIntel(R) Ethernet Connection I219-V\r\nHID Keyboard Device\r\n")
            .Should().Equal("HID Keyboard Device", "Intel(R) Ethernet Connection I219-V");
    }

    private const string Event1 = """
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'>
          <System><Provider Name='Microsoft-Windows-Power-Troubleshooter'/><EventID>1</EventID></System>
          <EventData>
            <Data Name='SleepTime'>2026-12-19T01:10:22.506847300Z</Data>
            <Data Name='WakeTime'>2026-12-19T07:00:59.391706600Z</Data>
            <Data Name='WakeSourceType'>5</Data>
            <Data Name='WakeSourceTextLength'>0</Data>
            <Data Name='WakeSourceText'>{0}</Data>
          </EventData>
        </Event>
        """;

    [Fact]
    public void Wake_event_reads_times_with_nine_fraction_digits_and_the_source()
    {
        var w = SleepWake.ParseWakeEvent(Event1.Replace("{0}", "Intel(R) Ethernet Connection I219-V"), null);

        w.Should().NotBeNull();
        w!.WokeAt.UtcDateTime.Should().Be(new DateTime(2026, 12, 19, 7, 0, 59, DateTimeKind.Utc).AddTicks(3917066));
        w.SleptAt.Should().NotBeNull();
        w.Asleep!.Value.TotalHours.Should().BeApproximately(5.84, 0.01);
        w.Source.Should().Be("Intel(R) Ethernet Connection I219-V");
    }

    [Fact]
    public void Wake_event_falls_back_to_the_rendered_message_and_finds_a_timer_task()
    {
        const string message = "The system has returned from a low power state.\r\n\r\nSleep Time: ...\r\nWake Time: ...\r\n\r\n" +
                               "Wake Source: Timer - Windows will execute 'NT TASK\\Microsoft\\Windows\\UpdateOrchestrator\\Reboot' scheduled task that requested waking the computer.";
        var w = SleepWake.ParseWakeEvent(Event1.Replace("{0}", ""), null, message);

        w!.Source.Should().StartWith("Timer - Windows will execute");
        w.TaskPath.Should().Be(@"\Microsoft\Windows\UpdateOrchestrator\Reboot");
    }

    [Fact]
    public void Wake_event_without_any_source_says_so_rather_than_guessing()
    {
        var w = SleepWake.ParseWakeEvent(Event1.Replace("{0}", ""), null);
        w!.Source.Should().BeNull();
        SleepWake.ParseWakeEvent("not xml", DateTime.Now).Should().BeNull();
    }

    [Fact]
    public void Sleep_json_is_valid_and_carries_every_part()
    {
        var report = new SleepWakeReport
        {
            RequestsRead = true,
            Requests = SleepWake.ParseRequests(Requests),
            WakeTimers = SleepWake.ParseWakeTimers("Timer set by [PROCESS] \\Device\\X\\a.exe expires soon.\n"),
            WakeArmedDevices = ["Mouse"],
            RecentWakes = [SleepWake.ParseWakeEvent(Event1.Replace("{0}", "Power Button"), null)!],
            Notes = ["note"],
        };
        using var doc = JsonDocument.Parse(CliJson.Sleep(report));
        var root = doc.RootElement;
        root.GetProperty("requests").GetArrayLength().Should().Be(3);
        root.GetProperty("requests")[2].GetProperty("reason").ValueKind.Should().Be(JsonValueKind.Null);
        root.GetProperty("wakeTimers")[0].GetProperty("requester").GetString().Should().EndWith("a.exe");
        root.GetProperty("wakeArmedDevices")[0].GetString().Should().Be("Mouse");
        root.GetProperty("recentWakes")[0].GetProperty("source").GetString().Should().Be("Power Button");
    }
}
