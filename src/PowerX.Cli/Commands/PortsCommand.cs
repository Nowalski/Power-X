using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using Spectre.Console;

namespace PowerX.Cli.Commands;

/// <summary>
/// <c>powerx ports</c>: the listening TCP ports and bound UDP endpoints, the program that owns
/// each, and whether it is reachable from the network (bound to something other than
/// loopback). The same data as the Network page's listening-ports view. Read-only.
/// </summary>
internal static class PortsCommand
{
    private const string Usage = "powerx ports [--exposed] [--tcp | --udp] [--json]";

    public static int Run(string[] args)
    {
        var a = CliArgs.Parse(args, flags: ["--exposed", "--tcp", "--udp", "--json"]);
        a.OneOf("--tcp", "--udp");
        if (Cli.Check(a, Usage) is { } bad) return bad;

        var all = ConnectionProvider.Enumerate(ProcessNames());
        if (all.Count == 0)
        {
            // Windows itself always has ports open, so an empty list is a failed read, not good news.
            Cli.Err.MarkupLine("[red]error:[/] Windows did not give the list of connections and ports.");
            return ExitCodes.Failed;
        }
        var ports = Filter(ConnectionProvider.ListeningPorts(all),
            a.Has("--exposed"), a.Has("--tcp") ? "TCP" : a.Has("--udp") ? "UDP" : null);

        if (a.Has("--json")) return Cli.Json(CliJson.Ports(ports));

        if (ports.Count == 0)
        {
            AnsiConsole.MarkupLine(a.Has("--exposed")
                ? "[green]Nothing is listening on a network-reachable address.[/]"
                : "[grey]No listening ports found.[/]");
            return ExitCodes.Ok;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Proto");
        table.AddColumn(new TableColumn("Port").RightAligned());
        table.AddColumn("Address");
        table.AddColumn(new TableColumn("PID").RightAligned());
        table.AddColumn("Process");
        table.AddColumn("Reachable");
        foreach (var c in ports)
            table.AddRow(
                c.Protocol,
                c.LocalPort.ToString(),
                Markup.Escape(c.LocalAddress),
                c.Pid.ToString(),
                Markup.Escape(c.ProcessName),
                c.Exposed ? "[yellow]network[/]" : "[grey]this PC only[/]");
        AnsiConsole.Write(table);

        int exposed = ports.Count(c => c.Exposed);
        AnsiConsole.MarkupLine($"[grey]{ports.Count} listening, {exposed} reachable from the network. "
            + "Whether the firewall lets traffic in is a separate question: see powerx firewall.[/]");
        return ExitCodes.Ok;
    }

    /// <summary>Only network-reachable sockets, and/or one protocol family (TCP covers TCPv6).</summary>
    internal static IReadOnlyList<NetworkConnection> Filter(IEnumerable<NetworkConnection> ports, bool exposedOnly, string? protocol) => ports
        .Where(c => !exposedOnly || c.Exposed)
        .Where(c => protocol is null || c.Protocol.StartsWith(protocol, StringComparison.Ordinal))
        .ToList();

    /// <summary>PID to process name, as the Network page names them. Readable without elevation.</summary>
    private static Dictionary<int, string> ProcessNames() =>
        new ProcessProvider().Enumerate().Processes
            .GroupBy(p => p.Pid)
            .ToDictionary(g => g.Key, g => g.First().Name);
}
