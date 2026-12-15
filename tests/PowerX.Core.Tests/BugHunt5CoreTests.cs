using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Crash;
using PowerX.Core.Programs;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// Regressions from the fifth core bug hunt. Nothing here changes system state: the service test
/// only asks for a service that is always running (RpcSs) or one that does not exist, and the
/// cleanup test works in a fresh folder under %TEMP%.
/// </summary>
public class SplitCommandBoundaryTests
{
    [Theory]
    // An unquoted command whose ARGUMENTS end in .exe: the program is cmd.exe, not the whole line.
    [InlineData(@"C:\Windows\System32\cmd.exe /c start C:\Tools\app.exe", @"C:\Windows\System32\cmd.exe", @"/c start C:\Tools\app.exe")]
    // A script whose arguments name an .exe: split at the script, the earliest boundary.
    [InlineData(@"C:\Scripts\run.bat --app helper.exe --quiet", @"C:\Scripts\run.bat", "--app helper.exe --quiet")]
    // An extension inside a folder name is not a boundary.
    [InlineData(@"C:\Program Files\Acme.company\agent.exe -min", @"C:\Program Files\Acme.company\agent.exe", "-min")]
    [InlineData(@"C:\Tools\My.exe Files\tool.exe", @"C:\Tools\My.exe", @"Files\tool.exe")]
    [InlineData(@"C:\Program Files\App\uninstall.exe /S", @"C:\Program Files\App\uninstall.exe", "/S")]
    [InlineData(@"C:\Windows\System32\wusa.exe", @"C:\Windows\System32\wusa.exe", "")]
    public void Splits_at_the_earliest_program_extension(string command, string file, string args)
    {
        var (f, a) = InstalledPrograms.SplitCommand(command);
        f.Should().Be(file);
        a.Should().Be(args);
    }
}

public class WindowsUpdateResetStartTests
{
    [Fact]
    public void The_reset_restarts_services_through_the_scm()
    {
        var wu = CommandRunner.Jobs.Single(j => j.Title == "Reset Windows Update components");
        wu.Steps.Should().NotContain(s => s.File == "net.exe",
            "net start exits 2 for a service that is already running, which failed a reset that worked");
        wu.Steps.Where(s => s.File == "start").Select(s => s.Arguments)
            .Should().Equal("wuauserv", "cryptSvc", "bits", "msiserver");
        wu.Steps.Where(s => s.File == "start").Should().OnlyContain(s => s.AlwaysRun && s.InProcess != null);
    }

    [Fact]
    public void Starting_a_service_that_is_already_running_succeeds()
    {
        var lines = new List<string>();
        CommandRunner.StartService("RpcSs", TimeSpan.FromSeconds(5), lines.Add).Should().Be(0);
        lines.Should().ContainSingle().Which.Should().Contain("already running");
    }

    [Fact]
    public void Starting_a_service_that_does_not_exist_is_not_a_failure()
    {
        var lines = new List<string>();
        CommandRunner.StartService("PowerXNoSuchService" + Guid.NewGuid().ToString("N")[..8], TimeSpan.FromSeconds(5), lines.Add)
            .Should().Be(0);
        lines.Should().ContainSingle().Which.Should().Contain("not installed");
    }
}

public sealed class CleanupLongPathTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "px-longpath-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (Exception) { }
    }

    [Theory]
    [InlineData(@"C:\short\path.txt", @"C:\short\path.txt")]
    [InlineData(@"\\?\C:\already\prefixed", @"\\?\C:\already\prefixed")]
    public void Short_or_prefixed_paths_are_left_alone(string path, string expected)
        => CleanupScanner.ExtendedLengthPath(path).Should().Be(expected);

    [Fact]
    public void Long_paths_get_the_extended_prefix()
    {
        string deep = @"C:\" + string.Join('\\', Enumerable.Repeat(new string('d', 50), 6)) + @"\f.tmp";
        CleanupScanner.ExtendedLengthPath(deep).Should().Be(@"\\?\" + deep);

        string unc = @"\\server\share\" + string.Join('\\', Enumerable.Repeat(new string('d', 50), 6));
        CleanupScanner.ExtendedLengthPath(unc).Should().Be(@"\\?\UNC\server\share\" + unc[15..]);
    }

    [Fact]
    public void Files_deeper_than_MAX_PATH_are_cleaned()
    {
        string root = Path.Combine(_base, "cache");
        string deepDir = root;
        while (deepDir.Length < 300) deepDir = Path.Combine(deepDir, new string('n', 40));
        Directory.CreateDirectory(deepDir);
        string deepFile = Path.Combine(deepDir, "entry.tmp");
        File.WriteAllText(deepFile, "cache data");
        File.WriteAllText(Path.Combine(root, "shallow.tmp"), "cache data");
        deepFile.Length.Should().BeGreaterThan(260);

        var target = new CleanupTarget { Id = "test", Name = "test", Description = "test", Paths = [root] };
        var (_, deleted, failed) = CleanupScanner.Clean(target);

        failed.Should().Be(0);
        deleted.Should().Be(2);
        File.Exists(deepFile).Should().BeFalse();
        Directory.Exists(root).Should().BeTrue("the root itself is never removed");
        Directory.EnumerateFileSystemEntries(root).Should().BeEmpty("emptied sub-folders are removed too");
    }
}

public class BucketedRingNegativeTickTests
{
    private static long Sec(double s) => (long)(s * TimeSpan.TicksPerSecond);

    [Fact]
    public void Negative_ticks_fall_in_the_bucket_that_holds_them()
    {
        // The demo seed reaches an hour back from Environment.TickCount64, so within an hour of
        // boot its first samples are below zero. They must bucket like any other time.
        var r = new BucketedRing(4, TimeSpan.FromSeconds(10));
        r.Add(10, Sec(-15)); r.Add(20, Sec(-12));   // bucket [-20 s, -10 s) -> 15
        r.Add(40, Sec(-8)); r.Add(60, Sec(-1));     // bucket [-10 s, 0) -> 50
        r.Add(7, Sec(1));                           // open bucket [0, 10 s)
        r.Count.Should().Be(2);
        r.ToArray().Should().Equal(15, 50, 7);
    }
}

public class WerInsightNamingTests
{
    [Fact]
    public void A_report_without_an_app_name_or_path_still_names_something()
    {
        var w = new WerReport { EventType = "APPCRASH", When = DateTimeOffset.Now, ReportFolder = @"C:\x\AppCrash_1" };
        var insight = CrashScanner.FromWer(w, null, new CrashScanner.ScanOptions());
        insight.Subject.Should().Be("an application");
        insight.Facts[0].Should().StartWith("an application crashed");
    }

    [Fact]
    public void The_file_name_of_the_app_path_is_used_when_the_name_is_missing()
    {
        var w = new WerReport
        {
            EventType = "APPCRASH", When = DateTimeOffset.Now, ReportFolder = @"C:\x\AppCrash_2",
            AppPath = @"C:\Program Files\Acme\acme.exe",
        };
        CrashScanner.FromWer(w, null, new CrashScanner.ScanOptions()).Subject.Should().Be("acme.exe");
    }
}
