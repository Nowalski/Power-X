using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class RegistryValueEqualsTests
{
    [Fact]
    public void A_string_zero_is_not_the_dword_zero()
    {
        RegistryTweakOperation.ValueEquals("0", RegistryValueKind.String, 0, RegistryValueKind.DWord).Should().BeFalse();
        RegistryTweakOperation.ValueEquals(0, RegistryValueKind.DWord, "0", RegistryValueKind.String).Should().BeFalse();
    }

    [Fact]
    public void Matching_dwords_and_strings_are_equal()
    {
        RegistryTweakOperation.ValueEquals(1, RegistryValueKind.DWord, 1, RegistryValueKind.DWord).Should().BeTrue();
        RegistryTweakOperation.ValueEquals(-1, RegistryValueKind.DWord, 0xFFFFFFFFu, RegistryValueKind.DWord).Should().BeTrue();
        RegistryTweakOperation.ValueEquals("Deny", RegistryValueKind.String, "deny", RegistryValueKind.String).Should().BeTrue();
        RegistryTweakOperation.ValueEquals("%X%", RegistryValueKind.ExpandString, "%X%", RegistryValueKind.String).Should().BeTrue();
    }

    [Fact]
    public void A_qword_is_not_a_dword()
    {
        RegistryTweakOperation.ValueEquals(1L, RegistryValueKind.QWord, 1, RegistryValueKind.DWord).Should().BeFalse();
    }

    [Fact]
    public void Binary_and_multi_string_compare_by_content()
    {
        RegistryTweakOperation.ValueEquals(new byte[] { 1, 2 }, RegistryValueKind.Binary, new byte[] { 1, 2 }, RegistryValueKind.Binary).Should().BeTrue();
        RegistryTweakOperation.ValueEquals(new byte[] { 1, 2 }, RegistryValueKind.Binary, new byte[] { 1, 3 }, RegistryValueKind.Binary).Should().BeFalse();
        RegistryTweakOperation.ValueEquals(new[] { "a", "b" }, RegistryValueKind.MultiString, new[] { "a", "b" }, RegistryValueKind.MultiString).Should().BeTrue();
        RegistryTweakOperation.ValueEquals(new[] { "a", "b" }, RegistryValueKind.MultiString, new[] { "a", "c" }, RegistryValueKind.MultiString).Should().BeFalse();
    }
}

public class TelemetryDefaultTests
{
    private static RegistryValueSpec MaxTelemetrySpec()
    {
        var def = TweakCatalog.Default.Single(t => t.Id == "privacy.reduce-telemetry");
        var specs = (RegistryValueSpec[])typeof(RegistryTweakOperation)
            .GetField("_values", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(def.Operation)!;
        return specs.Single(s => s.Name == "MaxTelemetryAllowed");
    }

    [Fact]
    public void Stock_max_telemetry_3_reads_as_default_not_custom()
    {
        var spec = MaxTelemetrySpec();
        RegistryTweakOperation.DefaultChoice(3, RegistryValueKind.DWord, exists: true, spec).Should().Be(1);
        RegistryTweakOperation.DefaultChoice(null, RegistryValueKind.Unknown, exists: false, spec)
            .Should().Be(RegistryTweakOperation.AbsentChoice);
        RegistryTweakOperation.DefaultChoice(1, RegistryValueKind.DWord, exists: true, spec).Should().BeNull("1 is the applied value");
        RegistryTweakOperation.DefaultChoice(2, RegistryValueKind.DWord, exists: true, spec).Should().BeNull("2 is a custom cap");
    }

    [Fact]
    public void Revert_puts_back_the_default_that_was_there()
    {
        var spec = MaxTelemetrySpec();
        RegistryTweakOperation.RevertValue(spec, 1).Should().Be(3);
        RegistryTweakOperation.RevertValue(spec, RegistryTweakOperation.AbsentChoice).Should().BeNull();
        // Nothing remembered (applied by an older build) or a tampered note: the spec's DefaultValue.
        RegistryTweakOperation.RevertValue(spec, null).Should().BeNull();
        RegistryTweakOperation.RevertValue(spec, 7).Should().BeNull();
    }

    [Fact]
    public void A_spec_without_other_defaults_reverts_to_its_default_value()
    {
        var spec = new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\X", "V", RegistryValueKind.DWord, 1, 0);
        RegistryTweakOperation.RevertValue(spec, null).Should().Be(0);
        RegistryTweakOperation.RevertValue(spec, 1).Should().Be(0);
    }
}

public class GpuAggregationTests
{
    private const string Luid = "luid_0x00000000_0x0001E92C";

    [Fact]
    public void Same_type_engines_use_the_busiest_not_the_sum()
    {
        var samples = new List<(string, double)>
        {
            ($"pid_1_{Luid}_phys_0_eng_2_engtype_Copy", 70),
            ($"pid_2_{Luid}_phys_0_eng_3_engtype_Copy", 60),
        };
        var result = PowerX.Core.Telemetry.GpuMetricsProvider.GroupEngineLoads(samples, []);
        result.Values.Single()["Copy"].Should().Be(70);
    }

    [Fact]
    public void Processes_on_one_engine_add_up()
    {
        var samples = new List<(string, double)>
        {
            ($"pid_1_{Luid}_phys_0_eng_0_engtype_3D", 20),
            ($"pid_2_{Luid}_phys_0_eng_0_engtype_3D", 25),
            ($"pid_2_{Luid}_phys_0_eng_1_engtype_3D", 5),
        };
        var result = PowerX.Core.Telemetry.GpuMetricsProvider.GroupEngineLoads(samples, []);
        result.Values.Single()["3D"].Should().Be(45);
    }

    [Fact]
    public void Engine_index_parses_only_digits()
    {
        PowerX.Core.Telemetry.GpuMetricsProvider.ParseIndex("pid_1_phys_0_eng_12_engtype_3D", "_eng_").Should().Be(12);
        PowerX.Core.Telemetry.GpuMetricsProvider.ParseIndex("pid_1_phys_3_eng_12_engtype_3D", "_phys_").Should().Be(3);
        PowerX.Core.Telemetry.GpuMetricsProvider.ParseIndex("luid_0x0_0x1_phys_0", "_eng_").Should().Be(-1);
    }

    [Fact]
    public void Two_identical_gpus_both_stay_and_a_virtual_copy_goes()
    {
        var list = new List<PowerX.Core.Interop.DxgiAdapter>
        {
            new("RTX 4090", 1, 24UL << 30, 0, 0, false),
            new("RTX 4090", 2, 24UL << 30, 0, 0, false),
            new("RTX 4090", 3, 0, 0, 0, false),           // indirect-display duplicate
            new("Microsoft Basic Render Driver", 4, 0, 0, 0, true),
        };
        var kept = PowerX.Core.Telemetry.GpuMetricsProvider.SelectRealAdapters(list);
        kept.Select(k => k.Adapter.Luid).Should().Equal(1, 2);
        kept.Select(k => k.Name).Should().Equal("RTX 4090", "RTX 4090 (2)");
    }
}

public class ReliabilityLanguageTests
{
    [Fact]
    public void A_german_crash_record_still_names_the_faulting_module()
    {
        var crash = new PowerX.Core.Diagnostics.ReliabilityRecord
        {
            When = DateTimeOffset.Now, Category = PowerX.Core.Diagnostics.ReliabilityCategory.AppFailure,
            Source = "Application Error", EventId = 1000,
            Message = "Name der fehlerhaften Anwendung: game.exe, Version: 1.0.0.0\r\nName des fehlerhaften Moduls: nvwgf2umx.dll\r\nAusnahmecode: 0xc0000005",
            InsertionStrings = ["game.exe", "1.0.0.0", "65f0", "nvwgf2umx.dll", "32.0", "65f1", "c0000005", "0000000000012345"],
        };
        PowerX.Core.Diagnostics.ReliabilityHistory.Summarize(crash).Should().Be("Crashed in nvwgf2umx.dll (0xc0000005)");
    }

    [Fact]
    public void A_localized_update_failure_keeps_its_error_code()
    {
        var update = new PowerX.Core.Diagnostics.ReliabilityRecord
        {
            When = DateTimeOffset.Now, Category = PowerX.Core.Diagnostics.ReliabilityCategory.Update,
            Source = "Microsoft-Windows-WindowsUpdateClient", EventId = 20, Failed = true,
            Message = "Installationsfehler: Fehler 0x80073D02 beim Installieren des folgenden Updates: X.",
        };
        PowerX.Core.Diagnostics.ReliabilityHistory.Summarize(update).Should().StartWith("Failed with error 0x80073D02: the app was in use");
        PowerX.Core.Diagnostics.ReliabilityHistory.Summarize(update with { Message = "x", InsertionStrings = ["0x80070103", "Driver"] })
            .Should().StartWith("Failed with error 0x80070103: the same or a newer driver");
    }

    [Theory]
    [InlineData("1603", true)]
    [InlineData("0", false)]
    [InlineData("3010", false)]
    public void MsiFailed_reads_the_status_insertion_string_in_any_language(string status, bool failed) =>
        PowerX.Core.Diagnostics.ReliabilityHistory.MsiFailed("MsiInstaller",
            "Windows Installer hat das Produkt installiert. Erfolgs- oder Fehlerstatus der Installation: " + status + ".",
            ["Produkt", "1.0", "1031", status, "Hersteller"], 1033).Should().Be(failed);

    [Theory]
    [InlineData("c0000005", "0xc0000005")]
    [InlineData("0x80070643", "0x80070643")]
    [InlineData("-1073741819", "0xc0000005")]
    [InlineData("5", null)]
    [InlineData("", null)]
    public void HexCode_normalizes_codes(string raw, string? expected) =>
        PowerX.Core.Diagnostics.ReliabilityHistory.HexCode(raw).Should().Be(expected);
}

public class DismSizeGroupingTests
{
    [Theory]
    [InlineData("1,000", 1000)]
    [InlineData("1.000", 1000)]
    [InlineData("1.234.567", 1234567)]
    [InlineData("1 234,56", 1234.56)]
    [InlineData("1\u00A0234,56", 1234.56)]
    [InlineData("1'234.5", 1234.5)]
    [InlineData("7,9", 7.9)]
    public void Lone_separators_are_read_by_their_digit_count(string raw, double expected)
    {
        PowerX.Core.Diagnostics.ComponentStore.TryParseSize(raw, out var v).Should().BeTrue();
        v.Should().BeApproximately(expected, 0.0001);
    }

    [Fact]
    public void A_space_grouped_size_is_read_whole()
    {
        var info = PowerX.Core.Diagnostics.ComponentStore.Parse("Actual Size of Component Store : 1 234,50 MB\r\nShared with Windows : 7.95 GB");
        info.ActualSizeBytes.Should().Be((long)(1234.5 * 1024 * 1024));
        info.SharedWithWindowsBytes.Should().Be((long)(7.95 * 1024 * 1024 * 1024));
    }
}

public class RestoreTargetsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"px-restore-{Guid.NewGuid():N}");

    public RestoreTargetsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class FixedOperation(TweakState state) : ITweakOperation
    {
        public TweakState Detect(TweakContext c) => state;
        public TweakOutcome Apply(TweakContext c) => TweakOutcome.Ok(TweakState.Applied);
        public TweakOutcome Revert(TweakContext c) => TweakOutcome.Ok(TweakState.Default);
        public bool Verify(TweakContext c) => true;
    }

    private static TweakDefinition Def(string id, TweakState state) => new()
    {
        Id = id, Name = id, Category = "Test", WhatItDoes = "a", WhyYouMightWant = "b", Downside = "c",
        Risk = TweakRisk.Low, Operation = new FixedOperation(state),
    };

    private static PowerX.Core.Transactions.ChangeRecord Rec(string id, PowerX.Core.Transactions.ChangeAction a, string result) => new()
    {
        TweakId = id, TweakName = id, Action = a, Success = true, PreviousState = "Default", ResultingState = result,
        Timestamp = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public void Undo_belongs_to_the_exact_last_apply_in_log_order_even_after_a_clock_change()
    {
        var first = Rec("t.mine", PowerX.Core.Transactions.ChangeAction.Apply, "Applied");
        var last = first with { Timestamp = first.Timestamp.AddMinutes(-10) };
        var engine = new TweakEngine([Def("t.mine", TweakState.Applied)],
            new PowerX.Core.Transactions.ChangeLog(Path.Combine(_dir, "empty.jsonl")));

        var targets = engine.RestoreRecords([first, last], new TweakContext(26100, IsElevated: true, DryRun: true));
        targets.Should().ContainSingle().Which.Should().BeSameAs(last);
    }

    [Fact]
    public void Restore_reverts_only_what_powerx_applied_and_is_still_on()
    {
        string path = Path.Combine(_dir, "change-history.jsonl");
        File.WriteAllLines(path, new[]
        {
            Rec("t.mine", PowerX.Core.Transactions.ChangeAction.Apply, "Applied"),
            Rec("t.reverted", PowerX.Core.Transactions.ChangeAction.Apply, "Applied"),
            Rec("t.reverted", PowerX.Core.Transactions.ChangeAction.Revert, "Default"),
            Rec("t.undone-elsewhere", PowerX.Core.Transactions.ChangeAction.Apply, "Applied"),
        }.Select(r => System.Text.Json.JsonSerializer.Serialize(r)));

        var engine = new TweakEngine(
        [
            Def("t.mine", TweakState.Applied),
            Def("t.reverted", TweakState.Applied),           // on again, but not by PowerX
            Def("t.undone-elsewhere", TweakState.Default),
            Def("t.windows-default", TweakState.Applied),    // never touched by PowerX
        ], new PowerX.Core.Transactions.ChangeLog(path));

        engine.RestoreTargets(new TweakContext(26100, IsElevated: true, DryRun: true)).Should().Equal("t.mine");
    }
}
