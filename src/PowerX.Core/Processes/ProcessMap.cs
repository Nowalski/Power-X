namespace PowerX.Core.Processes;

public enum ProcessMapMetric { Cpu, Memory }

public enum ProcessMapKind { Program, Others, System, Idle }

/// <summary>One block of the map. <see cref="Value"/> is a percentage of the processor, or bytes.</summary>
public sealed record ProcessMapBlock(ProcessMapKind Kind, string Name, double Value, int Processes, int MainPid);

/// <summary>Processes as areas: which programs the processor's time or the memory goes to.</summary>
public static class ProcessMap
{
    /// <summary>
    /// The largest programs (same-name processes together) and one block for the rest. For the
    /// processor the blocks fill the whole of it: what no process accounts for is Windows itself
    /// (interrupts and the like) and what is left is idle.
    /// <para>Memory is private memory, the part no other process shares. Working sets count shared
    /// pages once per process, so as areas they would add up to more than there is.</para>
    /// </summary>
    /// <param name="totalCpu">The processor's total use, or null when it is not known.</param>
    public static IReadOnlyList<ProcessMapBlock> Build(ProcessSnapshot snapshot, ProcessMapMetric metric, double? totalCpu, int max = 40)
    {
        // A missing process list must not attribute the whole CPU load to Windows.
        if (snapshot.Processes.Count == 0) return [];
        double Of(ProcessInfo p) => metric == ProcessMapMetric.Cpu ? p.CpuPercent : p.PrivateBytes;
        var programs = snapshot.Processes.Where(p => p.Pid > 0)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessMapBlock(ProcessMapKind.Program, g.Key, g.Sum(Of), g.Count(), g.MaxBy(Of)!.Pid))
            .Where(b => b.Value > 0)
            .OrderByDescending(b => b.Value).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var blocks = programs.Take(max).ToList();
        if (programs.Count > max)
        {
            var rest = programs.Skip(max).ToList();
            blocks.Add(new ProcessMapBlock(ProcessMapKind.Others, "Others", rest.Sum(b => b.Value), rest.Sum(b => b.Processes), 0));
        }
        if (metric == ProcessMapMetric.Cpu && totalCpu is { } total)
        {
            double used = programs.Sum(b => b.Value);
            // Under half a percent is the difference between two clocks, not something to show.
            if (total - used >= 0.5) blocks.Add(new ProcessMapBlock(ProcessMapKind.System, "Windows (interrupts and other)", total - used, 0, 0));
            double idle = 100 - Math.Max(total, used);
            if (idle > 0) blocks.Add(new ProcessMapBlock(ProcessMapKind.Idle, "Idle", idle, 0, 0));
        }
        return [.. blocks.OrderByDescending(b => b.Value)];   // the layout wants the largest first
    }
}
