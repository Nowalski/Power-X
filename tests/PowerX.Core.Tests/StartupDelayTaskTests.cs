using System.Xml.Linq;
using FluentAssertions;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The start-up delay task for an all-users (HKLM Run) entry used to be registered for the admin
/// who added the delay, so the program stopped starting for everyone else. These check the task
/// definition itself, built without the real Task Scheduler.
/// </summary>
public class StartupDelayTaskTests
{
    private static readonly XNamespace Ns = StartupDelay.TaskNamespace;

    private static StartupDelay.DelayTaskSpec Spec(bool allUsers, string args = "--tray") => new(
        EntryName: "Contoso Sync",
        Program: @"C:\Program Files\Contoso\sync.exe",
        Arguments: args,
        WorkingDirectory: @"C:\Program Files\Contoso",
        Seconds: 60,
        AllUsers: allUsers,
        UserId: allUsers ? null : @"PC\alice");

    private static XElement Root(StartupDelay.DelayTaskSpec spec) => XDocument.Parse(StartupDelay.BuildTaskXml(spec)).Root!;

    [Fact]
    public void A_scan_reads_the_delay_folder_once_and_keeps_missing_programs_eligible_for_undo()
    {
        var missing = new StartupEntry
        {
            Name = "Contoso Sync", Command = "missing.exe", Source = StartupSource.RunMachine,
            Enabled = false, Broken = true,
        };
        var entries = Enumerable.Range(0, 50).Select(i => missing with { Name = $"Other {i}" })
            .Append(missing with { Source = StartupSource.RunMachine32 }).Append(missing);
        int reads = 0;
        var result = StartupDelay.ReadDelayed(entries, () =>
        {
            reads++;
            return new Dictionary<string, string>
            {
                [StartupDelay.TaskPathFor(missing)] = StartupDelay.BuildTaskXml(Spec(allUsers: true)),
            };
        });

        reads.Should().Be(1);
        result.Value.Should().ContainSingle().Which.Should().Be(missing);
    }

    [Fact]
    public void An_unreadable_delay_folder_is_different_from_an_empty_folder()
    {
        StartupDelay.ReadDelayed([], () => throw new UnauthorizedAccessException()).HasValue.Should().BeFalse();
        StartupDelay.ReadDelayed([], () => new Dictionary<string, string>()).Value.Should().BeEmpty();
    }

    [Fact]
    public void An_all_users_delay_runs_for_every_member_of_Users_with_no_specific_user()
    {
        var task = Root(Spec(allUsers: true));

        var trigger = task.Element(Ns + "Triggers")!.Elements().Should().ContainSingle().Subject;
        trigger.Name.LocalName.Should().Be("LogonTrigger");
        trigger.Element(Ns + "UserId").Should().BeNull("an unscoped logon trigger fires for whoever signs in");
        trigger.Element(Ns + "Delay")!.Value.Should().Be("PT60S");

        var principal = task.Element(Ns + "Principals")!.Elements(Ns + "Principal").Should().ContainSingle().Subject;
        principal.Element(Ns + "GroupId")!.Value.Should().Be("S-1-5-32-545");
        principal.Element(Ns + "UserId").Should().BeNull("the task must not be tied to the admin who created it");
        principal.Element(Ns + "RunLevel")!.Value.Should().Be("LeastPrivilege");

        task.Element(Ns + "Settings")!.Element(Ns + "MultipleInstancesPolicy")!.Value
            .Should().Be("Parallel", "one user's running copy must not stop the next user's from starting");

        StartupDelay.LogonTypeFor(allUsers: true).Should().Be(4, "TASK_LOGON_GROUP");
    }

    [Fact]
    public void A_per_user_delay_stays_scoped_to_the_current_user()
    {
        var task = Root(Spec(allUsers: false));

        task.Element(Ns + "Triggers")!.Element(Ns + "LogonTrigger")!.Element(Ns + "UserId")!.Value.Should().Be(@"PC\alice");
        var principal = task.Element(Ns + "Principals")!.Element(Ns + "Principal")!;
        principal.Element(Ns + "UserId")!.Value.Should().Be(@"PC\alice");
        principal.Element(Ns + "GroupId").Should().BeNull();
        principal.Element(Ns + "LogonType")!.Value.Should().Be("InteractiveToken");
        principal.Element(Ns + "RunLevel")!.Value.Should().Be("LeastPrivilege");

        StartupDelay.LogonTypeFor(allUsers: false).Should().Be(3, "TASK_LOGON_INTERACTIVE_TOKEN");
    }

    [Fact]
    public void A_per_user_delay_without_a_user_is_refused()
    {
        var act = () => StartupDelay.BuildTaskXml(Spec(allUsers: false) with { UserId = null });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void The_action_runs_the_program_with_its_arguments_escaped()
    {
        var spec = Spec(allUsers: true, args: "--profile \"A & B\" <x>");
        var exec = Root(spec).Element(Ns + "Actions")!.Element(Ns + "Exec")!;
        exec.Element(Ns + "Command")!.Value.Should().Be(@"C:\Program Files\Contoso\sync.exe");
        exec.Element(Ns + "Arguments")!.Value.Should().Be("--profile \"A & B\" <x>");
        exec.Element(Ns + "WorkingDirectory")!.Value.Should().Be(@"C:\Program Files\Contoso");

        // The task list reads the same XML back.
        var parsed = TaskXml.Parse(StartupDelay.BuildTaskXml(spec))!;
        parsed.Action.Should().Be("C:\\Program Files\\Contoso\\sync.exe --profile \"A & B\" <x>");
        parsed.IsLogonOrBoot.Should().BeTrue();
        parsed.Author.Should().Be("PowerX");

        Root(Spec(allUsers: false, args: "")).Element(Ns + "Actions")!.Element(Ns + "Exec")!
            .Element(Ns + "Arguments").Should().BeNull();
    }

    [Theory]
    [InlineData(StartupSource.RunMachine, true)]
    [InlineData(StartupSource.RunMachine32, true)]
    [InlineData(StartupSource.RunUser, false)]
    public void Only_HKLM_Run_entries_get_an_all_users_task(StartupSource source, bool allUsers)
    {
        var e = new StartupEntry { Name = "x", Command = "x.exe", Source = source, Enabled = true };
        StartupDelay.IsAllUsers(e).Should().Be(allUsers);
    }

    [Fact]
    public void Both_generations_of_older_tasks_are_still_found()
    {
        var e = new StartupEntry { Name = "Contoso Sync", Command = "x.exe", Source = StartupSource.RunMachine32, Enabled = false };
        var names = StartupDelay.DelayTaskNames(e, path => path switch
        {
            @"\PowerX\Delayed - Contoso Sync" or @"\PowerX\Delayed - Contoso Sync (all users, 32-bit)" => LegacyXml(true),
            _ => null,
        }, _ => false, _ => null);
        names.Should().BeEquivalentTo("Delayed - Contoso Sync", "Delayed - Contoso Sync (all users, 32-bit)");
    }

    [Theory]
    [InlineData(StartupSource.RunMachine)]
    [InlineData(StartupSource.RunMachine32)]
    [InlineData(StartupSource.RunUser)]
    public void Names_that_clean_up_the_same_get_distinct_tasks_and_only_the_original_claims_an_old_task(StartupSource source)
    {
        var a = new StartupEntry { Name = "Sync:A", Command = "x.exe", Source = source, Enabled = false };
        var b = a with { Name = "Sync?A" };
        StartupDelay.LegacyTaskNameFor(a).Should().Be(StartupDelay.LegacyTaskNameFor(b));
        StartupDelay.TaskPathFor(a).Should().NotBeEquivalentTo(StartupDelay.TaskPathFor(b));
        StartupDelay.TaskPathFor(a).Should().BeEquivalentTo(StartupDelay.TaskPathFor(a with { Name = "sync:a" }));

        var spec = Spec(StartupDelay.IsAllUsers(a)) with { EntryName = a.Name };
        if (!spec.AllUsers) spec = spec with { UserId = $@"{Environment.UserDomainName}\{Environment.UserName}" };
        string xml = StartupDelay.BuildTaskXml(spec);
        string? Read(string path) => path == @"\PowerX\Delayed - Sync_A" ? xml : null;
        StartupDelay.DelayTaskNames(a, Read, _ => true, _ => null).Should().Equal("Delayed - Sync_A");
        StartupDelay.DelayTaskNames(b, Read, _ => true, _ => null).Should().BeEmpty();
    }

    [Fact]
    public void A_long_name_keeps_its_identity_past_the_display_limit()
    {
        var e = new StartupEntry { Name = new string('X', 300), Command = "x.exe", Source = StartupSource.RunMachine, Enabled = false };
        string path = StartupDelay.TaskPathFor(e);
        path.Length.Should().BeLessThan(260);
        path.Should().NotBe(StartupDelay.TaskPathFor(e with { Name = e.Name + "1" }));
        string xml = StartupDelay.BuildTaskXml(Spec(true) with { EntryName = e.Name });
        StartupDelay.DelayTaskNames(e, p => p == path ? xml : null, _ => false, _ => null)
            .Should().Equal(StartupDelay.TaskNameFor(e));
    }

    [Fact]
    public void Malformed_tasks_and_other_users_tasks_are_not_claimed()
    {
        var e = new StartupEntry { Name = "Contoso Sync", Command = "x.exe", Source = StartupSource.RunUser, Enabled = false };
        string other = StartupDelay.BuildTaskXml(Spec(false) with { UserId = $@"PC\{Guid.NewGuid():N}" });
        foreach (string xml in new[] { "<broken", "<Task/>", other, LegacyXml(true) })
            StartupDelay.DelayTaskNames(e, _ => xml, _ => true, _ => null).Should().BeEmpty();
    }

    [Fact]
    public void A_full_shortcut_buffer_is_never_treated_as_a_complete_path()
    {
        string path = @"C:\" + new string('x', 180) + @"\" + new string('y', 120) + ".exe";
        Interop.ShellLink.CompleteTarget(path[..259], () => path).Should().Be(path);
        Interop.ShellLink.CompleteTarget(path[..259], () => null).Should().BeNull();
        Interop.ShellLink.CompleteTarget("", () => path).Should().Be(path);
        Interop.ShellLink.CompleteTarget(@"C:\ok.exe", () => null).Should().Be(@"C:\ok.exe");
    }

    [Fact]
    public void Entries_with_the_same_name_in_different_Run_keys_get_different_tasks()
    {
        var names = new[] { StartupSource.RunUser, StartupSource.RunMachine, StartupSource.RunMachine32 }
            .Select(src => StartupDelay.TaskNameFor(new StartupEntry { Name = "Contoso Sync", Command = "x.exe", Source = src, Enabled = true }))
            .ToList();
        names.Should().OnlyHaveUniqueItems();
        names.Should().AllSatisfy(n => n.Should().StartWith("Delayed - Contoso Sync"));
    }

    private static string LegacyXml(bool allUsers) => StartupDelay.BuildTaskXml(Spec(allUsers));

    [Theory]
    // A task for the Users group was only made for an all-users entry.
    [InlineData(true, StartupSource.RunMachine, false, true)]
    [InlineData(true, StartupSource.RunMachine32, true, true)]
    [InlineData(true, StartupSource.RunUser, true, false)]
    // A single-user task is the per-user entry's when there is one by that name...
    [InlineData(false, StartupSource.RunUser, true, true)]
    [InlineData(false, StartupSource.RunMachine, true, false)]
    // ...otherwise an all-users entry delayed before all-users tasks ran for the group.
    [InlineData(false, StartupSource.RunMachine, false, true)]
    public void A_legacy_task_is_claimed_by_exactly_the_entry_it_was_made_for(bool groupTask, StartupSource source, bool userRunHasName, bool belongs)
    {
        var e = new StartupEntry { Name = "Contoso Sync", Command = "x.exe", Source = source, Enabled = true };
        StartupDelay.LegacyTaskBelongsTo(e, LegacyXml(groupTask), userRunHasName).Should().Be(belongs);
    }

    [Fact]
    public void Task_Scheduler_xml_with_a_UTF16_declaration_is_read()
    {
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" + LegacyXml(allUsers: true);
        var e = new StartupEntry { Name = "x", Command = "x.exe", Source = StartupSource.RunMachine, Enabled = true };
        StartupDelay.LegacyTaskBelongsTo(e, xml, userRunHasName: true).Should().BeTrue();
    }
}
