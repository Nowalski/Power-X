using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using PowerX.Cli;
using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The --json output of startup, drivers, tasks, events and doctor, from hand-made
/// records under a comma-decimal culture. Nothing here reads the real system.</summary>
public sealed class CliJsonInventoryTests : IDisposable
{
    private readonly CultureInfo _saved = CultureInfo.CurrentCulture;
    public CliJsonInventoryTests() => CultureInfo.CurrentCulture = new CultureInfo("de-DE");
    public void Dispose() => CultureInfo.CurrentCulture = _saved;

    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Startup_json_has_boot_and_per_entry_impact()
    {
        var on = new StartupEntry { Name = "Tray \"app\"", Command = "\"C:\\a.exe\" /min", Source = StartupSource.RunMachine32, Enabled = true, ExecutablePath = @"C:\a.exe" };
        var gone = new StartupEntry { Name = "Gone", Command = @"C:\gone.exe", Source = StartupSource.StartupFolderUser, Enabled = false, Broken = true };
        var item = new BootItem { Name = "a.exe", Kind = BootItemKind.App, TotalMs = 2500, DegradationMs = 1200, When = T };
        var boot = new BootTimeline { LastBootWhen = T, LastBootMs = 30000, MainPathMs = 12000, AverageBootMs = 25000, Degraded = true };

        using var doc = JsonDocument.Parse(CliJson.Startup(boot, [(on, item), (gone, null)]));
        var root = doc.RootElement;
        root.GetProperty("boot").GetProperty("lastBootMs").GetInt32().Should().Be(30000);
        root.GetProperty("boot").GetProperty("degraded").GetBoolean().Should().BeTrue();
        var e0 = root.GetProperty("entries")[0];
        e0.GetProperty("name").GetString().Should().Be("Tray \"app\"");
        e0.GetProperty("source").GetString().Should().Be("runMachine32");
        e0.GetProperty("runOnce").GetBoolean().Should().BeFalse();
        e0.GetProperty("publisher").ValueKind.Should().Be(JsonValueKind.Null);
        var e1 = root.GetProperty("entries")[1];
        e1.GetProperty("broken").GetBoolean().Should().BeTrue();
        e1.GetProperty("bootImpact").ValueKind.Should().Be(JsonValueKind.Null);

        using var noBoot = JsonDocument.Parse(CliJson.Startup(null, []));
        noBoot.RootElement.GetProperty("boot").ValueKind.Should().Be(JsonValueKind.Null);
        noBoot.RootElement.GetProperty("entries").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void Drivers_json_writes_invariant_dates_and_camel_case_age()
    {
        var d = new DriverEntry { Device = "NIC", Version = "1.2.3", Date = new DateTimeOffset(2015, 3, 4, 0, 0, 0, TimeSpan.Zero), Provider = "Contoso", Signed = true };
        var none = new DriverEntry { Device = "Thing", Version = "0" };
        using var doc = JsonDocument.Parse(CliJson.Drivers([d, none]));
        var a = doc.RootElement.GetProperty("drivers");
        a[0].GetProperty("date").GetString().Should().Be("2015-03-04");
        a[0].GetProperty("age").GetString().Should().Be("veryOld");
        a[0].GetProperty("signed").GetBoolean().Should().BeTrue();
        a[1].GetProperty("date").ValueKind.Should().Be(JsonValueKind.Null);
        a[1].GetProperty("age").GetString().Should().Be("unknown");
    }

    [Fact]
    public void Tasks_json_keeps_nulls_and_stance()
    {
        var t = new ScheduledTaskInfo { Path = @"\Microsoft\Windows\X\Y", Name = "Y", Folder = @"\Microsoft\Windows\X", Enabled = true, LastRun = T, LastResult = -2147024894, Stance = TaskStance.Telemetry, StanceNote = "note" };
        using var doc = JsonDocument.Parse(CliJson.Tasks([t, t with { LastResult = null }, t with { LastResult = 0 }]));
        var o = doc.RootElement.GetProperty("tasks")[0];
        o.GetProperty("path").GetString().Should().Be(@"\Microsoft\Windows\X\Y");
        o.GetProperty("stance").GetString().Should().Be("telemetry");
        o.GetProperty("lastRun").GetDateTimeOffset().Should().Be(T);
        o.GetProperty("nextRun").ValueKind.Should().Be(JsonValueKind.Null);
        o.GetProperty("lastResult").GetInt32().Should().Be(-2147024894);
        doc.RootElement.GetProperty("tasks")[1].GetProperty("lastResult").ValueKind.Should().Be(JsonValueKind.Null);
        doc.RootElement.GetProperty("tasks")[2].GetProperty("lastResult").GetInt32().Should().Be(0);
    }

    [Fact]
    public void Events_json_lists_every_group()
    {
        var groups = Enumerable.Range(0, 45).Select(i => new EventGroup
        {
            Log = "System", Provider = "P" + i, EventId = i, Level = EventLevel2.Critical, Count = 2, FirstSeen = T, LastSeen = T,
            SampleMessage = "line1\nline2",
        }).ToList();
        using var doc = JsonDocument.Parse(CliJson.Events(TimeSpan.FromDays(7), true, groups));
        doc.RootElement.GetProperty("windowHours").GetInt32().Should().Be(168);
        doc.RootElement.GetProperty("includeWarnings").GetBoolean().Should().BeTrue();
        var g = doc.RootElement.GetProperty("groups");
        g.GetArrayLength().Should().Be(45);
        g[0].GetProperty("level").GetString().Should().Be("critical");
        g[0].GetProperty("sampleMessage").GetString().Should().Be("line1\nline2");
        g[0].GetProperty("explanation").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void Doctor_json_has_score_counts_and_items()
    {
        var report = new HealthReport
        {
            When = T,
            Deep = false,
            Items =
            [
                new Recommendation { Category = "Security", Title = "A", Detail = "d", Impact = RecommendationImpact.High, NavigateTag = "security" },
                new Recommendation { Category = "Storage", Title = "B", Detail = "e", Impact = RecommendationImpact.Low },
            ],
        };
        using var doc = JsonDocument.Parse(CliJson.Doctor(report));
        var r = doc.RootElement;
        r.GetProperty("score").GetInt32().Should().Be(report.Score);
        r.GetProperty("high").GetInt32().Should().Be(1);
        r.GetProperty("low").GetInt32().Should().Be(1);
        r.GetProperty("items")[0].GetProperty("impact").GetString().Should().Be("high");
        r.GetProperty("items")[0].GetProperty("page").GetString().Should().Be("security");
        r.GetProperty("items")[1].GetProperty("page").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
