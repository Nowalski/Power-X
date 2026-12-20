using System.Text.Json;
using FluentAssertions;
using PowerX.Cli;
using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The Autoruns-style checks (Winlogon, IFEO, AppInit/AppCert, legacy load) over
/// hand-made registry values: nothing here reads or changes the registry.</summary>
public sealed class AutostartHijacksTests
{
    private const string Win = @"C:\Windows";

    [Fact]
    public void A_default_windows_install_reports_nothing()
    {
        var v = new AutostartValues
        {
            Shell = "explorer.exe",
            Userinit = @"C:\Windows\system32\userinit.exe,",
            Debuggers = [("sethc.exe", null), ("chrome.exe", "")],
            AppInitDlls = "",
            LoadAppInitDlls = 0,
        };
        AutostartHijacks.Analyze(v).Should().BeEmpty();
        HealthCheck.AutostartItems(new AutostartHijackReport { Findings = AutostartHijacks.Analyze(v) }).Should().BeEmpty();
    }

    [Theory]
    [InlineData("explorer.exe")]
    [InlineData("Explorer.EXE")]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"%SystemRoot%\explorer.exe")]
    [InlineData("\"explorer.exe\"")]
    public void Explorer_spellings_are_the_default_shell(string shell) =>
        AutostartHijacks.CheckShell(shell, AutostartHijacks.WinlogonKey, Win).Should().BeNull();

    [Fact]
    public void A_shell_with_something_next_to_explorer_is_high()
    {
        var h = AutostartHijacks.CheckShell(@"explorer.exe, C:\Users\x\AppData\evil.exe", AutostartHijacks.WinlogonKey, Win);
        h!.Severity.Should().Be(RecommendationImpact.High);
        h.Explanation.Should().Contain("next to Explorer");
        AutostartHijacks.CheckShell(@"C:\kiosk\app.exe", AutostartHijacks.WinlogonKey, Win)!.Explanation.Should().Contain("instead of the normal desktop");
    }

    [Fact]
    public void Any_per_user_shell_is_reported_even_explorer()
    {
        AutostartHijacks.CheckShell("explorer.exe", AutostartHijacks.UserWinlogonKey, Win)!.Title.Should().Contain("per-user");
        AutostartHijacks.CheckShell(null, AutostartHijacks.UserWinlogonKey, Win).Should().BeNull();
    }

    [Theory]
    [InlineData(@"C:\Windows\system32\userinit.exe,")]
    [InlineData(@"C:\WINDOWS\System32\userinit.exe")]
    [InlineData(@"%SystemRoot%\system32\userinit.exe,")]
    [InlineData("userinit.exe")]
    public void Userinit_defaults_report_nothing(string value) =>
        AutostartHijacks.CheckUserinit(value, Win).Should().BeNull();

    [Fact]
    public void An_extra_userinit_program_is_named()
    {
        var h = AutostartHijacks.CheckUserinit(@"C:\Windows\system32\userinit.exe,C:\ProgramData\svc.exe,", Win)!;
        h.Severity.Should().Be(RecommendationImpact.High);
        h.Explanation.Should().Contain(@"sign-in: C:\ProgramData\svc.exe.").And.Contain(@"C:\Windows\system32\userinit.exe,");
        h.Title.Should().StartWith("Something extra");
        AutostartHijacks.CheckUserinit(@"C:\evil\userinit.exe", Win)!.Title.Should().Contain("does not run");
    }

    [Fact]
    public void Ifeo_debuggers_are_graded()
    {
        var list = AutostartHijacks.CheckDebuggers(
        [
            ("sethc.exe", @"C:\Windows\System32\cmd.exe"),
            ("taskmgr.exe", "\"C:\\Tools\\procexp64.exe\""),
            ("MsMpEng.exe", "svchost.exe"),
            ("CompatTelRunner.exe", @"%windir%\System32\taskkill.exe"),
            ("myapp.exe", @"C:\Program Files\Windows Kits\10\Debuggers\x64\windbg.exe -g"),
            ("notepad.exe", @"C:\Program Files\Notepad++\notepad++.exe -notepadStyleCmdline -z"),
        ], AutostartHijacks.IfeoKey);

        list.Select(h => (h.Target, h.Severity)).Should().Equal(
            ("sethc.exe", RecommendationImpact.High),
            ("taskmgr.exe", RecommendationImpact.Low),
            ("MsMpEng.exe", RecommendationImpact.High),
            ("CompatTelRunner.exe", RecommendationImpact.Low),
            ("myapp.exe", RecommendationImpact.Low),
            ("notepad.exe", RecommendationImpact.Medium));
        list[0].Explanation.Should().Contain("sticky keys");
        list[0].Location.Should().EndWith(@"Image File Execution Options\sethc.exe");
        list[1].Title.Should().Be("procexp64.exe replaces Task Manager");
        list[5].Title.Should().Contain("notepad++.exe");
    }

    [Fact]
    public void A_task_manager_replacement_debugger_on_another_target_is_not_excused()
    {
        AutostartHijacks.CheckDebuggers([("utilman.exe", "procexp.exe")], AutostartHijacks.IfeoKey)
            .Single().Severity.Should().Be(RecommendationImpact.High);
        AutostartHijacks.CheckDebuggers([("osk.exe", "windbg.exe")], AutostartHijacks.IfeoKey)
            .Single().Severity.Should().Be(RecommendationImpact.High);
    }

    [Fact]
    public void AppInit_is_high_only_when_loading_is_on()
    {
        AutostartHijacks.CheckAppInit(@"C:\x\hook.dll", 1, AutostartHijacks.WindowsKey)!.Severity.Should().Be(RecommendationImpact.High);
        AutostartHijacks.CheckAppInit(@"C:\x\hook.dll", 0, AutostartHijacks.WindowsKey)!.Severity.Should().Be(RecommendationImpact.Low);
        AutostartHijacks.CheckAppInit(@"C:\x\hook.dll", null, AutostartHijacks.WindowsKey)!.Severity.Should().Be(RecommendationImpact.Low);
        AutostartHijacks.CheckAppInit("  ", 1, AutostartHijacks.WindowsKey).Should().BeNull();
        AutostartHijacks.CheckAppInit(null, 1, AutostartHijacks.WindowsKey).Should().BeNull();
    }

    [Fact]
    public void AppCert_and_legacy_load_values_are_reported()
    {
        AutostartHijacks.CheckAppCert([("x", @"C:\a.dll"), ("empty", "")]).Should().ContainSingle()
            .Which.Severity.Should().Be(RecommendationImpact.High);
        AutostartHijacks.CheckLegacyLoad(@"C:\Users\x\a.exe", "  ").Should().ContainSingle()
            .Which.ValueName.Should().Be("load");
        AutostartHijacks.CheckLegacyLoad(null, null).Should().BeEmpty();
    }

    [Theory]
    [InlineData(@"C:\Tools\procexp64.exe /e", "procexp64.exe")]
    [InlineData("\"C:\\Program Files\\X\\a b.exe\" -z", "a b.exe")]
    [InlineData(@"C:\Program Files\X\ab.exe -z", "ab.exe")]
    [InlineData("ntsd -d", "ntsd")]
    public void Program_name_of_a_debugger_command(string command, string expected) =>
        AutostartHijacks.ProgramName(command).Should().Be(expected);

    [Fact]
    public void Health_items_skip_low_findings_and_order_high_first()
    {
        var findings = AutostartHijacks.Analyze(new AutostartValues
        {
            Shell = "explorer.exe",
            Debuggers = [("taskmgr.exe", "procexp.exe"), ("foo.exe", "bar.exe")],
            Debuggers32 = [("sethc.exe", "cmd.exe")],
        });
        findings.Select(f => f.Severity).Should().Equal(RecommendationImpact.High, RecommendationImpact.Medium, RecommendationImpact.Low);
        findings[0].Location.Should().Contain("WOW6432Node");

        var items = HealthCheck.AutostartItems(new AutostartHijackReport { Findings = findings });
        items.Should().HaveCount(2);
        items[0].Category.Should().Be("Security");
        items[0].Detail.Should().Contain("value Debugger: cmd.exe");
    }

    [Fact]
    public void Autoruns_json_is_camel_case_and_round_trips()
    {
        var report = new AutostartHijackReport
        {
            Findings = AutostartHijacks.CheckDebuggers([("sethc.exe", "cmd.exe \"quoted\"")], AutostartHijacks.IfeoKey),
            Checked = [AutostartHijacks.IfeoKey],
            Errors = ["x: denied"],
        };
        using var doc = JsonDocument.Parse(CliJson.Autoruns(report));
        var f = doc.RootElement.GetProperty("findings")[0];
        f.GetProperty("kind").GetString().Should().Be("imageFileDebugger");
        f.GetProperty("severity").GetString().Should().Be("high");
        f.GetProperty("value").GetString().Should().Be("cmd.exe \"quoted\"");
        f.GetProperty("target").GetString().Should().Be("sethc.exe");
        doc.RootElement.GetProperty("checked")[0].GetString().Should().Be(AutostartHijacks.IfeoKey);
        doc.RootElement.GetProperty("errors").GetArrayLength().Should().Be(1);
    }
}
