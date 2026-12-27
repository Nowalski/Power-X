using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.App.Controls;
using PowerX.App.Services;
using PowerX.Core.Processes;
using Windows.UI;

namespace PowerX.App.Views;

/// <summary>The process map: programs as areas, in place of the list.</summary>
public sealed partial class ProcessesPage
{
    // Areas that move every second cannot be read or clicked, so the map is redrawn every few
    // seconds, and not while the pointer is on it.
    private static readonly TimeSpan MapEvery = TimeSpan.FromSeconds(4);
    private long _mapDrawnAt;
    private bool _pointerOverMap;

    private bool MapShown => MapButton.IsChecked == true;

    private void Map_Click(object sender, RoutedEventArgs e)
    {
        bool map = MapShown;
        _pointerOverMap = false;   // a hidden map does not say the pointer left it
        MapView.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
        HeaderBorder.Visibility = List.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        // These work on the list.
        Filter.IsEnabled = GroupButton.IsEnabled = !map;
        if (map) EmptyText.Visibility = Visibility.Collapsed;
        UpdateCommandBar();
        // While frozen both show the frozen values.
        if ((FreezeButton.IsChecked == true ? _shownSnap : TelemetryHub.Instance.LastProcesses) is not { } snap) return;
        if (map) RenderMap(snap, force: true);
        else Render(snap, resort: true);
    }

    private void MapCpu_Click(object sender, RoutedEventArgs e) => ShowMetric(memory: false);
    private void MapMemory_Click(object sender, RoutedEventArgs e) => ShowMetric(memory: true);

    private void ShowMetric(bool memory)
    {
        MapCpu.IsChecked = !memory;
        MapMemory.IsChecked = memory;
        if (_shownSnap is { } snap) RenderMap(snap, force: true);
    }

    private void Map_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => PointerOverMap(true);
    private void Map_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => PointerOverMap(false);

    private void PointerOverMap(bool over)
    {
        _pointerOverMap = over;
        if (MapShown && _shownSnap is { } snap) UpdateSummary(snap);
    }

    private bool MapHeld => _pointerOverMap || Map.HasKeyboardFocus;

    private void RenderMap(ProcessSnapshot snap, bool force)
    {
        if (!force && MapHeld)
        {
            // Said at the top, since the tiles go on: "65% idle" stood under a CPU tile at 40%.
            UpdateSummary(snap);
            return;
        }
        if (!force && System.Diagnostics.Stopwatch.GetElapsedTime(_mapDrawnAt) < MapEvery) return;
        _mapDrawnAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Take(snap);
        UpdateSummary(snap);
        if (snap.Processes.Count == 0)
        {
            MapNote.Text = "The map will return when Windows reports the process list.";
            Map.SetItems([]);
            return;
        }

        bool memory = MapMemory.IsChecked == true;
        var blocks = ProcessMap.Build(snap, memory ? ProcessMapMetric.Memory : ProcessMapMetric.Cpu, _shownCpu).ToList();
        // On most PCs idle is nearly everything, and drawn it left the programs in a corner. It is
        // said in words instead.
        double idle = blocks.Where(b => b.Kind == ProcessMapKind.Idle).Sum(b => b.Value);
        blocks.RemoveAll(b => b.Kind == ProcessMapKind.Idle);
        string idleText = _shownCpu is null || memory ? "" : $"{idle:0}% of the processor is idle. ";
        MapNote.Text = blocks.Count == 0
            // An empty map under "this is what the rest is busy with" read as a failure.
            ? idleText + "No program is using enough to draw."
            : memory
            ? "Each area is the memory a program has to itself. Select a program for details."
            : idleText + "This is what the rest is busy with. Select a program for details.";
        double largest = blocks.Where(b => b.Kind == ProcessMapKind.Program).Select(b => b.Value).DefaultIfEmpty(0).Max();
        Map.SetItems(blocks.Select(b => Block(b, snap, memory, largest)).ToList());
    }

    private static TreemapItem Block(ProcessMapBlock b, ProcessSnapshot snap, bool memory, double largest)
    {
        string size = memory ? Fmt.Bytes((ulong)b.Value) : $"{b.Value:0.0}%";
        var visuals = ProcessVisuals.Instance;
        string name = snap.Processes.FirstOrDefault(p => b.MainPid > 0 && p.Pid == b.MainPid) is { } main
            ? visuals.DisplayName(b.Name, visuals.PathOf(main)) : b.Name;
        string detail = b.Processes > 1 ? $"{size} · {b.Processes} processes" : size;
        // The largest programs in the resource's full colour, small ones towards grey. In eighths:
        // the map keeps one brush per colour.
        double strength = b.Kind == ProcessMapKind.Program && largest > 0 ? Math.Ceiling(Math.Sqrt(b.Value / largest) * 8) / 8 : 0;
        Color to = Design.ResourceColor(memory ? ResourceKind.Memory : ResourceKind.Cpu);
        Color from = Color.FromArgb(0xFF, 0x5A, 0x64, 0x70);
        byte Mix(byte a, byte c) => (byte)(a + (c - a) * strength);
        var fill = new SolidColorBrush(Color.FromArgb(0xFF, Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B)));
        return new TreemapItem(name, detail, b.Value, fill, b.Kind == ProcessMapKind.Program ? b : null,
            b.Kind == ProcessMapKind.Program ? $"{name}\n{b.Name}\n{detail}" : null);
    }

    private async void Map_ItemInvoked(object? sender, TreemapItem item)
    {
        if (item.Tag is not ProcessMapBlock b || _shownSnap is not { } snap) return;
        var members = snap.Processes.Where(p => p.Pid > 0 && p.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (members.FirstOrDefault(p => p.Pid == b.MainPid) is not { } main) return;
        await ShowDetails(new ProcTarget(main.Pid, main.Name, item.Label, StartedAt(main),
            members.Count > 1 ? members.Select(m => (m.Pid, StartedAt(m))).ToList() : null));
    }
}
