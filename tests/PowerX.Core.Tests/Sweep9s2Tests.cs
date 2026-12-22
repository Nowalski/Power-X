using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public sealed class Sweep9s2Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"px-s2-{Guid.NewGuid():N}");

    public Sweep9s2Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static ChangeRecord Rec(string id, ChangeAction a, string previous, string result) => new()
    {
        TweakId = id, TweakName = id, Action = a, Success = true, PreviousState = previous,
        ResultingState = result, Timestamp = DateTimeOffset.UnixEpoch,
    };

    private ChangeLog Write(params ChangeRecord[] records)
    {
        string path = Path.Combine(_dir, "h.jsonl");
        File.WriteAllLines(path, records.Select(r => System.Text.Json.JsonSerializer.Serialize(r)));
        return new ChangeLog(path);
    }

    [Fact]
    public void A_profile_run_over_a_setting_windows_already_had_does_not_make_it_powerx_s_to_undo()
        => Write(Rec("t", ChangeAction.Apply, "Applied", "Applied")).RevertableChanges().Should().BeEmpty();

    [Fact]
    public void A_no_op_apply_after_a_revert_does_not_bring_the_tweak_back()
        => Write(
                Rec("t", ChangeAction.Apply, "Default", "Applied"),
                Rec("t", ChangeAction.Revert, "Applied", "Default"),
                Rec("t", ChangeAction.Apply, "Applied", "Applied"))   // Windows had turned it on again
            .RevertableChanges().Should().BeEmpty();

    [Fact]
    public void The_restart_sentence_names_every_scope()
    {
        new RestartScopeSummary(false, false, false, false).Sentence().Should().BeNull();
        new RestartScopeSummary(false, true, false, true).Sentence()
            .Should().Be("To take full effect: restart Windows Explorer, restart the PC.");
    }

    [Fact]
    public void A_refusal_while_elevated_does_not_ask_for_elevation()
    {
        RegistryTweakOperation.DeniedReason(elevated: false).Should().Contain("elevation required");
        RegistryTweakOperation.DeniedReason(elevated: true).Should().Contain("even with administrator rights")
            .And.NotContain("elevation");
    }

    [Fact]
    public void Update_tasks_that_could_not_be_changed_are_not_reported_as_off()
    {
        var details = WindowsUpdateControl.ChangeDetails(true, [], [], [], "denied");
        details.Should().Contain("Not every update task could be turned off");
        WindowsUpdateControl.DisabledText(false, details).Should().NotContain("policy are off")
            .And.Contain("with the exceptions below");
        WindowsUpdateControl.DisabledText(false, null).Should().Contain("policy are off");
    }
}
