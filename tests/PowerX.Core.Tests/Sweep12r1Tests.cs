using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Startup;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Regressions from the twelfth sweep: autostart entries, task triggers, SmartScreen.</summary>
public sealed class Sweep12r1Tests
{
    [Fact]
    public void A_debugger_seen_through_both_registry_views_is_one_finding()
    {
        var found = AutostartHijacks.Analyze(new AutostartValues
        {
            Debuggers = [("sethc.exe", "cmd.exe")],
            Debuggers32 = [("SETHC.exe", "cmd.exe"), ("osk.exe", "cmd.exe")],
        });

        found.Should().HaveCount(2);
        found.Should().ContainSingle(f => f.Target == "sethc.exe").Which.Location.Should().NotContain("WOW6432Node");
        found.Should().ContainSingle(f => f.Target == "osk.exe");
    }

    [Theory]
    [InlineData("<TimeTrigger><Repetition><Interval>PT1H</Interval></Repetition></TimeTrigger>", "every hour")]
    [InlineData("<TimeTrigger><Repetition><Interval>PT15M</Interval><Duration>P1D</Duration></Repetition></TimeTrigger>", "once (then every 15 minutes)")]
    [InlineData("<LogonTrigger><Repetition><Interval>PT90M</Interval></Repetition></LogonTrigger>", "at logon (then every 90 minutes)")]
    [InlineData("<TimeTrigger><Repetition><Interval>soon</Interval></Repetition></TimeTrigger>", "once")]
    [InlineData("<WnfStateChangeTrigger />", "on a system change")]
    public void A_repeating_task_is_not_shown_as_running_once(string trigger, string expected) =>
        Parse(trigger).Triggers.Should().Be(expected);

    [Fact]
    public void A_task_whose_sign_in_trigger_is_off_does_not_start_at_sign_in()
    {
        var p = Parse("<LogonTrigger><Enabled>false</Enabled></LogonTrigger><IdleTrigger><Enabled>true</Enabled></IdleTrigger>");

        p.IsLogonOrBoot.Should().BeFalse();
        p.Triggers.Should().Be("on idle");
    }

    [Theory]
    [InlineData("RequireAdmin")]
    [InlineData("Warn")]
    public void SmartScreen_switched_on_reads_as_the_Windows_default(string value)
    {
        var field = typeof(RegistryTweakOperation).GetField("_values",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var op = TweakCatalog.Default.Single(t => t.Id == "security.disable-smartscreen").Operation;
        var spec = ((RegistryValueSpec[])field.GetValue(op)!).Single(v => v.Name == "SmartScreenEnabled");

        var choice = RegistryTweakOperation.DefaultChoice(value, RegistryValueKind.String, exists: true, spec);

        choice.Should().NotBeNull();
        RegistryTweakOperation.RevertValue(spec, choice).Should().Be(value);
    }

    private static TaskXml.Parsed Parse(string triggers) => TaskXml.Parse(
        $"<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers>{triggers}</Triggers></Task>")!;
}
