using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using PowerX.Cli;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The CLI's --json output (src/PowerX.Cli/CliJson.cs, compiled into this assembly). Built from
/// hand-made records: nothing here reads or changes the real system.
/// </summary>
public sealed class CliJsonTests : IDisposable
{
    private readonly CultureInfo _saved = CultureInfo.CurrentCulture;

    // A comma-decimal culture: the output must still use '.' and stay valid JSON.
    public CliJsonTests() => CultureInfo.CurrentCulture = new CultureInfo("de-DE");

    public void Dispose() => CultureInfo.CurrentCulture = _saved;

    private static ProcessInfo Proc(int pid, string name, double cpu = 1.25, double io = 0) => new()
    {
        Pid = pid,
        ParentPid = 4,
        Name = name,
        SessionId = 1,
        ThreadCount = 3,
        HandleCount = 10,
        BasePriority = 8,
        CpuPercent = cpu,
        WorkingSetBytes = 5_000_000_000UL,
        PrivateBytes = 1024,
        IoBytesPerSec = io,
        HardFaultDelta = 0,
        StartTime = null,
    };

    private static ProcessSnapshot Snap(params ProcessInfo[] p) =>
        new(p, new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero), p.Length, 3 * p.Length);

    [Fact]
    public void Process_json_parses_and_keeps_names_exact()
    {
        string evil = "quote\" back\\slash\nnewline <tag> [red]markup[/] \u00e9\u4e2d";
        var json = CliJson.Processes(Snap(Proc(10, evil)), [Proc(10, evil)], "cpu");

        using var doc = JsonDocument.Parse(json);
        var p = doc.RootElement.GetProperty("processes")[0];
        p.GetProperty("name").GetString().Should().Be(evil);
        p.GetProperty("pid").GetInt32().Should().Be(10);
        p.GetProperty("workingSetBytes").GetUInt64().Should().Be(5_000_000_000UL);
        doc.RootElement.GetProperty("sort").GetString().Should().Be("cpu");
        doc.RootElement.GetProperty("totalProcesses").GetInt32().Should().Be(1);
    }

    [Fact]
    public void Process_json_is_ascii_so_any_code_page_or_pipe_keeps_it_intact()
    {
        var json = CliJson.Processes(Snap(), [Proc(1, "caf\u00e9.exe")], "name");
        json.All(c => c < 128).Should().BeTrue();
        json.Should().Contain("\\u00E9");
    }

    [Fact]
    public void Numbers_are_culture_invariant()
    {
        var json = CliJson.Processes(Snap(), [Proc(1, "a", cpu: 12.345)], "cpu");
        json.Should().Contain("\"cpuPercent\": 12.3");
        JsonDocument.Parse(json).RootElement.GetProperty("processes")[0]
            .GetProperty("cpuPercent").GetDouble().Should().Be(12.3);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_non_finite_counter_is_written_as_zero_not_invalid_json(double bad)
    {
        // Utf8JsonWriter throws on NaN; a counter that divided by zero must not crash --json.
        var json = CliJson.Processes(Snap(), [Proc(1, "a", cpu: bad, io: bad)], "cpu");
        var p = JsonDocument.Parse(json).RootElement.GetProperty("processes")[0];
        p.GetProperty("cpuPercent").GetDouble().Should().Be(0);
        p.GetProperty("ioBytesPerSec").GetDouble().Should().Be(0);
    }

    [Fact]
    public void An_empty_process_list_is_an_empty_array()
    {
        var root = JsonDocument.Parse(CliJson.Processes(Snap(), [], "cpu")).RootElement;
        root.GetProperty("processes").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void Ports_json_round_trips()
    {
        var c = new NetworkConnection
        {
            Protocol = "TCPv6",
            Pid = 1234,
            ProcessName = "my \"server\".exe",
            LocalAddress = "::",
            LocalPort = 8080,
            RemoteAddress = null,
            RemotePort = 0,
            State = "LISTEN",
            IsListening = true,
            Exposed = true,
        };
        var root = JsonDocument.Parse(CliJson.Ports([c])).RootElement;
        var p = root.GetProperty("ports")[0];
        p.GetProperty("protocol").GetString().Should().Be("TCPv6");
        p.GetProperty("localPort").GetInt32().Should().Be(8080);
        p.GetProperty("process").GetString().Should().Be("my \"server\".exe");
        p.GetProperty("reachableFromNetwork").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void Reboot_json_has_pending_and_reasons()
    {
        var root = JsonDocument.Parse(CliJson.Reboot(new PendingRebootStatus(true, ["A \"quoted\" reason", "C:\\path"]))).RootElement;
        root.GetProperty("pending").GetBoolean().Should().BeTrue();
        root.GetProperty("reasons").EnumerateArray().Select(e => e.GetString()).Should().Equal("A \"quoted\" reason", "C:\\path");

        var none = JsonDocument.Parse(CliJson.Reboot(PendingRebootStatus.None)).RootElement;
        none.GetProperty("pending").GetBoolean().Should().BeFalse();
        none.GetProperty("reasons").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData(1.25, 1, 1.3)]     // away from zero, not banker's rounding
    [InlineData(-0.04, 1, 0)]
    [InlineData(99.95, 1, 100)]
    public void Finite_rounds_half_away_from_zero(double v, int decimals, double expected)
        => CliJson.Finite(v, decimals).Should().Be(expected);
}
