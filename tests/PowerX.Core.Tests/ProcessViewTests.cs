using System.IO.Compression;
using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

public class ProcessViewTests
{
    private static ProcessInfo P(int pid, string name, double cpu = 0, ulong mb = 10, int session = 1) => new()
    {
        Pid = pid, ParentPid = 0, Name = name, SessionId = session, ThreadCount = 2, HandleCount = 10,
        BasePriority = 8, CpuPercent = cpu, WorkingSetBytes = mb * 1024 * 1024, PrivateBytes = mb * 1024 * 1024,
        IoBytesPerSec = 0, HardFaultDelta = 0, StartTime = null,
    };

    private static ProcessSnapshot Snap(params ProcessInfo[] ps) => new(ps, DateTimeOffset.Now, ps.Length, ps.Sum(p => p.ThreadCount));

    private static readonly ProcessSnapshot Sample = Snap(
        P(100, "chrome.exe", cpu: 2, mb: 300),
        P(104, "chrome.exe", cpu: 5, mb: 200),
        P(108, "chrome.exe", cpu: 0, mb: 100),
        P(200, "Spotify.exe", cpu: 1, mb: 150),
        P(300, "svchost.exe", cpu: 0.5, mb: 20, session: 0),
        P(304, "svchost.exe", cpu: 0, mb: 30, session: 0),
        P(400, "nvcontainer.exe", cpu: 0.2, mb: 40, session: 0),
        P(4, "System", cpu: 0.1, mb: 1, session: 0));

    private static ProcessViewOptions Opts(params int[] windowed) => new() { Windowed = windowed.ToHashSet() };

    [Fact]
    public void Splits_into_sections_in_fixed_order()
    {
        var v = ProcessView.Build(Sample, Opts(104, 200));
        v.Where(i => i.Kind == ProcessViewKind.Section).Select(i => i.Section)
            .Should().Equal(ProcessSection.Apps, ProcessSection.Background, ProcessSection.Windows);
        v.Single(i => i.Key == "n:chrome.exe").Section.Should().Be(ProcessSection.Apps, "one of its processes owns a window");
        v.Single(i => i.Key == "n:nvcontainer.exe").Section.Should().Be(ProcessSection.Background, "a third-party service is not part of Windows");
        v.Single(i => i.Key == "n:svchost.exe").Section.Should().Be(ProcessSection.Windows);
        v.Single(i => i.Key == "n:System").Section.Should().Be(ProcessSection.Windows);
    }

    [Fact]
    public void Groups_same_name_processes_and_sums_their_figures()
    {
        var chrome = ProcessView.Build(Sample, Opts(104)).Single(i => i.Key == "n:chrome.exe");
        chrome.Count.Should().Be(3);
        chrome.IsGroup.Should().BeTrue();
        chrome.CpuPercent.Should().Be(7);
        chrome.WorkingSetBytes.Should().Be(600UL * 1024 * 1024);
        chrome.Pids.Should().Equal(100, 104, 108);
        chrome.Pid.Should().Be(100);
    }

    [Fact]
    public void Expanded_group_lists_its_processes_sorted_under_it()
    {
        var v = ProcessView.Build(Sample, Opts(104) with { Expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome.exe" } }).ToList();
        int g = v.FindIndex(i => i.Key == "n:chrome.exe");
        v[g].IsExpanded.Should().BeTrue();
        v.Skip(g + 1).Take(3).Select(i => (i.Kind, i.Pid)).Should().Equal(
            (ProcessViewKind.Child, 104), (ProcessViewKind.Child, 100), (ProcessViewKind.Child, 108));
    }

    [Fact]
    public void Collapsed_section_keeps_its_heading_and_count_only()
    {
        var v = ProcessView.Build(Sample, Opts() with { Collapsed = new HashSet<ProcessSection> { ProcessSection.Windows } });
        var heading = v.Single(i => i.Key == "s:Windows");
        heading.Count.Should().Be(2);
        heading.IsExpanded.Should().BeFalse();
        v.Should().NotContain(i => i.Section == ProcessSection.Windows && i.Kind != ProcessViewKind.Section);
    }

    [Fact]
    public void Ungrouped_flat_list_has_one_line_per_process()
    {
        var v = ProcessView.Build(Sample, Opts() with { Group = false, Sections = false });
        v.Should().OnlyContain(i => i.Kind == ProcessViewKind.Item && i.Count == 1);
        v.Should().HaveCount(8);
        v[0].Pid.Should().Be(104, "highest CPU first");
    }

    [Fact]
    public void Filter_matches_name_or_pid_prefix()
    {
        ProcessView.Build(Sample, Opts() with { Filter = "spot", Sections = false }).Single().Name.Should().Be("Spotify.exe");
        ProcessView.Build(Sample, Opts() with { Filter = "30", Group = false, Sections = false }).Select(i => i.Pid).Should().BeEquivalentTo([300, 304]);
    }

    [Fact]
    public void Held_order_keeps_lines_in_place_and_puts_new_ones_after()
    {
        var o = Opts() with { Sections = false };
        var first = ProcessView.Build(Sample, o);
        var held = first.Select((i, n) => (i.Key, n)).ToDictionary(x => x.Key, x => x.n);

        // Spotify jumps to the top by CPU, and a new process appears.
        var next = Snap([.. Sample.Processes.Select(p => p.Pid == 200 ? p with { CpuPercent = 90 } : p), P(500, "new.exe", cpu: 50)]);
        var sorted = ProcessView.Build(next, o);
        sorted[0].Name.Should().Be("Spotify.exe");

        var kept = ProcessView.Build(next, o with { HeldOrder = held });
        kept.Take(first.Count).Select(i => i.Key).Should().Equal(first.Select(i => i.Key));
        kept[^1].Name.Should().Be("new.exe");
        kept.Single(i => i.Name == "Spotify.exe").CpuPercent.Should().Be(90, "figures still update while the order is held");
    }

    [Fact]
    public void Idle_processes_keep_a_steady_order_despite_cpu_noise()
    {
        var a = Snap(P(1, "a.exe", cpu: 0.01, mb: 5), P(2, "b.exe", cpu: 0.04, mb: 50));
        var b = Snap(P(1, "a.exe", cpu: 0.04, mb: 5), P(2, "b.exe", cpu: 0.01, mb: 50));
        var o = Opts() with { Sections = false };
        ProcessView.Build(a, o).Select(i => i.Name).Should().Equal(ProcessView.Build(b, o).Select(i => i.Name));
    }

    [Fact]
    public void Host_processes_with_windows_are_not_apps()
    {
        ProcessView.SectionOf(P(1, "explorer.exe"), hasWindow: true).Should().Be(ProcessSection.Windows);
        ProcessView.SectionOf(P(2, "Code.exe"), hasWindow: true).Should().Be(ProcessSection.Apps);
        ProcessView.SectionOf(P(3, "Code.exe"), hasWindow: false).Should().Be(ProcessSection.Background);
    }
}

public class PngTests
{
    [Fact]
    public void Encodes_a_valid_rgba_png()
    {
        var rgba = new byte[2 * 2 * 4];
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (byte)(i * 7);
        var png = Png.Encode(2, 2, rgba);

        png.Take(8).Should().Equal(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A);
        System.Text.Encoding.ASCII.GetString(png, 12, 4).Should().Be("IHDR");
        png[24].Should().Be(8);
        png[25].Should().Be(6);
        // IHDR CRC for a 2x2 RGBA image
        png.Skip(29).Take(4).Should().Equal(0x72, 0xB6, 0x0D, 0x24);

        int idatLen = (png[33] << 24) | (png[34] << 16) | (png[35] << 8) | png[36];
        System.Text.Encoding.ASCII.GetString(png, 37, 4).Should().Be("IDAT");
        using var z = new ZLibStream(new MemoryStream(png, 41, idatLen), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var rows = raw.ToArray();
        rows.Should().HaveCount(2 * (1 + 8));
        rows[0].Should().Be(0);
        rows.Skip(1).Take(8).Should().Equal(rgba.Take(8));
        System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4).Should().Be("IEND");
    }

    [Fact]
    public void Rejects_a_buffer_of_the_wrong_size() =>
        FluentActions.Invoking(() => Png.Encode(2, 2, new byte[3])).Should().Throw<ArgumentException>();
}
