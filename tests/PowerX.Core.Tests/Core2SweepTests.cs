using System.Text;
using FluentAssertions;
using PowerX.Core.Diagnostics.Crash;
using Xunit;

namespace PowerX.Core.Tests;

public class Core2WerLocalizedTests
{
    private static string WriteWer(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Report-{Guid.NewGuid():N}.wer");
        File.WriteAllText(path, body, Encoding.Unicode);
        return path;
    }

    [Fact]
    public void German_APPCRASH_labels_still_give_module_and_exception_code()
    {
        var wer = WriteWer(string.Join("\r\n",
            "Version=1",
            "EventType=APPCRASH",
            "AppName=Contoso Widget",
            "Sig[0].Name=Anwendungsname",
            "Sig[0].Value=widget.exe",
            "Sig[1].Name=Anwendungsversion",
            "Sig[1].Value=2.3.4.5",
            "Sig[2].Name=Anwendungszeitstempel",
            "Sig[2].Value=5f3a1b2c",
            "Sig[3].Name=Fehlermodulname",
            "Sig[3].Value=nvwgf2umx.dll",
            "Sig[4].Name=Fehlermodulversion",
            "Sig[4].Value=31.0.15.3623",
            "Sig[5].Name=Fehlermodulzeitstempel",
            "Sig[5].Value=64a1b2c3",
            "Sig[6].Name=Ausnahmecode",
            "Sig[6].Value=c0000005"));
        try
        {
            var r = WerReportReader.Parse(wer, Path.GetDirectoryName(wer)!, File.GetLastWriteTime(wer))!;
            r.AppName.Should().Be("widget.exe");
            r.AppVersion.Should().Be("2.3.4.5");
            r.FaultModule.Should().Be("nvwgf2umx.dll");
            r.FaultModuleVersion.Should().Be("31.0.15.3623");
            r.ExceptionCode.Should().Be("c0000005");
        }
        finally { File.Delete(wer); }
    }

    [Fact]
    public void French_CLR20r3_and_hang_reports_fall_back_to_positions()
    {
        var clr = WriteWer(string.Join("\r\n",
            "EventType=CLR20r3",
            "Sig[0].Name=Signature du problème 01",
            "Sig[0].Value=myapp.exe",
            "Sig[3].Name=Signature du problème 04",
            "Sig[3].Value=System.Private.CoreLib",
            "Sig[8].Name=Signature du problème 09",
            "Sig[8].Value=System.NullReferenceException"));
        var hang = WriteWer(string.Join("\r\n",
            "EventType=AppHangB1",
            "Sig[0].Name=Nom de l’application",
            "Sig[0].Value=editor.exe",
            "Sig[4].Name=Type de blocage",
            "Sig[4].Value=134217728"));
        try
        {
            var c = WerReportReader.Parse(clr, Path.GetDirectoryName(clr)!, File.GetLastWriteTime(clr))!;
            c.AppName.Should().Be("myapp.exe");
            c.FaultModule.Should().Be("System.Private.CoreLib");
            c.ManagedExceptionType.Should().Be("System.NullReferenceException");

            var h = WerReportReader.Parse(hang, Path.GetDirectoryName(hang)!, File.GetLastWriteTime(hang))!;
            h.AppName.Should().Be("editor.exe");
            h.HangType.Should().Be("134217728");
            h.ExceptionCode.Should().BeNull();
        }
        finally { File.Delete(clr); File.Delete(hang); }
    }
}

public class Core2ChangeLogTornLineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"px-torn-{Guid.NewGuid():N}");
    private string LogPath => Path.Combine(_dir, "change-history.jsonl");

    public Core2ChangeLogTornLineTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static PowerX.Core.Transactions.ChangeRecord Rec(string id) => new()
    {
        TweakId = id, TweakName = id, Action = PowerX.Core.Transactions.ChangeAction.Apply, Success = true,
        PreviousState = "Default", ResultingState = "Applied",
        Timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void A_record_glued_onto_a_torn_line_is_still_read()
    {
        string first = System.Text.Json.JsonSerializer.Serialize(Rec("a.one"));
        string torn = System.Text.Json.JsonSerializer.Serialize(Rec("b.torn"))[..40];
        string glued = System.Text.Json.JsonSerializer.Serialize(Rec("c.after"));
        File.WriteAllText(LogPath, first + "\n" + torn + glued + "\n");

        new PowerX.Core.Transactions.ChangeLog(LogPath).ReadAll()
            .Select(r => r.TweakId).Should().Equal("a.one", "c.after");
    }

    [Fact]
    public void EndsMidLine_detects_a_file_cut_off_before_its_newline()
    {
        PowerX.Core.Transactions.ChangeLog.EndsMidLine(LogPath).Should().BeFalse("a missing file needs no newline");
        File.WriteAllText(LogPath, "");
        PowerX.Core.Transactions.ChangeLog.EndsMidLine(LogPath).Should().BeFalse();
        File.WriteAllText(LogPath, "{\"TweakId\":\"x\"}\r\n");
        PowerX.Core.Transactions.ChangeLog.EndsMidLine(LogPath).Should().BeFalse();
        File.WriteAllText(LogPath, "{\"TweakId\":\"x\"}\n{\"TweakId\":\"y\",\"Twe");
        PowerX.Core.Transactions.ChangeLog.EndsMidLine(LogPath).Should().BeTrue();
    }
}

public class Core2CliHelpTests
{
    [Theory]
    [InlineData(new[] { "--help" }, true)]
    [InlineData(new[] { "list", "-h" }, true)]
    [InlineData(new[] { "/?" }, true)]
    [InlineData(new[] { "--", "-h" }, false)]
    [InlineData(new[] { "--", "--help" }, false)]
    [InlineData(new[] { "file.txt" }, false)]
    public void Help_switches_count_only_before_the_end_of_options(string[] args, bool expected)
        => PowerX.Cli.CliArgs.WantsHelp(args).Should().Be(expected);
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class Core2SnapshotNameTests
{
    [Fact]
    public void Snapshot_names_use_the_gregorian_calendar_whatever_the_culture()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var thai = new System.Globalization.CultureInfo("th-TH");
            thai.DateTimeFormat.Calendar = new System.Globalization.ThaiBuddhistCalendar();
            System.Globalization.CultureInfo.CurrentCulture = thai;
            var at = new DateTimeOffset(2026, 12, 20, 9, 30, 15, TimeSpan.Zero);
            PowerX.Core.Diagnostics.SystemSnapshot.FileNameFor(at).Should().Be("snapshot-20261220-093015.json");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void A_name_written_in_a_non_gregorian_year_falls_back_to_the_file_time()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        PowerX.Core.Diagnostics.SystemSnapshot.TryWhenFromName("20261219-080000", now, out var when, out bool fileTime)
            .Should().BeTrue();
        fileTime.Should().BeFalse();
        when.Year.Should().Be(2026);

        PowerX.Core.Diagnostics.SystemSnapshot.TryWhenFromName("25691219-080000", now, out _, out fileTime)
            .Should().BeTrue();
        fileTime.Should().BeTrue("a Thai Buddhist year must not look like the newest snapshot forever");

        PowerX.Core.Diagnostics.SystemSnapshot.TryWhenFromName("14480629-080000", now, out _, out fileTime)
            .Should().BeTrue();
        fileTime.Should().BeTrue("an Um Al-Qura year must not look like the oldest snapshot and be pruned first");

        PowerX.Core.Diagnostics.SystemSnapshot.TryWhenFromName("not-a-time", now, out _, out _).Should().BeFalse();
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class Core2ReportDateTests
{
    [Fact]
    public void Recent_changes_print_gregorian_local_times()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var thai = new System.Globalization.CultureInfo("th-TH");
            thai.DateTimeFormat.Calendar = new System.Globalization.ThaiBuddhistCalendar();
            System.Globalization.CultureInfo.CurrentCulture = thai;
            var at = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero);
            var rec = new PowerX.Core.Transactions.ChangeRecord
            {
                TweakId = "x.y", TweakName = "X", Action = PowerX.Core.Transactions.ChangeAction.Apply,
                PreviousState = "Default", ResultingState = "Applied", Success = true, Timestamp = at,
            };
            string md = PowerX.Core.Diagnostics.SystemReport.RecentChanges([rec], 5);
            string local = at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            md.Should().Contain($"- {local}  apply `x.y`  Default to Applied");
            md.Should().NotContain("2569");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class Core2BatteryTests
{
    [Fact]
    public void Two_batteries_give_the_health_of_the_whole_pack()
    {
        const string xml = """
            <?xml version="1.0"?>
            <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
              <Batteries>
                <Battery><Id>Internal</Id><DesignCapacity>24000</DesignCapacity><FullChargeCapacity>23000</FullChargeCapacity><CycleCount>40</CycleCount></Battery>
                <Battery><Id>Removable</Id><DesignCapacity>48000</DesignCapacity><FullChargeCapacity>24000</FullChargeCapacity><CycleCount>600</CycleCount></Battery>
              </Batteries>
            </BatteryReport>
            """;
        var info = PowerX.Core.Diagnostics.BatteryHealth.ParseReport(xml);
        info.DesignCapacityMwh.Should().Be(72000);
        info.FullChargeCapacityMwh.Should().Be(47000);
        info.WearPercent.Should().Be(35, "the worn second battery must not be hidden behind the healthy first one");
        info.CycleCount.Should().Be(600);
        info.Name.Should().Be("Internal + Removable");
    }

    [Fact]
    public void A_second_battery_with_an_unknown_capacity_makes_the_total_unknown()
    {
        const string xml = """
            <BatteryReport>
              <Batteries>
                <Battery><DesignCapacity>24000</DesignCapacity><FullChargeCapacity>23000</FullChargeCapacity></Battery>
                <Battery><DesignCapacity></DesignCapacity><FullChargeCapacity>20000</FullChargeCapacity></Battery>
              </Batteries>
            </BatteryReport>
            """;
        var info = PowerX.Core.Diagnostics.BatteryHealth.ParseReport(xml);
        info.DesignCapacityMwh.Should().Be(0);
        info.Health.Should().Be("unknown");
    }
}
