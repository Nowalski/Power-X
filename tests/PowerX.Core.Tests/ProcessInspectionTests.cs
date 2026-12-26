using System.Security.Principal;
using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The read-only queries behind the process Details dialog: access probing, command line, user,
/// priority, parent and children, and the Authenticode check. Reads only the test host itself
/// and files that ship with Windows.
/// </summary>
public class ProcessInspectionTests
{
    private static readonly int Base = Environment.ProcessId + 200_000;
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private static ProcessInfo P(int pid, int parent, DateTimeOffset? started) => new()
    {
        Pid = pid, ParentPid = parent, Name = $"p{pid}",
        SessionId = 1, ThreadCount = 1, HandleCount = 1, BasePriority = 8,
        CpuPercent = 0, WorkingSetBytes = 0, PrivateBytes = 0, IoBytesPerSec = 0,
        HardFaultDelta = 0, StartTime = started,
    };

    private static ProcessSnapshot Snap(params ProcessInfo[] processes) =>
        new(processes, DateTimeOffset.UtcNow, processes.Length, processes.Length);

    [Fact]
    public void An_empty_sample_does_not_end_tracking_or_let_a_reused_pid_take_over()
    {
        var original = P(Base, 1, T0);
        long start = T0.ToFileTime();
        var gap = ProcessInspection.Live(Snap(), Base, start);
        gap.Info.Should().BeNull();
        gap.Exited.Should().BeFalse();
        ProcessInspection.Live(Snap(original), Base, start).Info.Should().BeSameAs(original);
        ProcessInspection.Live(Snap(P(Base, 1, null)), Base, start).Info.Should().BeNull();
        ProcessInspection.Live(Snap(P(Base + 4, 1, T0)), Base, start).Exited.Should().BeTrue();
        var reused = ProcessInspection.Live(Snap(P(Base, 1, T0.AddMinutes(1))), Base, start);
        reused.Info.Should().BeNull();
        reused.Exited.Should().BeTrue();
    }

    [Fact]
    public void Own_process_can_be_read_in_full()
    {
        ProcessInspection.Probe(Environment.ProcessId).Should().Be(ProcessAccess.Full);
    }

    [Fact]
    public void A_pid_reused_since_the_target_was_taken_counts_as_exited()
    {
        long? started = ProcessActions.StartTimeOf(Environment.ProcessId);
        started.Should().NotBeNull();
        ProcessInspection.Probe(Environment.ProcessId, started).Should().Be(ProcessAccess.Full);
        ProcessInspection.Probe(Environment.ProcessId, started!.Value - 1).Should().Be(ProcessAccess.Exited);
        ProcessInspection.CommandLine(Environment.ProcessId, started.Value - 1).Should().BeNull();
    }

    [Fact]
    public void A_process_that_does_not_exist_is_exited()
    {
        // PIDs are multiples of 4, so an odd one never names a process.
        ProcessInspection.Probe(Base * 4 + 3).Should().Be(ProcessAccess.Exited);
        ProcessInspection.CommandLine(Base * 4 + 3).Should().BeNull();
        ProcessInspection.UserOf(Base * 4 + 3).Should().BeNull();
        ProcessInspection.PriorityOf(Base * 4 + 3).Should().BeNull();
    }

    [Fact]
    public void Command_line_of_own_process_names_its_executable()
    {
        string? line = ProcessInspection.CommandLine(Environment.ProcessId);
        line.Should().NotBeNullOrEmpty();
        line.Should().Contain(Path.GetFileNameWithoutExtension(Environment.ProcessPath!));
    }

    [Theory]
    [InlineData(@"""C:\Program Files\App\app.exe"" --type=renderer  --lang=en", "--type=renderer --lang=en")]
    [InlineData(@"C:\Windows\system32\svchost.exe -k netsvcs -p -s Schedule", "-k netsvcs -p -s Schedule")]
    [InlineData(@"""C:\Program Files\App\app.exe""", "")]
    [InlineData(@"notepad.exe", "")]
    [InlineData(@"""unterminated quote", "")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void Arguments_drop_the_program_and_collapse_whitespace(string? line, string expected)
    {
        ProcessInspection.ArgumentsOf(line).Should().Be(expected);
    }

    [Fact]
    public void Long_arguments_are_cut_with_an_ellipsis()
    {
        string args = ProcessInspection.ArgumentsOf("app.exe " + new string('x', 200), max: 20);
        args.Should().HaveLength(20).And.EndWith("…");
    }

    [Fact]
    public void User_of_own_process_is_the_current_account()
    {
        ProcessInspection.UserOf(Environment.ProcessId).Should().BeEquivalentTo(WindowsIdentity.GetCurrent().Name);
    }

    [Fact]
    public void Priority_classes_map_to_names()
    {
        ProcessInspection.FromPriorityClass(0x20).Should().Be(ProcessPriority.Normal);
        ProcessInspection.FromPriorityClass(0x4000).Should().Be(ProcessPriority.BelowNormal);
        ProcessInspection.FromPriorityClass(0x100).Should().Be(ProcessPriority.Realtime);
        ProcessInspection.FromPriorityClass(0).Should().BeNull();
        ProcessInspection.Describe(ProcessPriority.AboveNormal).Should().Be("Above normal");
        ProcessInspection.PriorityOf(Environment.ProcessId).Should().NotBeNull();
    }

    [Fact]
    public void Parent_started_after_the_child_is_a_later_owner_of_the_pid()
    {
        var parent = P(Base, 1, T0);
        var child = P(Base + 4, Base, T0.AddMinutes(1));
        ProcessInspection.ParentOf(child, Snap(parent, child)).Should().Be(parent);

        var impostor = P(Base, 1, T0.AddMinutes(5));
        ProcessInspection.ParentOf(child, Snap(impostor, child)).Should().BeNull();
        ProcessInspection.ParentOf(child, Snap(child)).Should().BeNull();
    }

    [Fact]
    public void Children_skip_older_processes_and_the_process_itself()
    {
        var parent = P(Base, 1, T0);
        var late = P(Base + 8, Base, T0.AddMinutes(3));
        var early = P(Base + 4, Base, T0.AddMinutes(1));
        var stale = P(Base + 12, Base, T0.AddMinutes(-10));   // its parent was an earlier owner of the PID
        var self = P(Base + 16, Base + 16, T0);
        var snap = Snap(parent, late, early, stale, self);

        ProcessInspection.ChildrenOf(Base, snap).Select(p => p.Pid).Should().Equal(Base + 4, Base + 8);
        ProcessInspection.ChildrenOf(Base + 16, snap).Should().BeEmpty();
        ProcessInspection.ChildrenOf(Base + 999, snap).Should().BeEmpty();
    }

    [Fact]
    public void A_windows_executable_is_signed_by_microsoft()
    {
        string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var sig = FileSignature.Check(cmd);
        sig.Status.Should().Be(SignatureStatus.MicrosoftSigned);
        sig.Signer.Should().StartWith("Microsoft");
        sig.Describe().Should().StartWith("Signed by Microsoft");
    }

    [Fact]
    public void A_catalog_signed_windows_file_is_signed()
    {
        // Most of System32 carries no embedded signature; the catalogs vouch for it. Find one
        // such file among a few that usually are, and check the catalog path finds it.
        string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var verdicts = new[] { "notepad.exe", "kernel32.dll", "ntdll.dll", "user32.dll", "svchost.exe" }
            .Select(f => Path.Combine(sys, f)).Where(File.Exists)
            .Select(FileSignature.Check).ToList();
        verdicts.Should().NotBeEmpty();
        verdicts.Should().OnlyContain(v => v.Status == SignatureStatus.MicrosoftSigned);
    }

    [Fact]
    public void A_file_without_a_signature_is_unsigned()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PowerX.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "plain.exe");
        try
        {
            File.WriteAllBytes(file, [(byte)'M', (byte)'Z', 0, 0, 1, 2, 3, 4]);
            FileSignature.Check(file).Status.Should().Be(SignatureStatus.Unsigned);
            FileSignature.Check(file).Describe().Should().Be("Not signed");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_missing_file_is_unknown()
    {
        FileSignature.Check(null).Should().Be(SignatureInfo.Unknown);
        FileSignature.Check(@"C:\does\not\exist\nothing.exe").Status.Should().Be(SignatureStatus.Unknown);
    }

    [Fact]
    public void Verdicts_classify_by_result_and_signer()
    {
        FileSignature.Classify(0, "Microsoft Windows").Status.Should().Be(SignatureStatus.MicrosoftSigned);
        FileSignature.Classify(0, "Microsoftish Ltd").Status.Should().Be(SignatureStatus.Signed);
        FileSignature.Classify(0, null).Describe().Should().Be("Signed");
        FileSignature.Classify(FileSignature.TRUST_E_NOSIGNATURE, null).Status.Should().Be(SignatureStatus.Unsigned);
        FileSignature.Classify(FileSignature.TRUST_E_BAD_DIGEST, "Contoso").Status.Should().Be(SignatureStatus.Invalid);
    }
}
