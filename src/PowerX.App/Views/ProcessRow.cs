using System.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PowerX.App.Services;
using PowerX.Core.Processes;
using FontWeight = Windows.UI.Text.FontWeight;

namespace PowerX.App.Views;

/// <summary>What a slot in the process list shows.</summary>
public enum ProcessRowKind
{
    /// <summary>One process: a whole line in the flat list, or a group of one.</summary>
    Process,

    /// <summary>Several processes with one name, folded into one line with a chevron.</summary>
    Group,

    /// <summary>A process inside an expanded group, indented under it.</summary>
    Child,

    /// <summary>A section title: Apps, Background processes, Windows processes.</summary>
    Section,
}

/// <summary>
/// One visible position ("slot") in the process list, not one process. Each refresh writes the
/// entry that now sorts into this position into it, so the list's items never move, appear or
/// disappear unless the number of lines changes; only the values in a row change, as in Task
/// Manager. That is also why <see cref="Pid"/> and <see cref="Key"/> are settable and
/// change-notifying: code that acts on a process must copy what it means at the moment the user
/// picked it, not hold on to the slot.
/// Hand-rolled INPC to keep it WinRT-marshalling friendly (no toolkit source-gen).
/// </summary>
public sealed class ProcessRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private ProcessRowKind _kind = ProcessRowKind.Process;
    private string _key = "";
    private int _pid;
    private string _name = "";
    private string _displayName = "";
    private string _countText = "";
    private string _pidText = "";
    private string _tip = "";
    private double _cpu;
    private string _cpuText = "";
    private string _workingSet = "";
    private string _io = "";
    private string _threads = "";
    private string _gpuText = "";
    private Brush? _gpuHeat;
    private Brush? _countBrush = AppResources.Brush("TextFillColorSecondaryBrush");
    private double _cpuOpacity = 1, _ioOpacity = 1, _gpuOpacity = 1;
    private Brush? _cpuHeat;
    private Brush? _memHeat;
    private Brush? _ioHeat;
    private Brush? _cpuBar;
    private FontWeight _cpuWeight = FontWeights.Normal;
    private FontWeight _memWeight = FontWeights.Normal;
    private FontWeight _nameWeight = FontWeights.Normal;
    private Thickness _nameMargin = new(12, 0, 0, 0);
    private ImageSource? _icon;
    private string _monogram = "";
    private Brush? _monogramBrush;
    private string _chevronGlyph = "";
    private Visibility _chevronVisibility = Visibility.Collapsed;
    private Visibility _iconVisibility = Visibility.Collapsed;
    private Visibility _monogramVisibility = Visibility.Visible;
    private Visibility _cellsVisibility = Visibility.Visible;
    private Visibility _sectionVisibility = Visibility.Collapsed;
    private string _sectionTitle = "";

    // The raw figures the texts above were made from, so texts are only formatted again when
    // they move (a slot usually holds the same entry with the same memory as last time).
    private double _cpuRaw = double.NaN;
    private ulong _memRaw = ulong.MaxValue;
    private double _ioRaw = double.NaN;
    private ulong _totalRam;
    private int _threadsRaw = -1;
    private double _gpuRaw = -1;
    private bool _hung;
    private int _memberCount = -1;
    private bool _expanded;
    private string? _monogramFor;

    public ProcessRowKind Kind { get => _kind; private set => Set(ref _kind, value); }

    /// <summary>"p:PID" for a process, "g:section:name" for a group, "s:N" for a section title.
    /// Selection and the held order are kept by key.</summary>
    public string Key { get => _key; private set => Set(ref _key, value); }

    /// <summary>The process this line acts on: itself, or a group's main process.</summary>
    public int Pid { get => _pid; private set => Set(ref _pid, value); }

    /// <summary>The executable name.</summary>
    public string Name { get => _name; private set => Set(ref _name, value); }
    public string DisplayName { get => _displayName; private set => Set(ref _displayName, value); }
    public string CountText { get => _countText; private set => Set(ref _countText, value); }
    public string PidText { get => _pidText; private set => Set(ref _pidText, value); }
    public string Tip { get => _tip; private set => Set(ref _tip, value); }
    public double Cpu { get => _cpu; private set => Set(ref _cpu, value); }
    public string CpuText { get => _cpuText; private set => Set(ref _cpuText, value); }
    public string WorkingSet { get => _workingSet; private set => Set(ref _workingSet, value); }
    public string Io { get => _io; private set => Set(ref _io, value); }
    public string Threads { get => _threads; private set => Set(ref _threads, value); }
    public string GpuText { get => _gpuText; private set => Set(ref _gpuText, value); }
    public Brush? GpuHeat { get => _gpuHeat; private set => Set(ref _gpuHeat, value); }
    public Brush? CountBrush { get => _countBrush; private set => Set(ref _countBrush, value); }
    /// <summary>Lower for a value that says "nothing", so the ones that say something stand out.</summary>
    public double CpuOpacity { get => _cpuOpacity; private set => Set(ref _cpuOpacity, value); }
    public double IoOpacity { get => _ioOpacity; private set => Set(ref _ioOpacity, value); }
    public double GpuOpacity { get => _gpuOpacity; private set => Set(ref _gpuOpacity, value); }
    private const double Dim = 0.62;
    public Brush? CpuHeat { get => _cpuHeat; private set => Set(ref _cpuHeat, value); }
    public Brush? MemHeat { get => _memHeat; private set => Set(ref _memHeat, value); }
    public Brush? IoHeat { get => _ioHeat; private set => Set(ref _ioHeat, value); }
    public Brush? CpuBar { get => _cpuBar; private set => Set(ref _cpuBar, value); }
    public FontWeight CpuWeight { get => _cpuWeight; private set => Set(ref _cpuWeight, value); }
    public FontWeight MemWeight { get => _memWeight; private set => Set(ref _memWeight, value); }
    public FontWeight NameWeight { get => _nameWeight; private set => Set(ref _nameWeight, value); }
    public Thickness NameMargin { get => _nameMargin; private set => Set(ref _nameMargin, value); }
    public ImageSource? Icon { get => _icon; private set => Set(ref _icon, value); }
    public string Monogram { get => _monogram; private set => Set(ref _monogram, value); }
    public Brush? MonogramBrush { get => _monogramBrush; private set => Set(ref _monogramBrush, value); }
    public string ChevronGlyph { get => _chevronGlyph; private set => Set(ref _chevronGlyph, value); }
    public Visibility ChevronVisibility { get => _chevronVisibility; private set => Set(ref _chevronVisibility, value); }
    public Visibility IconVisibility { get => _iconVisibility; private set => Set(ref _iconVisibility, value); }
    public Visibility MonogramVisibility { get => _monogramVisibility; private set => Set(ref _monogramVisibility, value); }
    public Visibility CellsVisibility { get => _cellsVisibility; private set => Set(ref _cellsVisibility, value); }
    public Visibility SectionVisibility { get => _sectionVisibility; private set => Set(ref _sectionVisibility, value); }
    public string SectionTitle { get => _sectionTitle; private set => Set(ref _sectionTitle, value); }

    public bool IsSection => _kind == ProcessRowKind.Section;
    public bool IsGroup => _kind == ProcessRowKind.Group;

    /// <summary>1 while this slot holds the entry the user selected, else 0. The page keeps the
    /// selection by key and sets this on whichever slot holds it (see ProcessesPage).</summary>
    private double _selectionOpacity;
    public double SelectionOpacity { get => _selectionOpacity; set => Set(ref _selectionOpacity, value); }

    /// <summary>Show a section title ("Apps (6)").</summary>
    public void ShowSection(int index, string title)
    {
        Kind = ProcessRowKind.Section;
        Key = $"s:{index}";
        Pid = 0;
        Name = "";
        SectionTitle = title;
        SectionVisibility = Visibility.Visible;
        CellsVisibility = Visibility.Collapsed;
        CpuBar = ProcessVisuals.Transparent;
    }

    /// <summary>Show one process: a line of its own (<paramref name="child"/> false) or a line
    /// inside an expanded group.</summary>
    public void ShowProcess(ProcessInfo p, string display, ImageSource? icon, ulong totalRam, bool child, bool grouped, double? gpu, bool hung)
    {
        // A slot usually shows the same process as on the last refresh: the texts made from its
        // PID and names are only formatted again when those change, not for every row every tick.
        bool sameProcess = (_kind is ProcessRowKind.Process or ProcessRowKind.Child) && _pid == p.Pid && _key.Length > 0;
        bool sameNames = sameProcess && _name == p.Name && _displayName == display;
        Kind = child ? ProcessRowKind.Child : ProcessRowKind.Process;
        if (!sameProcess)
        {
            Key = $"p:{p.Pid}";
            PidText = p.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!sameNames)
            Tip = display == p.Name ? $"{p.Name}  ·  PID {p.Pid}" : $"{display}\n{p.Name}  ·  PID {p.Pid}";
        Pid = p.Pid;
        Name = p.Name;
        DisplayName = display;
        ShowCount("", hung);
        NameWeight = FontWeights.Normal;
        // In the grouped view a single process lines up with the groups' names (past the chevron
        // column); a child is indented one step further, as under a Task Manager app.
        // (The name grid's 8 px column spacing still applies before the collapsed chevron.)
        NameMargin = new Thickness(child ? 32 : grouped ? 20 : 4, 0, 0, 0);
        ChevronVisibility = Visibility.Collapsed;
        SetGpu(gpu);
        SetCells(p.CpuPercent, p.WorkingSetBytes, p.IoBytesPerSec, p.ThreadCount, totalRam);
        SetIcon(icon, display);
    }

    /// <summary>Show a group of processes with one name, folded or expanded.</summary>
    public void ShowGroup(ProcessGroup g, string display, ImageSource? icon, ulong totalRam, bool expanded, double? gpu, bool hung)
    {
        // As in ShowProcess: format the key, count and tip only when they would read differently.
        bool sameGroup = _kind == ProcessRowKind.Group && _key.AsSpan(2).SequenceEqual(g.Key);
        bool sameTexts = sameGroup && _memberCount == g.Members.Count && _name == g.Name && _displayName == display;
        Kind = ProcessRowKind.Group;
        if (!sameGroup) Key = $"g:{g.Key}";
        if (!sameTexts)
        {
            _memberCount = g.Members.Count;
            Tip = $"{display}\n{g.Members.Count} processes of {g.Name}";
        }
        if (!sameTexts || hung != _hung) ShowCount($"({g.Members.Count})", hung);
        Pid = g.Main.Pid;
        Name = g.Name;
        DisplayName = display;
        PidText = "";
        NameWeight = FontWeights.SemiBold;
        NameMargin = new Thickness(4, 0, 0, 0);
        ChevronVisibility = Visibility.Visible;
        _expanded = expanded;
        ChevronGlyph = expanded ? "" : "";
        SetGpu(gpu);
        SetCells(g.CpuPercent, g.WorkingSetBytes, g.IoBytesPerSec, g.ThreadCount, totalRam);
        SetIcon(icon, display);
    }

    private void SetIcon(ImageSource? icon, string display)
    {
        SectionVisibility = Visibility.Collapsed;
        CellsVisibility = Visibility.Visible;
        Icon = icon;
        IconVisibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
        MonogramVisibility = icon is null ? Visibility.Visible : Visibility.Collapsed;
        if (icon is null && _monogramFor != display)
        {
            _monogramFor = display;
            Monogram = ProcessVisuals.Monogram(display);
            MonogramBrush = ProcessVisuals.MonogramBrush(display);
        }
    }

    private void SetCells(double cpu, ulong mem, double io, int threads, ulong totalRam)
    {
        bool ramChanged = totalRam != _totalRam;
        _totalRam = totalRam;

        if (cpu != _cpuRaw)
        {
            _cpuRaw = cpu;
            Cpu = Math.Round(cpu, 1);
            CpuText = cpu < 0.05 ? "—" : $"{cpu:0.0}%";
            CpuHeat = Design.CpuHeat(cpu);
            CpuOpacity = cpu < 0.05 ? Dim : 1;
            CpuWeight = cpu >= 20 ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (ramChanged || mem != _memRaw)
        {
            _memRaw = mem;
            WorkingSet = Fmt.Bytes(mem);
            double memScaled = MemPercent(mem, totalRam) * 3.5; // working sets are small vs total RAM; exaggerate for the wash
            MemHeat = Design.MemHeat(memScaled);
            MemWeight = memScaled >= 40 ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (io != _ioRaw)
        {
            _ioRaw = io;
            Io = Fmt.Rate(io);
            IoOpacity = io < 1 ? Dim : 1;
            // About 2.5 MB/s starts the wash, 50 MB/s and up is full.
            IoHeat = Design.DiskHeat(io / (1024 * 1024) * 2);
        }

        if (threads != _threadsRaw)
        {
            _threadsRaw = threads;
            Threads = threads.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // The left bar tracks the greater of CPU load and a scaled memory share, so a process
        // that's hogging either resource stands out while scrolling.
        CpuBar = Design.CpuBar(Math.Max(cpu, MemPercent(mem, totalRam) * 2.2));
    }

    /// <param name="gpu">Null when Windows does not report it, which reads as a dash like zero: the
    /// column's header then says so.</param>
    private void SetGpu(double? gpu)
    {
        double value = gpu ?? 0;
        if (value == _gpuRaw) return;
        _gpuRaw = value;
        GpuText = value < 0.05 ? "—" : $"{value:0.0}%";
        GpuHeat = Design.GpuHeat(value);
        GpuOpacity = value < 0.05 ? Dim : 1;
    }

    /// <summary>The count after a group's name, and "Not responding" when a window of it hangs.</summary>
    private void ShowCount(string count, bool hung)
    {
        _hung = hung;
        CountText = !hung ? count : count.Length == 0 ? "Not responding" : count + "  Not responding";
        CountBrush = AppResources.Brush(hung ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    /// <summary>What a screen reader says for the row: a list item without a name of its own reads
    /// its content's text, which was this class's name.</summary>
    public override string ToString() => IsSection
        ? SectionTitle
        : $"{DisplayName}, {(IsGroup ? $"{_memberCount} processes, {(_expanded ? "expanded" : "collapsed")}" : $"PID {PidText}")}, CPU {(_cpuRaw < 0.05 ? "idle" : CpuText)}, memory {WorkingSet}, I/O {Io}, GPU {(_gpuRaw < 0.05 ? "idle" : GpuText)}{(_hung ? ", not responding" : "")}";

    public ulong WorkingSetBytes => _memRaw == ulong.MaxValue ? 0 : _memRaw;

    private static double MemPercent(ulong workingSet, ulong totalRam) =>
        totalRam == 0 ? 0 : 100.0 * workingSet / totalRam;

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
