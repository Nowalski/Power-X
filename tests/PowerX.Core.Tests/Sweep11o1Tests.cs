using System.Diagnostics;
using FluentAssertions;
using PowerX.Core.Debloat;
using PowerX.Core.Processes;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Regressions from the eleventh sweep: profiles on Windows 10, app removal, ended processes.</summary>
public sealed class Sweep11o1Tests
{
    [Fact]
    public void A_profile_on_Windows_10_leaves_out_the_Windows_11_tweaks_instead_of_failing()
    {
        var engine = new TweakEngine(TweakCatalog.Default,
            new ChangeLog(Path.Combine(Path.GetTempPath(), $"px-{Guid.NewGuid():N}.jsonl")));
        var win10 = new TweakContext(WindowsBuild: 19045, IsElevated: true, DryRun: true);
        foreach (var profile in Profiles.All.Where(p => p.Tone != ProfileTone.Restore))
        {
            var (applicable, skipped) = engine.SplitByBuild(profile.TweakIds, win10);
            skipped.Should().Contain("start.disable-recommendations", "{0} has a Windows 11 tweak", profile.Id);
            applicable.Should().NotBeEmpty().And.OnlyContain(id => engine.Find(id)!.SupportsBuild(19045));
            applicable.Concat(skipped).Should().BeEquivalentTo(profile.TweakIds);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(null, true)]    // could not be checked: the warning stays
    public async Task An_app_that_new_accounts_never_get_is_removed_without_a_warning(bool? provisioned, bool warns)
    {
        var result = await AppInventory.RemoveAsync(() => Task.FromResult<string?>(null),
            () => Task.FromResult<string?>("not found"), null,
            () => provisioned ?? throw new UnauthorizedAccessException());
        result.Removed.Should().BeTrue();
        (result.Message is not null).Should().Be(warns);
    }

    [Fact]
    public void A_process_that_ended_while_its_handle_is_open_counts_as_ended()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var p = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1")
            { UseShellExecute = false, CreateNoWindow = true })!;
        _ = p.Handle;   // keeps the ended process, and its ID, in existence
        long? started = ProcessActions.StartTimeOf(p.Id);
        ProcessActions.EndTask(p.Id, started).Success.Should().BeTrue();
        p.WaitForExit(10_000).Should().BeTrue();

        var again = ProcessActions.EndTask(p.Id, started);
        again.Message.Should().Be(ProcessActions.AlreadyEnded);
        ProcessActions.Ended(again).Should().BeTrue();
    }
}
