using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The start-up delay task for an all-users (HKLM Run) entry used to be registered for the admin
/// who added the delay, so the program stopped starting for everyone else. These check the task
/// definition itself, built without the real Task Scheduler, and that a removed REG_EXPAND_SZ Run
/// value is stashed raw and with its type.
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
    public void The_task_name_is_the_one_earlier_versions_used_so_their_tasks_are_still_found()
    {
        // A per-user entry keeps the "\PowerX\Delayed - <name>" form older versions registered;
        // an all-users one is found under that legacy name too (see LegacyTaskBelongsTo).
        var e = new StartupEntry { Name = "Contoso Sync", Command = "x.exe", Source = StartupSource.RunUser, Enabled = true };
        StartupDelay.TaskNameFor(e).Should().Be("Delayed - Contoso Sync");
        StartupDelay.TaskPathFor(e).Should().Be(@"\PowerX\Delayed - Contoso Sync");
        StartupDelay.LegacyTaskNameFor(e with { Source = StartupSource.RunMachine }).Should().Be("Delayed - Contoso Sync");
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

    [Fact]
    public void A_removed_REG_EXPAND_SZ_Run_value_is_stashed_raw_with_its_type()
    {
        const string runKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string backupKey = @"SOFTWARE\PowerX\RemovedRunOnce";
        string valueName = $"PowerXTest_{Guid.NewGuid():N}";
        string raw = $@"""%SystemRoot%\PowerXTestMissing\{Guid.NewGuid():N}\ghost.exe"" --flag";
        string backupName = $"HKCU\\{runKey}\\{valueName}";
        using (var k = Registry.CurrentUser.CreateSubKey(runKey, writable: true))
            k.SetValue(valueName, raw, RegistryValueKind.ExpandString);

        try
        {
            var entry = StartupProvider.Enumerate().First(e => e.Name == valueName);
            entry.Broken.Should().BeTrue();
            StartupProvider.Remove(entry).Success.Should().BeTrue();

            using var bak = Registry.CurrentUser.OpenSubKey(backupKey)!;
            bak.GetValueKind(backupName).Should().Be(RegistryValueKind.ExpandString);
            bak.GetValue(backupName, null, RegistryValueOptions.DoNotExpandEnvironmentNames).Should().Be(raw);
        }
        finally
        {
            using var k = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            k?.DeleteValue(valueName, throwOnMissingValue: false);
            using var bak = Registry.CurrentUser.OpenSubKey(backupKey, writable: true);
            bak?.DeleteValue(backupName, throwOnMissingValue: false);
        }
    }
}
