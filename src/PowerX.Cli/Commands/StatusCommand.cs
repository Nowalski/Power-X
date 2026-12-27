using PowerX.Core.Diagnostics;
using PowerX.Core.Telemetry;
using Spectre.Console;

namespace PowerX.Cli.Commands;

internal static class StatusCommand
{
    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--json"]);
        if (Cli.Check(a, "powerx status [--json]") is { } bad) return bad;
        var info = SystemInfoProvider.Collect();
        if (a.Has("--json"))
        {
            var s = Sample(() => Thread.Sleep(1000));
            return Cli.Json(CliJson.Status(info, s.Cpu.Value, s.Memory.Value, s.Disk.Value, s.Gpu.Value, s.Network.Value));
        }

        var t = new Table().Border(TableBorder.Rounded).HideHeaders();
        t.AddColumn("k");
        t.AddColumn("v");
        t.AddRow("Windows", Markup.Escape($"{info.WindowsEdition}  ({info.DisplayVersion}, build {info.BuildString})"));
        t.AddRow("Architecture", Markup.Escape(info.Architecture));
        t.AddRow("Machine", Markup.Escape(info.MachineName) + (info.IsElevated ? "  [yellow](elevated)[/]" : ""));
        t.AddRow("CPU", Markup.Escape($"{info.CpuName}  · {info.LogicalProcessors} logical"));
        t.AddRow("Memory", Format.Bytes(info.TotalPhysicalMemory));
        if (info.InstallDate is { } d) t.AddRow("Installed", d.LocalDateTime.ToString("yyyy-MM-dd"));
        AnsiConsole.Write(new Panel(t).Header("[teal]System[/]").Border(BoxBorder.None));

        var ci = CpuInfo.Query();
        var cput = new Table().Border(TableBorder.Rounded).HideHeaders();
        cput.AddColumn("k"); cput.AddColumn("v");
        cput.AddRow("Processor", Markup.Escape(ci.Name));
        cput.AddRow("Topology", $"{ci.Packages} socket · {ci.PhysicalCores} cores · {ci.LogicalProcessors} threads" +
            (ci.IsHybrid ? $" ({ci.PerformanceCores}P + {ci.EfficiencyCores}E)" : "") +
            (ci.HyperThreading ? " · SMT on" : ""));
        cput.AddRow("Clock", $"base {ci.BaseClockMhz / 1000.0:0.00} GHz · max {ci.MaxClockMhz / 1000.0:0.00} GHz");
        if (ci.L3 is { } l3) cput.AddRow("Cache", $"L1 {Format.Bytes(ci.L1?.TotalBytes ?? 0)} · L2 {Format.Bytes(ci.L2?.TotalBytes ?? 0)} · L3 {Format.Bytes(l3.TotalBytes)}");
        // Windows answers "no" while a hypervisor holds the feature (Hyper-V, WSL 2, memory
        // integrity), which is when it is certainly on.
        cput.AddRow("Virtualization", ci.VirtualizationFirmwareEnabled ? "[green]enabled in firmware[/]"
            : ci.HypervisorPresent ? "[green]in use[/] by a hypervisor (Hyper-V, or this is a virtual machine)" : "[yellow]not enabled[/]");
        AnsiConsole.Write(new Panel(cput).Header("[teal]CPU[/]").Border(BoxBorder.None));

        var mh = MemoryHardware.Query();
        if (mh.Modules.Count > 0)
        {
            var mt = new Table().Border(TableBorder.Rounded);
            mt.AddColumn("Slot"); mt.AddColumn("Size"); mt.AddColumn("Type"); mt.AddColumn("Speed"); mt.AddColumn("Part");
            foreach (var dimm in mh.Modules)
                mt.AddRow(Markup.Escape(dimm.Slot), Format.Bytes(dimm.CapacityBytes), Markup.Escape(dimm.Type),
                    $"{(dimm.ConfiguredSpeedMtps > 0 ? dimm.ConfiguredSpeedMtps : dimm.SpeedMtps)} MT/s",
                    Markup.Escape($"{dimm.Manufacturer} {dimm.PartNumber}".Trim()));
            AnsiConsole.Write(new Panel(mt).Header(
                $"[teal]Memory[/]  {Markup.Escape(mh.DominantType)} · {mh.EffectiveSpeedMtps} MT/s · {mh.SlotsUsed}/{mh.SlotsTotal} slots").Border(BoxBorder.None));
        }

        var (c, m, dk, g, n) = Sample(() => AnsiConsole.Status().Start("Sampling (1s)...", _ => Thread.Sleep(1000)));

        var live = new Table().Border(TableBorder.Rounded);
        live.AddColumn("Metric");
        live.AddColumn(new TableColumn("Value").RightAligned());
        live.AddColumn("Detail");

        if (c.HasValue)
        {
            var cm = c.Value!;
            live.AddRow("CPU", Format.Heat(cm.TotalUsagePercent),
                $"kernel {cm.KernelUsagePercent:0.0}% · {cm.ProcessCount} procs · {cm.ThreadCount} threads");
            live.AddRow("Uptime", Format.Duration(cm.Uptime), "");
        }
        else
        {
            live.AddRow("CPU", "[grey]unavailable[/]", Markup.Escape(c.Detail ?? ""));
        }

        if (m.HasValue)
        {
            var mm = m.Value!;
            live.AddRow("Memory", Format.Heat(mm.UsedPercent),
                $"{Format.Bytes(mm.InUsePhysical)} / {Format.Bytes(mm.TotalPhysical)} · cached {Format.Bytes(mm.CachedApprox)}");
            live.AddRow("Commit", Format.Percent(mm.CommitPercent),
                $"{Format.Bytes(mm.CommitTotal)} / {Format.Bytes(mm.CommitLimit)}");
            if (mm.PagedPool > 0)
                live.AddRow("Kernel pool", "", $"paged {Format.Bytes(mm.PagedPool)} · non-paged {Format.Bytes(mm.NonPagedPool)}");
        }
        else
        {
            live.AddRow("Memory", "[grey]unavailable[/]", Markup.Escape(m.Detail ?? ""));
        }

        if (dk.Value is { } disks)
        {
            foreach (var du in disks.Disks)
                live.AddRow(Markup.Escape(du.Name), Format.Heat(du.ActivePercent),
                    Markup.Escape($"read {DiskRate(du.ReadBytesPerSec)} · write {DiskRate(du.WriteBytesPerSec)}"
                        + (du.ResponseMs is { } ms ? $" · {ms:0.0} ms" : "")));
        }
        else
        {
            live.AddRow("Disk", "[grey]unavailable[/]", Markup.Escape(dk.Detail ?? ""));
        }

        if (g.HasValue)
        {
            var gm = g.Value!;
            live.AddRow("GPU", Format.Heat(gm.UtilizationPercent),
                Markup.Escape($"{string.Join(" · ", gm.Engines.Take(3).Select(e => $"{e.Engine} {e.Percent:0}%"))} · VRAM {Format.Bytes(gm.DedicatedMemoryUsed)}"));
        }
        else
        {
            live.AddRow("GPU", "[grey]unavailable[/]", Markup.Escape(g.Detail ?? ""));
        }

        if (n.HasValue)
        {
            if (n.Quality == ProviderQuality.Approximate)
                live.AddRow("Network", "[yellow]partial[/]", Markup.Escape(n.Detail ?? ""));
            foreach (var iface in n.Value!.Interfaces.Where(i => i.IsUp)
                         .OrderByDescending(i => i.ReceiveBytesPerSec + i.SendBytesPerSec).Take(3))
                live.AddRow(Markup.Escape($"Net: {iface.Name}"), "",
                    Markup.Escape($"↓ {Format.Rate(iface.ReceiveBytesPerSec)}  ↑ {Format.Rate(iface.SendBytesPerSec)}  · {iface.Type} {(iface.LinkSpeedBps > 0 ? $"{iface.LinkSpeedBps / 1_000_000} Mbps" : "")}"));
        }

        else
        {
            live.AddRow("Network", "[grey]unavailable[/]", Markup.Escape(n.Detail ?? ""));
        }

        AnsiConsole.Write(new Panel(live).Header("[teal]Live[/]").Border(BoxBorder.None));
        return 0;

        static string DiskRate(double? value) => value is { } rate ? Format.Rate(rate) : "unavailable";
    }

    private static (ProviderResult<CpuMetrics> Cpu, ProviderResult<MemoryMetrics> Memory, ProviderResult<DiskMetrics> Disk,
        ProviderResult<GpuMetrics> Gpu, ProviderResult<NetworkMetrics> Network) Sample(Action wait)
    {
        var cpu = new CpuMetricsProvider();
        using var gpu = new GpuMetricsProvider();
        using var disk = new DiskMetricsProvider();
        var net = new NetworkMetricsProvider();
        // Rates need two readings: all the first ones, one wait, then all the second ones.
        gpu.Sample();
        disk.Sample();
        net.Sample();
        cpu.Sample();
        wait();
        return (cpu.Sample(), new MemoryMetricsProvider().Sample(), disk.Sample(), gpu.Sample(), net.Sample());
    }
}
