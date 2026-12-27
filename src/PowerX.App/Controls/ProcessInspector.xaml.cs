using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using Windows.UI;

namespace PowerX.App.Controls;

/// <summary>One loaded module (DLL) in the Details dialog's list.</summary>
public sealed record ModuleRow(string Name, string Folder, string Path);

/// <summary>
/// The process Details dialog's content: a header (icon, friendly name, executable, PID,
/// signature and token badges), then Overview, File, Command line, Parent and children and
/// Modules cards. For a group it shows a picker of the group's processes and the rest of the
/// dialog follows the one picked.
/// <para>
/// Read-only. Everything that needs a process handle or reads a file (token, command line,
/// version resource, Authenticode, module list) runs on the thread pool; the live figures come
/// from TelemetryHub's snapshot. A process that cannot be read says so instead of showing
/// blanks, and one that exits while the dialog is open is marked as exited.
/// </para>
/// </summary>
public sealed partial class ProcessInspector : UserControl, IDisposable
{
    /// <summary>A process of a group, as the picker lists it.</summary>
    private sealed record Member(int Pid, long? StartedAt, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly Lazy<bool> SelfElevated = new(PrivilegeCheck.IsElevated);

    private static readonly string[] DemoModules =
    [
        "ntdll.dll", "KERNEL32.DLL", "KERNELBASE.dll", "USER32.dll", "win32u.dll", "GDI32.dll", "gdi32full.dll",
        "msvcp_win.dll", "ucrtbase.dll", "ADVAPI32.dll", "msvcrt.dll", "sechost.dll", "RPCRT4.dll", "combase.dll",
        "SHELL32.dll", "ole32.dll", "OLEAUT32.dll", "bcrypt.dll", "CRYPT32.dll", "WS2_32.dll", "dwmapi.dll", "uxtheme.dll",
    ];

    private readonly string _groupName;
    private readonly List<Member> _members = [];
    private readonly IDisposable? _subscription;
    private int _pid;
    private long? _startedAt;
    private string _name;
    private string? _path;
    private string? _commandLine;
    private int _version;
    private bool _exited;
    private bool _disposed;
    private bool _pickerQuiet;
    private MetricRing _cpu = new(90);
    private MetricRing _mem = new(90);
    private List<ModuleRow> _modules = [];

    /// <param name="pid">The process to show first.</param>
    /// <param name="name">Its executable name.</param>
    /// <param name="startedAt">Its start time (FILETIME), so a PID reused since then reads as exited.</param>
    /// <param name="members">For a group, every process in it; the picker lists them.</param>
    public ProcessInspector(int pid, string name, long? startedAt = null, IReadOnlyList<(int Pid, long? StartedAt)>? members = null)
    {
        InitializeComponent();
        _groupName = name;
        _name = name;

        CpuChart.Resource = ResourceKind.Cpu;
        CpuChart.MaxLabel = "100%";
        CpuChart.Slots = 90;
        MemChart.Resource = ResourceKind.Memory;
        MemChart.Slots = 90;

        if (members is { Count: > 1 }) BuildPicker(pid, members);

        Loaded += OnLoaded;
        ProcessVisuals.Instance.Changed += OnVisualsChanged;
        Show(pid, startedAt);
        _subscription = TelemetryHub.Instance.Subscribe(OnTick);
    }

    // ---------------------------------------------------------------- layout

    private XamlRoot? _root;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Fit();
        if (_root is null && XamlRoot is { } root)
        {
            _root = root;
            root.Changed += OnRootChanged;
        }
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Fit();

    /// <summary>As wide as the dialog allows (ProcessesPage raises ContentDialogMaxWidth) and as
    /// tall as the window leaves room for; the cards scroll inside.</summary>
    private void Fit()
    {
        if (XamlRoot is not { } root) return;
        Width = Math.Clamp(root.Size.Width - 120, 340, 792);
        Height = Math.Clamp(root.Size.Height - 190, 300, 720);
    }

    // ---------------------------------------------------------------- group picker

    private void BuildPicker(int pid, IReadOnlyList<(int Pid, long? StartedAt)> members)
    {
        var byPid = TelemetryHub.Instance.LastProcesses?.Processes.ToDictionary(p => p.Pid);
        var ordered = members
            .Select(m => (m.Pid, m.StartedAt, Info: PickerInfo(byPid, m.Pid, m.StartedAt)))
            .OrderByDescending(m => m.Info?.WorkingSetBytes ?? 0).ThenBy(m => m.Pid)
            .ToList();
        foreach (var m in ordered) _members.Add(new Member(m.Pid, m.StartedAt, Label(m.Pid, m.Info, null)));

        GroupBar.Visibility = Visibility.Visible;
        GroupLabel.Text = $"One of {_members.Count} {_groupName} processes";
        _pickerQuiet = true;
        GroupPicker.ItemsSource = _members.ToList();
        GroupPicker.SelectedIndex = _members.FindIndex(m => m.Pid == pid);
        _pickerQuiet = false;

        if (!DemoData.Active) _ = LoadPickerHintsAsync();
    }

    private static ProcessInfo? PickerInfo(Dictionary<int, ProcessInfo>? byPid, int pid, long? startedAt)
    {
        var info = byPid?.GetValueOrDefault(pid);
        return DemoData.Active || startedAt == info?.StartTime?.ToFileTime() ? info : null;
    }

    private static string Label(int pid, ProcessInfo? info, string? args)
    {
        string label = info is null ? $"PID {pid}" : $"PID {pid}  ·  {Fmt.Bytes(info.WorkingSetBytes)}";
        return string.IsNullOrEmpty(args) ? label : $"{label}  ·  {args}";
    }

    /// <summary>The arguments of each member ("--type=renderer", "-s Schedule") are what tell
    /// them apart; read them in the background and add them to the labels.</summary>
    private async Task LoadPickerHintsAsync()
    {
        var members = _members.ToArray();
        var hints = await Task.Run(() => members.ToDictionary(m => m.Pid, m => m.StartedAt is > 0
            ? ProcessInspection.ArgumentsOf(ProcessInspection.CommandLine(m.Pid, m.StartedAt), 70) : ""));
        if (_disposed || GroupPicker.IsDropDownOpen) return;
        var byPid = TelemetryHub.Instance.LastProcesses?.Processes.ToDictionary(p => p.Pid);
        for (int i = 0; i < _members.Count; i++)
        {
            var m = _members[i];
            var info = PickerInfo(byPid, m.Pid, m.StartedAt);
            _members[i] = m with { Label = Label(m.Pid, info, info is null ? null : hints.GetValueOrDefault(m.Pid)) };
        }
        int selected = GroupPicker.SelectedIndex;
        _pickerQuiet = true;
        GroupPicker.ItemsSource = _members.ToList();
        GroupPicker.SelectedIndex = selected;
        _pickerQuiet = false;
    }

    private void GroupPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pickerQuiet || GroupPicker.SelectedItem is not Member m || m.Pid == _pid) return;
        _name = _groupName;
        Show(m.Pid, m.StartedAt);
        Body.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>Show another process (a parent or child link), keeping the picker in step.</summary>
    private void Navigate(ProcessInfo target)
    {
        int pid = target.Pid;
        _name = target.Name;   // kept when it has exited meanwhile, instead of the last one's name
        Show(pid, target.StartTime?.ToFileTime());
        if (GroupBar.Visibility == Visibility.Visible)
        {
            _pickerQuiet = true;
            GroupPicker.SelectedIndex = _members.FindIndex(m => m.Pid == pid);
            _pickerQuiet = false;
        }
        Body.ChangeView(null, 0, null, disableAnimation: true);
    }

    // ---------------------------------------------------------------- loading

    private void Show(int pid, long? startedAt)
    {
        int version = ++_version;
        _pid = pid;
        _exited = false;
        _cpu = new MetricRing(90);
        _mem = new MetricRing(90);
        _commandLine = null;
        _modules = [];

        _startedAt = startedAt;
        var (info, exited) = ProcessInspection.Live(TelemetryHub.Instance.LastProcesses, pid, DemoData.Active ? null : startedAt);
        _startedAt ??= info?.StartTime?.ToFileTime();
        _name = info?.Name ?? _name;
        try { _path = info is not null ? ProcessVisuals.Instance.PathOf(info) : null; }
        catch (Exception) { _path = null; }

        HeaderExe.Text = _name;
        HeaderPid.Text = $"PID {pid}";
        UpdateIdentity();
        Badges.Children.Clear();
        Badges.Visibility = Visibility.Collapsed;
        Notice.IsOpen = false;
        Notice.Visibility = Visibility.Collapsed;
        AboutText.Visibility = Visibility.Collapsed;

        // The figures belong to one process. Opening a link to one that is no longer running left the
        // previous process's numbers here, under a notice saying they were this one's.
        foreach (var t in new[] { StatCpu, StatMem, StatPrivate, StatIo, StatThreads, StatHandles }) t.Text = "—";
        CpuChart.SetData([], 100);
        MemChart.MaxLabel = null;
        MemChart.SetData([], 1);
        foreach (var t in new[] { ValPriority, ValStarted, ValCpuTime, ValUser, ValSession, ValIntegrity, ValPath, ValDescription, ValCompany, ValVersion, ValSignature })
            t.Text = "…";
        ValCommandLine.Text = "…";
        CopyPathButton.IsEnabled = OpenLocationButton.IsEnabled = CopyCmdButton.IsEnabled = false;
        ModuleSearch.Text = "";
        ModuleSearch.IsEnabled = false;
        ModuleSearch.Visibility = Visibility.Collapsed;
        ModuleCount.Text = "";
        ModuleStatus.Text = "Loading modules…";
        ModuleStatus.Visibility = Visibility.Visible;
        ModuleScroller.Visibility = Visibility.Collapsed;
        ModuleList.ItemsSource = null;

        ApplyLive(info);
        ShowRelations(info);
        if (exited && !DemoData.Active) MarkExited();

        _ = LoadAsync(version, pid, _startedAt, info);
    }

    private sealed record Facts(
        ProcessAccess Access, ProcessDetails Details, string? CommandLine, string? User, ProcessPriority? Priority)
    {
        /// <summary>Asked off the UI thread: a file on a share that is gone takes many seconds.</summary>
        public bool FileExists { get; init; }
    }

    private async Task LoadAsync(int version, int pid, long? startedAt, ProcessInfo? info)
    {
        bool demo = DemoData.Active;
        string? knownPath = _path;
        string name = _name;
        Facts facts;
        try
        {
            facts = await Task.Run(() => demo ? DemoFacts(pid, name, knownPath, info) : WithFile(Gather(pid, startedAt, knownPath)));
        }
        catch (Exception ex)
        {
            App.Log("ProcessInspector", ex);
            if (version != _version || _disposed) return;
            ShowReadFailure(ex);
            return;
        }
        if (version != _version || _disposed) return;
        ApplyFacts(facts, info);

        // The signature hashes the whole file: after the rest is on screen.
        string? path = facts.Details.ImagePath;
        SignatureInfo sig;
        if (demo && path is null && info is not null)
            sig = new SignatureInfo(info.Signature, info.Signature == SignatureStatus.MicrosoftSigned ? "Microsoft Windows" : null);
        else
        {
            try { sig = await Task.Run(() => FileSignature.Check(path)); }
            catch (Exception ex)
            {
                App.Log("ProcessInspector.Signature", ex);
                sig = new SignatureInfo(SignatureStatus.Unknown, null);
            }
        }
        if (version != _version || _disposed) return;
        ApplySignature(sig, path);

        await LoadModulesAsync(version, pid, facts.Access, path, demo);
    }

    /// <summary>Reading the process failed as a whole: say so in every row that was still waiting,
    /// instead of leaving "…" there for good.</summary>
    private void ShowReadFailure(Exception ex)
    {
        const string Na = "Not available";
        foreach (var t in new[] { ValPriority, ValStarted, ValCpuTime, ValUser, ValSession, ValIntegrity, ValPath, ValDescription,
                                  ValCompany, ValVersion, ValSignature, ValCommandLine })
            if (t.Text == "…") t.Text = Na;
        if (_path is not null)
        {
            ValPath.Text = _path;
            CopyPathButton.IsEnabled = true;
        }
        ModuleStatus.Text = Na + ".";
        ShowNotice(InfoBarSeverity.Warning, "Could not read this process", ex.Message);
    }

    private static Facts WithFile(Facts f) => f with { FileExists = File.Exists(f.Details.ImagePath) };

    private static Facts Gather(int pid, long? startedAt, string? knownPath)
    {
        var access = ProcessInspection.Probe(pid, startedAt);
        if (access == ProcessAccess.Exited)
            return new Facts(access, new ProcessDetails { Pid = pid, ImagePath = knownPath }, null, null, null);
        var d = ProcessDetailsProvider.Resolve(pid);
        if (d.ImagePath is null && knownPath is not null)
        {
            var (desc, company, ver) = ProcessDetailsProvider.DescribeFile(knownPath);
            d = d with { ImagePath = knownPath, Description = desc, Company = company, Version = ver };
        }
        return new Facts(access, d, ProcessInspection.CommandLine(pid, startedAt), ProcessInspection.UserOf(pid), ProcessInspection.PriorityOf(pid));
    }

    /// <summary>The demo's processes are made up (their PIDs may belong to real processes on this
    /// PC), so nothing is read from a process: only from a Windows file the demo maps them to.</summary>
    private static Facts DemoFacts(int pid, string name, string? path, ProcessInfo? info)
    {
        var (desc, company, ver) = ProcessDetailsProvider.DescribeFile(path);
        bool system = info?.SessionId == 0;
        var d = new ProcessDetails
        {
            Pid = pid, ImagePath = path, Description = desc, Company = company, Version = ver,
            IsElevated = system, IntegrityLevel = system ? "System" : "Medium",
        };
        string shown = path ?? $@"C:\Program Files\{Path.GetFileNameWithoutExtension(name)}\{name}";
        string user = info?.UserName is "SYSTEM" ? @"NT AUTHORITY\SYSTEM" : @"DEMO-PC\user";
        return new Facts(ProcessAccess.Full, d, $"\"{shown}\"", user, ProcessPriority.Normal);
    }

    // ---------------------------------------------------------------- applying

    private static string Unavailable(ProcessAccess access) => access switch
    {
        ProcessAccess.Exited => "Not available, the process has exited",
        _ when DemoData.Active => "Not available in the demo",
        _ when SelfElevated.Value => "Not available, Windows protects this process",
        _ => "Not available. Run PowerX as administrator to see it",
    };

    private void ApplyFacts(Facts f, ProcessInfo? info)
    {
        var d = f.Details;
        _path = d.ImagePath ?? _path;
        bool fileKnown = _path is not null;
        string na = Unavailable(f.Access);

        if (f.Access == ProcessAccess.Exited) MarkExited();
        else if (f.Access == ProcessAccess.Denied)
            ShowNotice(InfoBarSeverity.Informational, "Some details are not available",
                SelfElevated.Value
                    ? "Windows protects this process, so its command line, account and modules cannot be read."
                    : "Windows did not let PowerX read this process. Run PowerX as administrator to see its command line, account and modules.");

        ValPath.Text = _path ?? na;
        ValDescription.Text = d.Description ?? (fileKnown ? "None" : na);
        ValCompany.Text = d.Company ?? (fileKnown ? "None" : na);
        ValVersion.Text = d.Version ?? (fileKnown ? "None" : na);
        ValSignature.Text = fileKnown ? "Checking…" : na;
        CopyPathButton.IsEnabled = fileKnown;
        OpenLocationButton.IsEnabled = fileKnown && f.FileExists;

        _commandLine = f.CommandLine;
        ValCommandLine.Text = f.CommandLine is null ? na : f.CommandLine.Length == 0 ? "(empty)" : f.CommandLine;
        CopyCmdButton.IsEnabled = !string.IsNullOrEmpty(f.CommandLine);

        ValUser.Text = f.User ?? info?.UserName ?? na;
        ValPriority.Text = f.Priority is { } p ? ProcessInspection.Describe(p) : info is not null ? $"Base priority {info.BasePriority}" : na;
        // These come from the live list, which has nothing for a process that was gone already.
        foreach (var t in new[] { ValSession, ValStarted, ValCpuTime }) if (t.Text == "…") t.Text = na;
        ValIntegrity.Text = string.IsNullOrEmpty(d.IntegrityLevel) ? na
            : d.IsElevated == true ? $"{d.IntegrityLevel}, elevated" : d.IntegrityLevel;

        if (f.Access is ProcessAccess.Denied or ProcessAccess.Limited)
            AddBadge("Limited access", ChipTone.Neutral);
        if (d.IsElevated == true)
            AddBadge("Elevated", ChipTone.Caution);
        if (d.IntegrityLevel is "System")
            AddBadge("System", ChipTone.Neutral);

        // Without the file, "no publisher information" would be a guess: only PowerX's own notes then.
        var about = ProcessKnowledge.Explain(_name, _path, d.Company);
        if (!string.IsNullOrWhiteSpace(about.Summary) && (fileKnown || about.KnownGood))
        {
            AboutText.Text = about.Summary;
            AboutText.Visibility = Visibility.Visible;
        }
        UpdateIdentity();
    }

    private void ApplySignature(SignatureInfo sig, string? path)
    {
        if (path is null && sig.Status == SignatureStatus.Unknown) return;
        ValSignature.Text = sig.Describe();
        // First in the row: the badge people look for.
        AddBadge(sig.Describe(), sig.Status switch
        {
            SignatureStatus.MicrosoftSigned or SignatureStatus.Signed or SignatureStatus.TrustedPublisher => ChipTone.Good,
            SignatureStatus.Unsigned => ChipTone.Caution,
            SignatureStatus.Invalid => ChipTone.Bad,
            _ => ChipTone.Neutral,
        }, first: true);
    }

    private void UpdateIdentity()
    {
        string display = ProcessVisuals.Instance.DisplayName(_name, _path);
        HeaderName.Text = display;
        var icon = ProcessVisuals.Instance.IconOf(_path);
        HeaderIcon.Source = icon;
        HeaderIcon.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
        MonogramTile.Visibility = icon is null ? Visibility.Visible : Visibility.Collapsed;
        if (icon is null)
        {
            MonogramTile.Background = ProcessVisuals.MonogramBrush(display);
            MonogramText.Text = ProcessVisuals.Monogram(display);
        }
    }

    private void OnVisualsChanged(object? sender, EventArgs e)
    {
        if (!_disposed) UpdateIdentity();
    }

    private void ApplyLive(ProcessInfo? info)
    {
        if (info is null) return;
        StatCpu.Text = $"{info.CpuPercent:0.0}%";
        StatMem.Text = Fmt.Bytes(info.WorkingSetBytes);
        StatPrivate.Text = Fmt.Bytes(info.PrivateBytes);
        StatIo.Text = Fmt.Rate(info.IoBytesPerSec);
        StatThreads.Text = info.ThreadCount.ToString("N0");
        StatHandles.Text = info.HandleCount.ToString("N0");
        ValSession.Text = info.SessionId == 0 ? "0 (services)" : info.SessionId.ToString();
        ValCpuTime.Text = info.TotalProcessorTime > TimeSpan.Zero ? Fmt.Duration(info.TotalProcessorTime) : "Under a second";
        ValStarted.Text = info.StartTime is { } st
            ? $"{st.LocalDateTime:g}  ({Fmt.Ago(DateTimeOffset.Now - st)})"
            : "Unknown";

        _cpu.Add(info.CpuPercent);
        _mem.Add(info.WorkingSetBytes / 1024.0 / 1024.0);
        CpuChart.SetData(_cpu.ToArray(), 100);
        // The label is the top of the axis, a little above the highest sample. It gave that
        // sample's value, so a steady line sat below the very number it stood for.
        double top = Math.Max(_mem.Max() * 1.15, 1);
        MemChart.MaxLabel = Fmt.Bytes(top * 1024 * 1024);
        MemChart.SetData(_mem.ToArray(), top);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || _exited) return;
        var (info, exited) = ProcessInspection.Live(TelemetryHub.Instance.LastProcesses, _pid, DemoData.Active ? null : _startedAt);
        if (info is null)
        {
            if (exited && !DemoData.Active) MarkExited();
            else
            {
                StatCpu.Text = StatMem.Text = StatPrivate.Text = StatIo.Text = StatThreads.Text = StatHandles.Text = "—";
                ValCpuTime.Text = "Not available";
            }
            return;
        }
        ApplyLive(info);
    }

    private void MarkExited()
    {
        if (_exited) return;
        _exited = true;
        StatCpu.Text = "—";
        StatIo.Text = "—";
        ShowNotice(InfoBarSeverity.Warning, "This process has exited",
            StatMem.Text == "—" ? "It was gone before PowerX could read it." : "What is shown is from when it was running.");
        AddBadge("Exited", ChipTone.Bad);
    }

    private void ShowNotice(InfoBarSeverity severity, string title, string message)
    {
        Notice.Severity = severity;
        Notice.Title = title;
        Notice.Message = message;
        Notice.IsOpen = true;
        Notice.Visibility = Visibility.Visible;
    }

    private void AddBadge(string text, ChipTone tone, bool first = false)
    {
        var badge = Design.Chip(text, tone);
        if (first) Badges.Children.Insert(0, badge);
        else Badges.Children.Add(badge);
        Badges.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- parent and children

    private void ShowRelations(ProcessInfo? info)
    {
        var snap = TelemetryHub.Instance.LastProcesses;
        ChildrenPanel.Children.Clear();
        ChildrenLabel.Text = "Children";   // not the previous process's count
        if (info is null || snap is null)
        {
            ParentHost.Content = Muted("Not available");
            ChildrenPanel.Children.Add(Muted("Not available"));
            return;
        }

        if (ProcessInspection.ParentOf(info, snap) is { } parent)
            ParentHost.Content = Link(parent);
        else
            ParentHost.Content = Muted(info.ParentPid > 0 ? $"PID {info.ParentPid}, no longer running" : "None");

        var children = ProcessInspection.ChildrenOf(info.Pid, snap);
        ChildrenLabel.Text = children.Count > 0 ? $"Children ({children.Count})" : "Children";
        if (children.Count == 0)
        {
            ChildrenPanel.Children.Add(Muted("No running processes"));
            return;
        }
        const int Shown = 24;
        foreach (var c in children.Take(Shown)) ChildrenPanel.Children.Add(Link(c));
        if (children.Count > Shown) ChildrenPanel.Children.Add(Muted($"and {children.Count - Shown} more"));
    }

    private HyperlinkButton Link(ProcessInfo p)
    {
        var link = new HyperlinkButton
        {
            Padding = new Thickness(6, 2, 6, 3),
            Content = new TextBlock { Text = $"{p.Name}  ·  {p.Pid}", FontSize = 12 },
        };
        ToolTipService.SetToolTip(link, $"Show {p.Name} (PID {p.Pid})");
        link.Click += (_, _) => Navigate(p);
        return link;
    }

    private TextBlock Muted(string text) => new() { Text = text, Style = (Style)Resources["MutedLineStyle"] };

    // ---------------------------------------------------------------- modules

    private async Task LoadModulesAsync(int version, int pid, ProcessAccess access, string? path, bool demo)
    {
        ModuleSearch.Visibility = Visibility.Collapsed;   // back once there is a list to filter
        if (access is ProcessAccess.Exited)
        {
            ModuleStatus.Text = Unavailable(access) + ".";
            return;
        }
        if (access is ProcessAccess.Denied or ProcessAccess.Limited)
        {
            ModuleStatus.Text = SelfElevated.Value
                ? "Not available. Windows protects this process, so its modules cannot be listed."
                : "Not available. Run PowerX as administrator to list this process's modules.";
            return;
        }

        IReadOnlyList<string> paths;
        if (demo)
        {
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            paths = [.. path is null ? [] : new[] { path }, .. DemoModules.Select(m => System.IO.Path.Combine(sys, m))];
        }
        else
        {
            try { paths = await Task.Run(() => ProcessDetailsProvider.Modules(pid)); }
            catch (Exception) { paths = []; }
        }
        if (version != _version || _disposed) return;

        if (paths.Count == 0)
        {
            ModuleStatus.Text = _exited || ProcessInspection.Live(TelemetryHub.Instance.LastProcesses, pid, _startedAt).Exited
                ? "Not available, the process has exited."
                : "No modules could be read. The process may be protected or still starting.";
            return;
        }

        _modules = paths
            .Select(p => new ModuleRow(System.IO.Path.GetFileName(p), System.IO.Path.GetDirectoryName(p) ?? "", p))
            .OrderBy(m => !string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase))   // the executable first
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ModuleSearch.IsEnabled = true;
        ModuleSearch.Visibility = Visibility.Visible;
        FilterModules();
    }

    private void ModuleSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterModules();

    private void FilterModules()
    {
        // Emptying the box for the next process raises TextChanged later, with no list yet: it
        // replaced "Loading modules…" with "No module matches".
        if (_modules.Count == 0) return;
        string q = ModuleSearch.Text.Trim();
        var shown = q.Length == 0
            ? _modules
            : _modules.Where(m => m.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        ModuleCount.Text = q.Length == 0 ? $"{_modules.Count}" : $"{shown.Count} of {_modules.Count}";
        ModuleList.ItemsSource = shown;
        bool any = shown.Count > 0;
        ModuleScroller.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        ModuleStatus.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        if (!any) ModuleStatus.Text = $"No module matches \u201C{q}\u201D.";
    }

    // ---------------------------------------------------------------- actions

    private async void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (_path is null) return;
        if (Services.Clip.SetText(_path)) await Flash(CopyPathText, "Copy path");
    }

    private async void CopyCommandLine_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_commandLine)) return;
        if (Services.Clip.SetText(_commandLine)) await Flash(CopyCmdText, "Copy");
    }

    private static async Task Flash(TextBlock label, string normal)
    {
        label.Text = "Copied";
        await Task.Delay(1400);
        label.Text = normal;
    }

    private async void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        string? path = _path;
        var result = await Task.Run(() => ProcessActions.OpenFileLocation(path));
        if (_disposed) return;
        // A second ContentDialog cannot open over this one: report it in place.
        if (!result.Success)
            ShowNotice(InfoBarSeverity.Error, "Could not open the file location", result.Message ?? "Unknown error.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _subscription?.Dispose();
        ProcessVisuals.Instance.Changed -= OnVisualsChanged;
        if (_root is not null) _root.Changed -= OnRootChanged;
    }
}
