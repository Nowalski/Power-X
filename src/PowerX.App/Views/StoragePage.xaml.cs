using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Controls;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Storage;

namespace PowerX.App.Views;

/// <summary>
/// "Where did my space go": one scan of a drive or folder (<see cref="StorageScan"/>, owned by
/// <see cref="StorageSession"/> so it survives navigation), then everything is browsed from the
/// tree in memory: drill down and Up, a map of the folder, the largest files, file types, old
/// files and duplicates. While the scan runs, the top-level folders fill in as they are measured.
/// Folders and Largest files filter by type, minimum size and name; every view exports to CSV.
/// Removing something only ever sends it to the Recycle Bin, after a confirmation that names it
/// and its size, and never Windows, programs or profile folders.
/// </summary>
public sealed partial class StoragePage : Page
{
    /// <summary>Rows are built cards in a plain StackPanel (every one realized), so a long list
    /// stops here and says so; the rest are the smallest ones.</summary>
    private const int MaxRows = 400;

    private const long OldFileMinBytes = 1024 * 1024;
    private const long MB = 1024 * 1024;

    private static readonly (string Label, int Days)[] OldChoices =
    [
        ("Not changed for 3 months", 90), ("Not changed for 6 months", 182),
        ("Not changed for 1 year", 365), ("Not changed for 2 years", 730), ("Not changed for 5 years", 1826),
    ];

    private static readonly (string Label, long Bytes)[] SizeChoices =
    [
        ("Any size", 0), ("1 MB and up", MB), ("10 MB and up", 10 * MB), ("100 MB and up", 100 * MB), ("1 GB and up", 1024 * MB),
    ];

    private readonly ProtectedFolders _protected = DemoData.Active
        ? new ProtectedFolders([@"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)"],
                               [@"C:\Users", @"C:\Users\user", @"C:\ProgramData", @"C:\Users\user\Documents", @"C:\Users\user\Downloads",
                                @"C:\Users\user\AppData", @"C:\Users\user\Videos", @"C:\Users\user\Pictures", @"C:\Users\user\Music"])
        : ProtectedFolders.Current();
    private bool _settingRoot;
    private bool _settingFilters;
    private bool _visited;
    private DispatcherQueueTimer? _clock;
    private DispatcherQueueTimer? _searchTimer;
    private object? _contentKey;
    private string _scanStyle = "AccentButtonStyle";
    private (StorageTree Tree, int Dir, StorageView View)? _listOf;

    /// <summary>The list on screen as CSV (file name, header, rows), set by whichever view drew
    /// it; null when there is nothing to export.</summary>
    private Func<(string Name, string[] Header, IEnumerable<IReadOnlyList<string>> Rows)>? _export;

    public StoragePage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);

        var roots = (DemoData.Active ? new[] { @"C:\", @"C:\Users\user" } : FolderSizer.Roots().ToArray()).ToList();
        _settingRoot = true;
        foreach (var r in roots) RootBox.Items.Add(r);
        // The drive or folder scanned last time is offered (and scanned) first.
        string last = StorageSession.LastRoot;
        int lastIndex = last.Length == 0 ? -1 : roots.FindIndex(r => r.TrimEnd('\\').Equals(last.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (last.Length > 0 && lastIndex < 0 && (DemoData.Active || IsNetworkPath(last) || System.IO.Directory.Exists(last)))
        {
            RootBox.Items.Add(last);
            lastIndex = RootBox.Items.Count - 1;
        }
        if (lastIndex >= 0) RootBox.SelectedIndex = lastIndex;
        else if (roots.Count > 0) RootBox.SelectedIndex = 0;

        foreach (var (label, days) in OldChoices) OldDaysBox.Items.Add(new ComboBoxItem { Content = label, Tag = days });
        OldDaysBox.SelectedIndex = Math.Max(0, Array.FindIndex(OldChoices, c => c.Days == StorageSession.OldDays));
        CategoryBox.Items.Add(new ComboBoxItem { Content = "All types" });
        foreach (var c in FileCategories.All) CategoryBox.Items.Add(new ComboBoxItem { Content = FileCategories.Label(c), Tag = c });
        foreach (var (label, bytes) in SizeChoices) MinSizeBox.Items.Add(new ComboBoxItem { Content = label, Tag = bytes });
        _settingRoot = false;

        Map.ItemInvoked += Map_ItemInvoked;
        // In a small window a full-height map left room for barely one row of the list under it.
        ListScroll.SizeChanged += (_, e) => Map.Height = Math.Clamp(e.NewSize.Height * 0.45, 140, 230);
        Design.CollapseOnClose(RecycleBar);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        StorageSession.Changed += Session_Changed;
        _contentKey = null;
        Render();
        // The first visit measures the root offered first (the last one scanned) straightaway.
        if (!_visited && StorageSession.Tree is null && !StorageSession.Scanning && CurrentRootText() is { } first)
            StartScan(first);
        _visited = true;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        StorageSession.Changed -= Session_Changed;
        _clock?.Stop();
        _searchTimer?.Stop();
    }

    private void Session_Changed(object? sender, EventArgs e) => Render();

    // ---------------------------------------------------------------- toolbar

    private string? CurrentRootText()
    {
        string text = RootBox.Text?.Trim() ?? "";
        if (text.Length == 0 && RootBox.SelectedItem is string s) text = s;
        return text.Length == 0 ? null : text;
    }

    private void Root_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingRoot || RootBox.SelectedItem is not string root) return;
        StartScan(root);
    }

    private void Root_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        args.Handled = true;   // scan it ourselves; letting the box take the text would scan twice
        string text = args.Text.Trim();
        if (text.Length == 0) return;
        // Focus leaving the box submits its text too: the folder already shown (or being
        // scanned) is not scanned again.
        if (StorageSession.Scanning && SamePath(text, StorageSession.ScanningPath)) return;
        if (!StorageSession.Scanning && StorageSession.Tree is { } t && t.FindFolder(text) == StorageTree.Root) return;
        StartScan(text);
    }

    private static bool SamePath(string a, string b) =>
        a.TrimEnd('\\', '/').Equals(b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentRootText() is { } root) StartScan(root, force: true);
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => StorageSession.StopScan();

    /// <summary>A share can take half a minute to not answer; it is never asked on the UI thread.</summary>
    private static bool IsNetworkPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    private int _scanAsked;

    private async void StartScan(string path, bool force = false)
    {
        int asked = ++_scanAsked;
        if (path.Length == 2 && path[1] == ':') path += "\\";   // "D:" means the drive, not its current folder
        bool exists = DemoData.Active;
        if (!exists && IsNetworkPath(path))
        {
            Summary.Text = $"Looking for {path}\u2026";
            exists = await Task.Run(() => System.IO.Directory.Exists(path));
            if (asked != _scanAsked) return;   // another drive or folder was picked meanwhile
        }
        else if (!exists) exists = System.IO.Directory.Exists(path);
        if (!exists)
        {
            Summary.Text = $"\u201C{path}\u201D is not a folder this PC can open. Pick a drive from the list or type a full path.";
            return;
        }
        // Picking the root that is already scanned just goes back to its top.
        if (!force && StorageSession.Tree is { } t && !StorageSession.Scanning
            && t.FindFolder(path) == StorageTree.Root)
        {
            Navigate(StorageTree.Root);
            return;
        }
        StorageSession.Scan(path);
    }

    // ---------------------------------------------------------------- navigation in the tree

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (StorageSession.Tree is not { } tree || StorageSession.CurrentDir == StorageTree.Root) return;
        Navigate(tree.Parent(StorageSession.CurrentDir));
    }

    /// <summary>Open another folder. The type and size filters stay (they are choices about what
    /// to look at); the name search is of the folder that was on screen, so it is cleared.</summary>
    private void Navigate(int dir)
    {
        _searchTimer?.Stop();   // text typed just before the click belongs to the folder being left
        StorageSession.CurrentDir = dir;
        StorageSession.NameFilter = "";
        // The row (or crumb, or Up at the top) that had the keyboard focus is gone after this,
        // which sent the next Tab back to the start of the window: go on from the first row.
        RaiseKeepingFocus();
    }

    /// <summary>Redraw a list the focused control is about to vanish from, and put the keyboard on
    /// the first row of the new one.</summary>
    private void RaiseKeepingFocus()
    {
        bool keyboard = XamlRoot is not null
            && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is Control { FocusState: FocusState.Keyboard };
        StorageSession.Raise();
        if (keyboard) DispatcherQueue.TryEnqueue(() =>
        {
            if (List.Children.Select(RowButton).FirstOrDefault(b => b is not null) is { } first) first.Focus(FocusState.Keyboard);
            else if (UpButton.IsEnabled) UpButton.Focus(FocusState.Keyboard);
            else FilesTab.Focus(FocusState.Keyboard);
        });
    }

    /// <summary>The largest files of one type, from its block on the map or its row.</summary>
    private void ShowLargestOf(FileCategory category)
    {
        StorageSession.TypeFilter = category;
        StorageSession.View = StorageView.LargestFiles;
        RaiseKeepingFocus();
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<StorageView>(tag, out var view))
            StorageSession.View = view;
        StorageSession.Raise();   // also puts the pressed tab back on if it was clicked off
    }

    private void Map_Click(object sender, RoutedEventArgs e)
    {
        StorageSession.ShowMap = MapToggle.IsChecked == true;
        StorageSession.Raise();
    }

    private void OldDays_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingRoot || _settingFilters || OldDaysBox.SelectedItem is not ComboBoxItem { Tag: int days }) return;
        StorageSession.OldDays = days;
        StorageSession.Raise();
    }

    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingRoot || _settingFilters || CategoryBox.SelectedItem is not ComboBoxItem item) return;
        StorageSession.TypeFilter = item.Tag is FileCategory c ? c : null;
        StorageSession.Raise();
    }

    private void MinSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingRoot || _settingFilters || MinSizeBox.SelectedItem is not ComboBoxItem { Tag: long bytes }) return;
        StorageSession.MinBytes = bytes;
        StorageSession.Raise();
    }

    /// <summary>Typing filters a quarter of a second after the last key (a search of the largest
    /// files reads every name below the folder); clearing the box (Esc) applies at once.</summary>
    private void NameFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingFilters) return;
        if (_searchTimer is null)
        {
            _searchTimer = DispatcherQueue.CreateTimer();
            _searchTimer.Interval = TimeSpan.FromMilliseconds(250);
            _searchTimer.IsRepeating = false;
            _searchTimer.Tick += (_, _) => ApplyNameFilter();
        }
        _searchTimer.Stop();
        if (NameFilter.Text.Trim().Length == 0) ApplyNameFilter();
        else _searchTimer.Start();
    }

    private void ApplyNameFilter()
    {
        _searchTimer?.Stop();
        string text = NameFilter.Text.Trim();
        if (text == StorageSession.NameFilter) return;
        StorageSession.NameFilter = text;
        StorageSession.Raise();
    }

    private void ClearFilters()
    {
        _searchTimer?.Stop();
        StorageSession.TypeFilter = null;
        StorageSession.MinBytes = 0;
        StorageSession.NameFilter = "";
        RaiseKeepingFocus();   // the link that was pressed goes away with the filters
    }

    private void Dupes_Click(object sender, RoutedEventArgs e)
    {
        if (StorageSession.FindingDuplicates) StorageSession.StopDuplicates();
        else StorageSession.FindDuplicates(StorageSession.CurrentDir);
    }

    private void Map_ItemInvoked(object? sender, TreemapItem item)
    {
        switch (item.Tag)
        {
            case StorageItem { IsDirectory: true } dir:
                Navigate(dir.Index);
                break;
            case FileCategory category:
                ShowLargestOf(category);
                break;
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_export is null) return;
        var (name, header, rows) = _export();
        await CsvExport.SaveAsync("Storage", name, "Save this list", header, () => rows);
    }

    private void RecycleBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) StorageSession.RecycleResult = null;
    }

    // ---------------------------------------------------------------- render

    private void Render()
    {
        bool scanning = StorageSession.Scanning;
        var tree = StorageSession.Tree;

        RescanButton.IsEnabled = !scanning;
        ScanText.Text = tree is not null && CurrentRootText() is { } typed && tree.FindFolder(typed) == StorageTree.Root ? "Rescan" : "Scan";
        // Scan is the main action until there is something to look at; from then on the accent
        // belongs to the view that is picked.
        string style = tree is null ? "AccentButtonStyle" : "DefaultButtonStyle";
        if (style != _scanStyle) RescanButton.Style = (Style)AppResources.Get(_scanStyle = style);
        StopButton.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        ProgressCard.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        if (scanning) RenderProgress();
        UpdateClock(scanning);
        RenderBadge(scanning ? null : tree);
        RenderRecycleBar();

        bool showTree = tree is not null && !scanning;
        BrowseBar.Visibility = showTree ? Visibility.Visible : Visibility.Collapsed;

        if (scanning)
        {
            Summary.Text = $"Scanning {StorageSession.ScanningPath}. The folders fill in below as they are measured; once it finishes, browsing is instant.";
            _export = null;
            SetContent(("live", StorageSession.Progress, StorageSession.ShowMap), RenderLive);
            return;
        }
        if (tree is null)
        {
            _export = null;
            Summary.Text = StorageSession.Error is not null
                ? $"Could not scan {StorageSession.ErrorPath}."
                : "Pick a drive or folder and press Scan to see what is using the space.";
            SetContent(("none", StorageSession.Error), () =>
            {
                List.Children.Clear();
                Map.Visibility = Visibility.Collapsed;
                if (StorageSession.Error is { } err) List.Children.Add(ErrorState(err));
                else List.Children.Add(Muted("Nothing scanned yet. Pick a drive or your user folder above and press Scan."));
            });
            return;
        }

        int dir = Math.Clamp(StorageSession.CurrentDir, 0, tree.FolderCount - 1);
        // The open folder, or one above it, went to the Recycle Bin: the nearest one still there.
        for (int d = dir; d != StorageTree.Root; d = tree.Parent(d))
            if (tree.IsRemoved(d)) dir = tree.Parent(d);
        StorageSession.CurrentDir = dir;
        RenderSummary(tree);
        RenderCrumbs(tree, dir);
        RenderViewRow(dir);

        var view = StorageSession.View;
        var key = (tree, dir, view, StorageSession.OldDays, StorageSession.ShowMap,
                   (StorageSession.TypeFilter, StorageSession.MinBytes, StorageSession.NameFilter),
                   StorageSession.Duplicates, StorageSession.FindingDuplicates, StorageSession.DuplicateProgress, tree.Folder(dir).Size);
        SetContent(key, () =>
        {
            List.Children.Clear();
            Map.Visibility = Visibility.Collapsed;
            _export = null;
            switch (view)
            {
                case StorageView.LargestFiles: RenderLargest(tree, dir); break;
                case StorageView.FileTypes: RenderTypes(tree, dir); break;
                case StorageView.OldFiles: RenderOld(tree, dir); break;
                case StorageView.Duplicates: RenderDuplicates(tree, dir); break;
                default: RenderFolders(tree, dir); break;
            }
        });
        // Another folder or view starts at its top. The same list redrawn (a filter, an item
        // recycled, another visit to the page) stays where it was scrolled to.
        if (_listOf is { } was && !(ReferenceEquals(was.Tree, tree) && was.Dir == dir && was.View == view))
            ListScroll.ChangeView(null, 0, null, disableAnimation: true);
        _listOf = (tree, dir, view);
        ExportButton.IsEnabled = _export is not null;
    }

    /// <summary>Rebuild the list only when what it shows changed: clock ticks and repeated
    /// raises leave it alone.</summary>
    private void SetContent(object? key, Action build)
    {
        if (key is not null && Equals(key, _contentKey)) return;
        _contentKey = key;
        build();
    }

    private FrameworkElement ErrorState(string error)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(new TextBlock
        {
            Text = "The scan stopped with an error before it could measure anything. Check that the drive is still connected, then try again.",
            TextWrapping = TextWrapping.Wrap,
        });
        var details = new Expander
        {
            Header = "Technical details",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new TextBlock { Text = error, Style = (Style)AppResources.Get("MonoStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
        };
        panel.Children.Add(details);
        if (StorageSession.ErrorPath is { } again)
        {
            var retry = new Button { Content = "Try again" };
            retry.Click += (_, _) => StartScan(again, force: true);
            panel.Children.Add(retry);
        }
        return panel;
    }

    private void RenderProgress()
    {
        var p = StorageSession.Progress;
        var elapsed = DateTimeOffset.Now - StorageSession.ScanStartedAt;
        ProgressFiles.Text = (p?.Files ?? 0).ToString("N0");
        ProgressBytes.Text = Fmt.Bytes((ulong)Math.Max(0, p?.Bytes ?? 0));
        ProgressElapsed.Text = Fmt.Clock(elapsed);
        double secs = (p?.Elapsed ?? elapsed).TotalSeconds;
        ProgressRate.Text = p is { Files: > 0 } && secs > 0.5 ? $"{FilesPerSecond(p.Files, secs)} files/s" : "-";
        ProgressFolder.Text = p?.CurrentFolder is { Length: > 0 } now ? now : StorageSession.ScanningPath;
        ToolTipService.SetToolTip(ProgressFolder, ProgressFolder.Text);
        // A fast (MFT) scan knows how far it is; a folder walk does not.
        if (p?.Fraction is { } f)
        {
            Progress.IsIndeterminate = false;
            Progress.Maximum = 1;
            Progress.Value = f;
        }
        else Progress.IsIndeterminate = true;
    }

    private static string FilesPerSecond(long files, double seconds)
    {
        double rate = files / Math.Max(0.001, seconds);
        return rate >= 10_000 ? $"{rate / 1000:N0}K" : $"{rate:N0}";
    }

    private void UpdateClock(bool scanning)
    {
        if (!scanning) { _clock?.Stop(); return; }
        if (_clock is null)
        {
            _clock = DispatcherQueue.CreateTimer();
            _clock.Interval = TimeSpan.FromSeconds(1);
            _clock.Tick += (_, _) =>
            {
                if (StorageSession.Scanning) ProgressElapsed.Text = Fmt.Clock(DateTimeOffset.Now - StorageSession.ScanStartedAt);
                else _clock?.Stop();
            };
        }
        if (!_clock.IsRunning) _clock.Start();
    }

    /// <summary>How the scan on screen was read and how fast: "Fast scan (MFT)" or "Standard scan",
    /// with its time and files per second. The tooltip says why a fast scan was not used.</summary>
    private void RenderBadge(StorageTree? tree)
    {
        if (tree is null || tree.FileCount == 0)
        {
            ScanBadge.Visibility = Visibility.Collapsed;
            return;
        }
        bool mft = tree.Method == StorageScanMethod.Mft;
        double secs = Math.Max(0.001, tree.Elapsed.TotalSeconds);
        ScanBadgeIcon.Glyph = mft ? "\uE945" : "\uE8B7";
        ScanBadgeText.Text = $"{(mft ? "Fast scan (MFT)" : "Standard scan")} \u00B7 {Took(tree.Elapsed)} \u00B7 {FilesPerSecond(tree.FileCount, secs)} files/s";
        string tip = mft
            ? "Read straight from the drive's master file table (NTFS, administrator): every file in one pass."
            : tree.FallbackReason is { Length: > 0 } why
                ? $"Every folder was listed one by one. A fast scan was not possible: {why}"
                : "Every folder was listed one by one.";
        ToolTipService.SetToolTip(ScanBadge, $"{tip}\n{tree.FileCount:N0} files in {tree.FolderCount:N0} folders, {Took(tree.Elapsed)}.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ScanBadge, ScanBadgeText.Text);
        ScanBadge.Visibility = Visibility.Visible;
    }

    private void RenderRecycleBar()
    {
        if (StorageSession.Recycling is { } busy)
        {
            RecycleBar.Severity = InfoBarSeverity.Informational;
            RecycleBar.Title = "Sending to the Recycle Bin\u2026";
            RecycleBar.Message = busy;
            RecycleBar.IsClosable = false;
            Design.Show(RecycleBar, true);
        }
        else if (StorageSession.RecycleResult is { } r)
        {
            RecycleBar.Severity = r.Failed ? InfoBarSeverity.Error : InfoBarSeverity.Success;
            RecycleBar.Title = r.Title;
            RecycleBar.Message = r.Message;
            RecycleBar.IsClosable = true;
            Design.Show(RecycleBar, true);
        }
        else Design.Show(RecycleBar, false);
    }

    private void RenderSummary(StorageTree tree)
    {
        var root = tree.Folder(StorageTree.Root);
        var parts = new System.Collections.Generic.List<string>();
        if (StorageSession.Error is { } err)
            parts.Add($"The last scan of {StorageSession.ErrorPath} failed ({err}); this is the one before it.");
        parts.Add($"{Fmt.Bytes((ulong)Math.Max(0, root.Size))} in {root.Files:N0} file{(root.Files == 1 ? "" : "s")} and {root.Folders:N0} folder{(root.Folders == 1 ? "" : "s")} " +
                  $"({Fmt.Bytes((ulong)Math.Max(0, root.Allocated))} on disk), scanned {Fmt.Ago(DateTimeOffset.Now - tree.ScannedAt)}.");
        if (!tree.Complete) parts.Add("Stopped before the end: these are the figures so far.");
        if (root.OnlineOnly > 0) parts.Add($"Plus {Fmt.Bytes((ulong)root.OnlineOnly)} of online-only cloud files, which take no space here.");
        if (tree.DeniedFolders > 0) parts.Add($"{tree.DeniedFolders:N0} folder{Fmt.S(tree.DeniedFolders)} could not be read.");
        Summary.Text = string.Join(" ", parts);
    }

    private static string Took(TimeSpan t) => t.TotalSeconds < 60 ? $"{t.TotalSeconds:0.0} s" : Fmt.Duration(t);

    private void RenderCrumbs(StorageTree tree, int dir)
    {
        Crumbs.Children.Clear();
        var chain = tree.Ancestry(dir);
        for (int i = 0; i < chain.Count; i++)
        {
            int d = chain[i];
            string name = d == StorageTree.Root ? tree.RootPath : tree.Folder(d).Name;
            if (i > 0)
                Crumbs.Children.Add(new FontIcon
                {
                    Glyph = "\uE76C", FontSize = 10, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
                    Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
                });
            if (i == chain.Count - 1)
            {
                Crumbs.Children.Add(new TextBlock
                {
                    Text = name, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
                });
            }
            else
            {
                var link = new HyperlinkButton { Content = name, Padding = new Thickness(6, 4, 6, 4), Tag = d };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(link, $"Go to {name}");
                link.Click += (s, _) => { if (s is HyperlinkButton { Tag: int target }) Navigate(target); };
                Crumbs.Children.Add(link);
            }
        }
        UpButton.IsEnabled = dir != StorageTree.Root;
        // A deep path is wider than a small window: show its end, where you are, not its start.
        CrumbScroll.UpdateLayout();
        CrumbScroll.ChangeView(CrumbScroll.ScrollableWidth, null, null, disableAnimation: true);
    }

    private void RenderViewRow(int dir)
    {
        var view = StorageSession.View;
        FoldersTab.IsChecked = view == StorageView.Folders;
        FilesTab.IsChecked = view == StorageView.LargestFiles;
        TypesTab.IsChecked = view == StorageView.FileTypes;
        OldTab.IsChecked = view == StorageView.OldFiles;
        DupesTab.IsChecked = view == StorageView.Duplicates;
        MapToggle.IsChecked = StorageSession.ShowMap;
        MapToggle.Visibility = view is StorageView.Folders or StorageView.FileTypes ? Visibility.Visible : Visibility.Collapsed;

        bool filterable = view is StorageView.Folders or StorageView.LargestFiles;
        var shown = filterable ? Visibility.Visible : Visibility.Collapsed;
        CategoryBox.Visibility = shown;
        MinSizeBox.Visibility = shown;
        NameFilter.Visibility = shown;
        NameFilter.PlaceholderText = view == StorageView.LargestFiles ? "Search file names below this folder" : "Search this folder";
        OldDaysBox.Visibility = view == StorageView.OldFiles ? Visibility.Visible : Visibility.Collapsed;
        DupesButton.Visibility = view == StorageView.Duplicates ? Visibility.Visible : Visibility.Collapsed;
        FilterRow.Visibility = view == StorageView.FileTypes ? Visibility.Collapsed : Visibility.Visible;
        DupesButton.Content = StorageSession.FindingDuplicates ? "Stop"
            : StorageSession.Duplicates is not null && StorageSession.DuplicatesDir == dir ? "Search again" : "Find duplicates";

        // The boxes follow the session (another visit, Clear filters, a type picked on the map).
        _settingFilters = true;
        try
        {
            int cat = StorageSession.TypeFilter is { } c ? 1 + IndexOf(FileCategories.All, c) : 0;
            if (CategoryBox.SelectedIndex != cat) CategoryBox.SelectedIndex = cat;
            int size = Math.Max(0, Array.FindIndex(SizeChoices, s => s.Bytes == StorageSession.MinBytes));
            if (MinSizeBox.SelectedIndex != size) MinSizeBox.SelectedIndex = size;
            if (NameFilter.Text.Trim() != StorageSession.NameFilter && _searchTimer?.IsRunning != true)
                NameFilter.Text = StorageSession.NameFilter;
        }
        finally { _settingFilters = false; }
    }

    private static int IndexOf(IReadOnlyList<FileCategory> list, FileCategory c)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == c) return i;
        return -1;
    }

    // ---------------------------------------------------------------- live view while scanning

    /// <summary>The folders directly under the root with what has been measured below each so
    /// far, refreshed a few times a second. Rows are not clickable yet: the tree is still being
    /// written. Until the root has been listed, placeholder rows hold the layout.</summary>
    private void RenderLive()
    {
        List.Children.Clear();
        Map.Visibility = Visibility.Collapsed;
        if (StorageSession.Progress?.Live is not { } live)
        {
            for (int i = 0; i < 5; i++) List.Children.Add(SkeletonRow(i));
            List.Children.Add(Muted("Folders appear here as they are measured."));
            return;
        }

        long total = Math.Max(1, live.Folders.Sum(f => f.Bytes) + live.RootFileBytes);
        string root = StorageSession.ScanningPath;
        if (StorageSession.ShowMap && live.Folders.Any(f => f.Bytes > 0))
        {
            Map.Visibility = Visibility.Visible;
            Map.SetItems(MapBlocks(live.Folders.Where(f => f.Bytes > 0).OrderByDescending(f => f.Bytes).Select(f => new TreemapItem(
                f.Name, $"{Fmt.Bytes((ulong)f.Bytes)} so far", f.Bytes, FolderBrush, null,
                $"{System.IO.Path.Combine(root, f.Name)}\n{Fmt.Bytes((ulong)f.Bytes)} in {f.Files:N0} files so far"))));
        }

        var rows = live.Folders.Select(f => (f.Name, f.Bytes, f.Files, Folder: true)).ToList();
        if (live.RootFiles > 0) rows.Add(("Files in this folder", live.RootFileBytes, live.RootFiles, false));
        rows.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        foreach (var r in rows) List.Children.Add(LiveRow(root, r.Name, r.Bytes, r.Files, r.Folder, total));
        if (live.FolderTotal > live.Folders.Count)
            List.Children.Add(Muted($"And {live.FolderTotal - live.Folders.Count:N0} more folders, smaller so far."));
    }

    private FrameworkElement LiveRow(string root, string name, long bytes, long files, bool folder, long total)
    {
        var title = new ShrinkRow { Spacing = 8 };
        title.Children.Add(new FontIcon
        {
            Glyph = folder ? "\uE8B7" : "\uE7C3", FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
        });
        var nameText = new TextBlock
        {
            Text = name, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
        };
        ShrinkRow.SetShrinkOrder(nameText, 2);
        ShrinkRow.SetShrinkMin(nameText, 80);
        title.Children.Add(nameText);
        if (files > 0) title.Children.Add(Fact($"{files:N0} file{(files == 1 ? "" : "s")} so far"));
        var left = new StackPanel();
        left.Children.Add(title);
        left.Children.Add(Bar((double)bytes / total, folder ? FolderBrush : Fill(FileCategory.Other)));
        var border = new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Padding = new Thickness(12, 9, 12, 11),
            Margin = new Thickness(0, 2, 0, 2),
            Child = RowGrid(left, SizeBlock(bytes, Percent(bytes, total)), null),
        };
        ToolTipService.SetToolTip(border, folder ? $"{System.IO.Path.Combine(root, name)}\nMeasured so far: {Fmt.Bytes((ulong)bytes)} in {files:N0} files" : $"Files directly in {root}");
        return border;
    }

    /// <summary>A grey row the shape of a real one, while nothing has been measured yet.</summary>
    private static FrameworkElement SkeletonRow(int i)
    {
        var fill = AppResources.Brush("ControlAltFillColorSecondaryBrush");
        var left = new StackPanel { Spacing = 8 };
        left.Children.Add(new Border { Height = 12, Width = 120 + (i * 37 % 90), CornerRadius = new CornerRadius(3), Background = fill, HorizontalAlignment = HorizontalAlignment.Left });
        left.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = fill });
        var size = new Border { Height = 12, Width = 60, CornerRadius = new CornerRadius(3), Background = fill, VerticalAlignment = VerticalAlignment.Center };
        var border = new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Padding = new Thickness(12, 11, 12, 11),
            Margin = new Thickness(0, 2, 0, 2),
            Opacity = 1 - i * 0.15,
            Child = RowGrid(left, size, null),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(border, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return border;
    }

    // ---------------------------------------------------------------- views

    private bool FiltersActive => StorageSession.TypeFilter is not null || StorageSession.MinBytes > 0 || StorageSession.NameFilter.Length > 0;

    /// <summary>Only videos, 10 MB and up, names with 'x': 12 of 40, and Clear filters.</summary>
    private void AddFilterNote(int shown, int total, string noun)
    {
        if (!FiltersActive) return;
        var what = new List<string>();
        if (StorageSession.TypeFilter is { } c) what.Add(FileCategories.Label(c).ToLowerInvariant());
        if (StorageSession.MinBytes > 0) what.Add($"{Fmt.Bytes((ulong)StorageSession.MinBytes)} and up");
        if (StorageSession.NameFilter.Length > 0) what.Add($"names with \u201C{StorageSession.NameFilter}\u201D");
        var chip = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 4) };
        chip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chip.Children.Add(new TextBlock
        {
            Text = $"Only {string.Join(", ", what)}: {shown:N0} {noun}{(total >= 0 ? $" of {total:N0}" : "")}.",
            Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        });
        var clear = new HyperlinkButton { Content = "Clear filters", Padding = new Thickness(4, 2, 4, 2) };
        clear.Click += (_, _) => ClearFilters();
        Grid.SetColumn(clear, 1);
        chip.Children.Add(clear);
        List.Children.Add(chip);
    }

    private string NoMatchText(string plural, int total) =>
        Fmt.NoMatch(plural, StorageSession.NameFilter, total, null,
            StorageSession.TypeFilter is not null ? "choose All types" : null,
            StorageSession.MinBytes > 0 ? "choose Any size" : null);

    private void RenderFolders(StorageTree tree, int dir)
    {
        var folder = tree.Folder(dir);
        var filter = StorageSession.TypeFilter;
        long min = StorageSession.MinBytes;
        string name = StorageSession.NameFilter;
        // With a type picked, each folder is sized by its files of that type.
        var all = filter is { } cat ? tree.ChildrenOfCategory(dir, cat) : tree.Children(dir);
        var children = all.Where(c => c.Size >= min && (name.Length == 0 || c.Name.Contains(name, StringComparison.OrdinalIgnoreCase))).ToList();
        long parentSize = Math.Max(1, filter is null ? folder.Size : all.Sum(c => c.Size));

        if (StorageSession.ShowMap && children.Any(c => c.Size > 0))
        {
            Map.Visibility = Visibility.Visible;
            Map.SetItems(MapBlocks(children.Where(c => c.Size > 0).Select(c => new TreemapItem(
                c.Name,
                $"{Fmt.Bytes((ulong)c.Size)} \u00B7 {Percent(c.Size, parentSize)}",
                c.Size,
                Fill(c.IsDirectory ? null : c.Category),
                c.IsDirectory ? c : null,
                ItemTooltip(tree, c)))));
        }

        AddFilterNote(children.Count, all.Count, "items");
        SetExport(tree, $"powerx-storage-{Slug(folder.Name)}.csv", children, parentSize);
        if (children.Count == 0)
        {
            List.Children.Add(Muted(all.Count > 0 ? NoMatchText("items", all.Count)
                : filter is { } c2 ? $"No {FileCategories.Label(c2).ToLowerInvariant()} below this folder."
                : folder.Denied ? "This folder could not be read (access denied). Run PowerX as administrator to include it."
                : "This folder is empty."));
            return;
        }
        foreach (var c in children.Take(MaxRows))
            List.Children.Add(ItemRow(tree, c, parentSize, relativeTo: null));
        if (ListCapNote.Build(Math.Min(MaxRows, children.Count), children.Count, "The rest are smaller.") is { } note)
            List.Children.Add(note);
    }

    private void RenderLargest(StorageTree tree, int dir)
    {
        var files = tree.FindFiles(dir, 200, StorageSession.TypeFilter, StorageSession.MinBytes, StorageSession.NameFilter);
        AddFilterNote(files.Count, -1, files.Count == 1 ? "file" : "files");
        SetExport(tree, $"powerx-storage-largest-{Slug(tree.Folder(dir).Name)}.csv", files, null);
        if (files.Count == 0)
        {
            List.Children.Add(Muted(FiltersActive ? NoMatchText("files", tree.Folder(dir).Files > 0 ? (int)Math.Min(int.MaxValue, tree.Folder(dir).Files) : 0) : "No files here."));
            return;
        }
        long max = Math.Max(1, files[0].Size);
        foreach (var file in files) List.Children.Add(ItemRow(tree, file, max, relativeTo: dir, barIsShareOfParent: false));
        List.Children.Add(Muted($"The {files.Count} largest file{Fmt.S(files.Count)} below this folder. Online-only cloud files are left out: they take no space here."));
    }

    private void RenderTypes(StorageTree tree, int dir)
    {
        var cats = tree.Categories(dir);
        if (cats.Count == 0) { List.Children.Add(Muted("No files here.")); return; }
        long total = Math.Max(1, cats.Sum(c => c.Bytes));
        _export = () => ($"powerx-storage-types-{Slug(tree.Folder(dir).Name)}.csv",
            new[] { "Type", "SizeBytes", "Files", "Percent" },
            cats.Select(c => (IReadOnlyList<string>)[c.Label, c.Bytes.ToString(), c.Files.ToString(), (100.0 * c.Bytes / total).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)]).ToList());

        if (StorageSession.ShowMap)
        {
            Map.Visibility = Visibility.Visible;
            Map.SetItems(cats.Where(c => c.Bytes > 0).Select(c => new TreemapItem(
                c.Label, $"{Fmt.Bytes((ulong)c.Bytes)} \u00B7 {Percent(c.Bytes, total)}", c.Bytes, Fill(c.Category), c.Category,
                $"{c.Label}: {Fmt.Bytes((ulong)c.Bytes)} in {c.Files:N0} file{(c.Files == 1 ? "" : "s")} ({Percent(c.Bytes, total)})\nClick to see the largest")).ToList());
        }
        else
        {
            var bar = new SegmentBar { Margin = new Thickness(0, 2, 0, 10) };
            bar.SetSegments(cats.Select(c => new Segment(c.Label, c.Bytes, CategoryColor(c.Category))).ToList());
            List.Children.Add(bar);
        }

        foreach (var c in cats)
        {
            var swatch = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = Fill(c.Category), VerticalAlignment = VerticalAlignment.Center };
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            title.Children.Add(swatch);
            title.Children.Add(new TextBlock { Text = c.Label, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(Fact($"{c.Files:N0} file{(c.Files == 1 ? "" : "s")}"));
            var left = new StackPanel();
            left.Children.Add(title);
            left.Children.Add(Bar((double)c.Bytes / total, Fill(c.Category)));

            var grid = RowGrid(left, SizeBlock(c.Bytes, Percent(c.Bytes, total)), null);
            var card = CardButton(grid, $"{c.Label}: show the largest");
            ToolTipService.SetToolTip(card, $"{Fmt.Bytes((ulong)c.Bytes)} in {c.Files:N0} file{(c.Files == 1 ? "" : "s")}. Click to show the largest {c.Label.ToLowerInvariant()} below this folder");
            var category = c.Category;
            card.Click += (_, _) => ShowLargestOf(category);
            List.Children.Add(card);
        }
        List.Children.Add(Muted("By file extension. Click a type to see its largest files."));
    }

    private void RenderOld(StorageTree tree, int dir)
    {
        int days = StorageSession.OldDays;
        const int Shown = 200;
        var files = tree.OldFiles(dir, days, OldFileMinBytes, Shown);
        if (files.Count == 0)
        {
            List.Children.Add(Muted($"No file of 1 MB or more below this folder has gone unchanged that long. Try a shorter time."));
            return;
        }
        SetExport(tree, $"powerx-storage-old-{Slug(tree.Folder(dir).Name)}.csv", files, null);
        long max = Math.Max(1, files[0].Size);
        long sum = files.Sum(f => f.Size);
        // A full list is only the top of what there is: its count and total are not the folder's.
        string what = files.Count < Shown
            ? $"{files.Count} file{Fmt.S(files.Count)} of 1 MB or more, {Fmt.Bytes((ulong)sum)} together, largest first. "
            : $"The {Shown} largest files of 1 MB or more, {Fmt.Bytes((ulong)sum)} together. There may be more. ";
        List.Children.Add(Muted(what +
                                "\u201CChanged\u201D is the last time the file was written; Windows does not reliably record when a file was last opened."));
        foreach (var f in files) List.Children.Add(ItemRow(tree, f, max, relativeTo: dir, barIsShareOfParent: false, showModified: true));
    }

    private void RenderDuplicates(StorageTree tree, int dir)
    {
        if (StorageSession.FindingDuplicates)
        {
            var p = StorageSession.DuplicateProgress;
            var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            panel.Children.Add(new ProgressBar
            {
                IsIndeterminate = p is null || p.FilesTotal == 0,
                Maximum = Math.Max(1, p?.FilesTotal ?? 1),
                Value = p?.FilesDone ?? 0,
            });
            panel.Children.Add(Muted(p is null
                ? "Looking for files of the same size\u2026"
                : $"{p.Stage}: {p.FilesDone:N0} of {p.FilesTotal:N0} files, {Fmt.Bytes((ulong)p.BytesRead)} read."));
            List.Children.Add(panel);
            return;
        }
        if (StorageSession.DuplicateError is { } error)
        {
            List.Children.Add(Muted($"Could not finish comparing files. {error}"));
            return;
        }
        if (StorageSession.Duplicates is not { } result)
        {
            List.Children.Add(Muted("Find files with identical content below this folder. Files are compared by size, then by their " +
                                    "first and last 64 KB, then in full, so most are never read completely. Files under 1 MB are " +
                                    "left out. Nothing is changed: you decide what to send to the Recycle Bin."));
            return;
        }

        string where = StorageSession.DuplicatesDir >= 0 && StorageSession.DuplicatesDir < tree.FolderCount
            ? tree.PathOf(StorageSession.DuplicatesDir) : tree.RootPath;
        var head = $"{result.Groups.Count} set{Fmt.S(result.Groups.Count)} of identical files in {where}; " +
                   $"{Fmt.Bytes((ulong)result.Reclaimable)} could be freed by keeping one copy of each.";
        if (!result.Complete) head += " Stopped before the end.";
        if (result.Unreadable > 0) head += $" Skipped {result.Unreadable:N0} file{Fmt.S(result.Unreadable)} that changed size or could not be read.";
        List.Children.Add(Muted(head));
        if (result.Groups.Count == 0) return;
        _export = () => ("powerx-storage-duplicates.csv", new[] { "Set", "Path", "SizeBytes", "CopiesInSet" },
            result.Groups.SelectMany((g, i) => g.Paths.Select(path =>
                (IReadOnlyList<string>)[(i + 1).ToString(), path, g.Size.ToString(), g.Paths.Count.ToString()])).ToList());

        int shown = 0;
        foreach (var g in result.Groups)
        {
            if (shown >= 100) break;
            shown++;
            var card = new StackPanel { Spacing = 2 };
            var title = new ShrinkRow { Spacing = 8 };
            var name = new TextBlock
            {
                Text = $"{g.Paths.Count} copies of {System.IO.Path.GetFileName(g.Paths[0])}",
                Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
            };
            ShrinkRow.SetShrinkOrder(name, 2);
            ShrinkRow.SetShrinkMin(name, 80);
            title.Children.Add(name);
            title.Children.Add(Fact($"{Fmt.Bytes((ulong)g.Size)} each, {Fmt.Bytes((ulong)g.Reclaimable)} could be freed"));
            card.Children.Add(title);
            foreach (var path in g.Paths)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new TextBlock
                {
                    Text = path, Style = (Style)AppResources.Get("MonoStyle"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
                };
                var found = tree.Find(path);
                ToolTipService.SetToolTip(text, found is not null ? ItemTooltip(tree, found) : path);
                row.Children.Add(text);
                var more = MoreButton(path, false, found, g.Size);
                Grid.SetColumn(more, 1);
                row.Children.Add(more);
                card.Children.Add(row);
            }
            List.Children.Add(new Border { Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 2, 0, 2), Child = card });
        }
        if (ListCapNote.Build(shown, result.Groups.Count, "The rest free less space.") is { } note) List.Children.Add(note);
    }

    // ---------------------------------------------------------------- export

    /// <summary>Folders, Largest files and Old files export the same columns: what is on screen,
    /// with its filters, as numbers a spreadsheet can sum (bytes, not "1.2 GB").</summary>
    private void SetExport(StorageTree tree, string fileName, IReadOnlyList<StorageItem> items, long? shareOf)
    {
        if (items.Count == 0) { _export = null; return; }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        _export = () => (fileName,
            shareOf is null
                ? new[] { "Name", "Kind", "Path", "SizeBytes", "OnDiskBytes", "Files", "Modified" }
                : new[] { "Name", "Kind", "Path", "SizeBytes", "OnDiskBytes", "Files", "Modified", "PercentOfFolder" },
            items.Select(i =>
            {
                var row = new List<string>
                {
                    i.Name, i.IsDirectory ? "Folder" : i.IsOnlineOnly ? "Online-only file" : FileCategories.Label(i.Category),
                    tree.PathOf(i), i.Size.ToString(inv), i.Allocated.ToString(inv), i.Files.ToString(inv),
                    i.LastWriteUtc > DateTime.MinValue ? i.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", inv) : "",
                };
                if (shareOf is { } whole) row.Add((100.0 * i.Size / Math.Max(1, whole)).ToString("0.0", inv));
                return (IReadOnlyList<string>)row;
            }).ToList());
    }

    private static string Slug(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray();
        string s = new string(chars).Trim('-');
        while (s.Contains("--", StringComparison.Ordinal)) s = s.Replace("--", "-", StringComparison.Ordinal);
        return s.Length == 0 ? "drive" : s.Length > 40 ? s[..40] : s;
    }

    // ---------------------------------------------------------------- rows

    /// <summary>Full path, then size, size on disk, files and when it last changed: the tooltip of
    /// every row and map block.</summary>
    private static string ItemTooltip(StorageTree tree, StorageItem item)
    {
        var sb = new System.Text.StringBuilder(tree.PathOf(item));
        sb.Append('\n').Append(item.IsOnlineOnly
            ? $"{Fmt.Bytes((ulong)item.OnlineOnly)}, online-only (takes no space here)"
            : $"{Fmt.Bytes((ulong)Math.Max(0, item.Size))} \u00B7 {Fmt.Bytes((ulong)Math.Max(0, item.Allocated))} on disk");
        if (item.IsDirectory)
            sb.Append($" \u00B7 {item.Files:N0} file{(item.Files == 1 ? "" : "s")}, {item.Folders:N0} folder{(item.Folders == 1 ? "" : "s")}");
        if (item.IsDirectory && item.OnlineOnly > 0) sb.Append($"\nPlus {Fmt.Bytes((ulong)item.OnlineOnly)} online-only");
        if (item.LastWriteUtc > DateTime.MinValue) sb.Append($"\nModified {item.LastWriteUtc.ToLocalTime():d MMM yyyy, HH:mm}");
        if (item.Denied) sb.Append("\nCould not be read completely (access denied)");
        return sb.ToString();
    }

    /// <summary>One folder or file: icon, name, where it is (for files from deeper down), a bar
    /// for its share, its size and percentage, and the ... menu. A folder row drills in.</summary>
    private FrameworkElement ItemRow(StorageTree tree, StorageItem item, long scale, int? relativeTo,
                                     bool barIsShareOfParent = true, bool showModified = false)
    {
        var title = new ShrinkRow { Spacing = 8 };
        title.Children.Add(new FontIcon
        {
            Glyph = item.IsDirectory ? "\uE8B7" : item.IsOnlineOnly ? "\uE753" : "\uE7C3",
            FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
        });
        var nameText = new TextBlock
        {
            Text = item.Name,
            Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        string path = tree.PathOf(item);
        ShrinkRow.SetShrinkOrder(nameText, 2);
        ShrinkRow.SetShrinkMin(nameText, 80);
        title.Children.Add(nameText);

        if (relativeTo is int baseDir && !item.IsDirectory && item.ParentDir != baseDir)
        {
            string rel = System.IO.Path.GetRelativePath(tree.PathOf(baseDir), tree.PathOf(item.ParentDir));
            var relText = Fact(rel);
            relText.TextTrimming = TextTrimming.CharacterEllipsis;
            ShrinkRow.SetShrinkOrder(relText, 1);
            title.Children.Add(relText);
        }
        if (item.IsDirectory && item.Files > 0) title.Children.Add(Fact($"{item.Files:N0} file{(item.Files == 1 ? "" : "s")}"));
        if (showModified && item.LastWriteUtc > DateTime.MinValue)
            title.Children.Add(Fact($"changed {item.LastWriteUtc.ToLocalTime():d MMM yyyy}"));
        if (item.OnlineOnly > 0)
            title.Children.Add(Fact(item.IsDirectory ? $"+{Fmt.Bytes((ulong)item.OnlineOnly)} online-only" : "online-only"));
        if (item.Denied) title.Children.Add(Fact("access denied"));

        var left = new StackPanel();
        left.Children.Add(title);
        double frac = (double)Math.Max(0, item.Size) / Math.Max(1, scale);
        left.Children.Add(Bar(frac, item.IsDirectory ? FolderBrush : Fill(item.Category)));

        string? pct = barIsShareOfParent ? Percent(item.Size, scale) : null;
        var grid = RowGrid(left, SizeBlock(item.Size, pct), MoreButton(path, item.IsDirectory, item, item.Size));
        string tip = ItemTooltip(tree, item);

        if (item.IsDirectory)
        {
            var card = CardButton(grid, $"Open {item.Name}, {Fmt.Bytes((ulong)Math.Max(0, item.Size))}");
            card.Tag = item;
            card.Click += (_, _) => Navigate(item.Index);
            ToolTipService.SetToolTip(card, tip);
            AttachContextMenu(card, path, true, item, item.Size);
            return card;
        }
        var border = new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Padding = new Thickness(12, 9, 12, 11),
            Margin = new Thickness(0, 2, 0, 2),
            Child = grid,
        };
        ToolTipService.SetToolTip(border, tip);
        AttachContextMenu(border, path, false, item, item.Size);
        return border;
    }

    /// <summary>Right-click (or Shift+F10, or the menu key) opens the same menu as the ... button.
    /// Built when asked for, not per row: a 400-row list would otherwise make 400 menus.</summary>
    private void AttachContextMenu(UIElement target, string path, bool isDir, StorageItem? item, long size)
    {
        target.ContextRequested += (s, args) =>
        {
            if (s is not FrameworkElement element) return;
            var menu = Menu(path, isDir, item, size);
            if (args.TryGetPosition(element, out var point)) menu.ShowAt(element, point);
            else menu.ShowAt(element);
            args.Handled = true;
        };
    }

    private static Grid RowGrid(FrameworkElement left, FrameworkElement size, FrameworkElement? action)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(size, 1);
        grid.Children.Add(left);
        grid.Children.Add(size);
        if (action is not null) { Grid.SetColumn(action, 2); grid.Children.Add(action); }
        return grid;
    }

    private static Button CardButton(UIElement content, string name)
    {
        var card = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = AppResources.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = AppResources.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 11),
            Margin = new Thickness(0, 2, 0, 2),
            Content = content,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, name);
        return card;
    }

    /// <summary>Size and share in a fixed-width column, right-aligned in a monospaced face (so the
    /// digits line up like tabular figures) and every bar ends at the same x.</summary>
    private static FrameworkElement SizeBlock(long bytes, string? percent)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 88 };
        panel.Children.Add(new TextBlock
        {
            Text = Fmt.Bytes((ulong)Math.Max(0, bytes)),
            Style = (Style)AppResources.Get("NumberStyle"),
            TextAlignment = TextAlignment.Right,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });
        if (percent is not null)
            panel.Children.Add(new TextBlock
            {
                Text = percent, Style = (Style)AppResources.Get("NumberStyle"), FontSize = 11, TextAlignment = TextAlignment.Right,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
            });
        return panel;
    }

    private static Grid Bar(double fraction, Brush fill)
    {
        double frac = fraction <= 0 ? 0 : Math.Clamp(fraction, 0.004, 1);
        var bar = new Grid { Height = 6, CornerRadius = new CornerRadius(3), Background = AppResources.Brush("ControlAltFillColorSecondaryBrush"), Margin = new Thickness(0, 5, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(frac, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - frac, GridUnitType.Star) });
        if (frac > 0) bar.Children.Add(new Grid { Background = fill, CornerRadius = new CornerRadius(3) });
        return bar;
    }

    private static string Percent(long part, long whole)
    {
        double p = whole <= 0 ? 0 : 100.0 * part / whole;
        return p >= 10 ? $"{p:0}%" : p >= 0.1 ? $"{p:0.0}%" : part > 0 ? "<0.1%" : "0%";
    }

    private static TextBlock Muted(string text) => new()
    {
        Text = text, Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4),
    };

    private static TextBlock Fact(string text) => new()
    {
        Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap,
        Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
    };

    // ---------------------------------------------------------------- colours

    private static readonly Brush FolderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x3F, 0x7B, 0xE0));

    private static Color CategoryColor(FileCategory c) => c switch
    {
        FileCategory.Videos => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x7A, 0x4F, 0xD6),
        FileCategory.Pictures => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xB0, 0x4F, 0xB8),
        FileCategory.Music => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x1F, 0x8F, 0x86),
        FileCategory.Documents => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xB8, 0x7A, 0x1E),
        FileCategory.Archives => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x3E, 0x8E, 0x41),
        FileCategory.Installers => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xC2, 0x4E, 0x3E),
        FileCategory.Code => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x2F, 0x7F, 0xB5),
        FileCategory.System => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x5E, 0x67, 0x78),
        _ => Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x76, 0x7E, 0x8C),
    };

    private static readonly Dictionary<FileCategory, Brush> CategoryBrushes = new();

    // The folder blue, one step darker for each smaller folder, so neighbours on the map can be
    // told apart. Darker only: the labels on top are white.
    private static readonly Brush[] FolderShades = Enumerable.Range(0, 7).Select(i =>
    {
        double k = 1 - i * 0.075;
        return (Brush)new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, (byte)(0x3F * k), (byte)(0x7B * k), (byte)(0xE0 * k)));
    }).ToArray();

    /// <summary>Below this share of the map a block is a sliver with no room for its name.</summary>
    private const double SmallestBlock = 0.015;

    /// <summary>The blocks of a map, given largest first: folders shaded by rank, and everything
    /// too small to be labelled drawn as one block that says how many items it stands for.</summary>
    private static List<TreemapItem> MapBlocks(IEnumerable<TreemapItem> largestFirst)
    {
        var all = largestFirst.ToList();
        double total = all.Sum(i => i.Value);
        int keep = Math.Min(80, all.Count(i => i.Value >= total * SmallestBlock));
        if (all.Count - keep < 2) keep = Math.Min(80, all.Count);   // one small item is better off as itself
        int folder = 0;
        var blocks = all.Take(keep).Select(i => ReferenceEquals(i.Fill, FolderBrush)
            ? i with { Fill = FolderShades[Math.Min(folder++, FolderShades.Length - 1)] } : i).ToList();
        var rest = all.Skip(keep).ToList();
        if (rest.Count > 0)
        {
            string size = Fmt.Bytes(rest.Sum(i => i.Value));
            blocks.Add(new TreemapItem($"{rest.Count:N0} smaller", size, rest.Sum(i => i.Value), Fill(FileCategory.Other), null,
                $"{rest.Count:N0} smaller items, {size} together:\n" + string.Join("\n", rest.Take(8).Select(i => $"{i.Label}  {i.Detail}"))
                + (rest.Count > 8 ? "\n\u2026" : "")));
        }
        return blocks;
    }

    /// <summary>The folder blue, or a file type's colour, for bars, swatches and the map (which
    /// darkens any fill that is too light for its white labels).</summary>
    private static Brush Fill(FileCategory? category)
    {
        if (category is not { } c) return FolderBrush;
        if (!CategoryBrushes.TryGetValue(c, out var b)) CategoryBrushes[c] = b = new SolidColorBrush(CategoryColor(c));
        return b;
    }

    // ---------------------------------------------------------------- actions

    private Button MoreButton(string path, bool isDir, StorageItem? item, long size)
    {
        var btn = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 },
            Padding = new Thickness(8, 5, 8, 5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        btn.Click += (_, _) => Menu(path, isDir, item, size).ShowAt(btn);
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, $"More actions for {name}");
        ToolTipService.SetToolTip(btn, "More");
        return btn;
    }

    private MenuFlyout Menu(string path, bool isDir, StorageItem? item, long size)
    {
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = isDir ? "Open in Explorer" : "Show in folder", Icon = new FontIcon { Glyph = "\uE838" } };
        // The fast scan's <NTFS metadata> pseudo-folder is not a real folder: nothing to open.
        if (path.Contains(StorageTree.MetadataFolderName, StringComparison.Ordinal))
        {
            open.IsEnabled = false;
            ToolTipService.SetToolTip(open, "NTFS system files ($MFT, the change journal, folder indexes) are not a folder you can open.");
        }
        else open.Click += (_, _) => OpenInExplorer(path, isDir);
        menu.Items.Add(open);
        var copy = new MenuFlyoutItem { Text = "Copy path", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) => Services.Clip.SetText(path);
        menu.Items.Add(copy);
        menu.Items.Add(new MenuFlyoutSeparator());
        var recycle = new MenuFlyoutItem { Text = "Send to Recycle Bin\u2026", Icon = new FontIcon { Glyph = "\uE74D" } };
        if (StorageSafety.WhyNotRemovable(path, _protected) is { } why)
        {
            recycle.IsEnabled = false;
            ToolTipService.SetToolTip(recycle, why);
            recycle.Text = "Send to Recycle Bin (protected)";
        }
        else if (StorageSession.Recycling is not null)
        {
            recycle.IsEnabled = false;
            recycle.Text = "Send to Recycle Bin (busy)";
            ToolTipService.SetToolTip(recycle, "Another item is being sent to the Recycle Bin; wait for it to finish.");
        }
        else recycle.Click += async (_, _) => await RecycleAsync(path, isDir, item, size);
        menu.Items.Add(recycle);
        return menu;
    }

    private static void OpenInExplorer(string path, bool isDir)
    {
        if (DemoData.RefuseChanges()) return;
        var r = PowerX.Core.Processes.ShellLauncher.ShowInExplorer(path, isDir && System.IO.Directory.Exists(path));
        if (r.Success) return;
        App.Log("Storage.Open", new InvalidOperationException(r.Message));
        _ = Dialogs.InfoAsync("Could not open this in Explorer", $"{path}\n\n{r.Message}");
    }

    private async Task RecycleAsync(string path, bool isDir, StorageItem? item, long size)
    {
        if (StorageSession.Recycling is not null) return;
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;
        string what = isDir && item is not null
            ? $"{Fmt.Bytes((ulong)Math.Max(0, size))} in {item.Files:N0} file{(item.Files == 1 ? "" : "s")}"
            : Fmt.Bytes((ulong)Math.Max(0, size));
        long online = item?.OnlineOnly ?? 0;
        // "0 B" for a cloud file that is not on this PC says nothing about what is deleted.
        if (item is { IsOnlineOnly: true }) what = $"{Fmt.Bytes((ulong)online)}, online-only";
        bool onlyCopy = StorageSession.View == StorageView.Duplicates
            && StorageSession.Duplicates?.Groups.FirstOrDefault(g => g.Paths.Contains(path)) is { } group
            && !await Task.Run(() => DuplicateFinder.AnotherCopyRemains(group, path));
        var text = new StackPanel { Spacing = 8, MaxWidth = 460 };
        text.Children.Add(new TextBlock { Text = path, Style = (Style)AppResources.Get("MonoStyle"), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = $"{what}. {StorageSafety.RestoreNote(size, online)}",
            TextWrapping = TextWrapping.Wrap,
        });
        if (onlyCopy)
            text.Children.Add(new TextBlock
            {
                Text = "The other copies have been removed or changed since the search, so this may be the only one left.",
                TextWrapping = TextWrapping.Wrap, Foreground = AppResources.Brush("SystemFillColorCautionBrush"),
            });
        if (!await Dialogs.ConfirmAsync($"Send \u201C{name}\u201D to the Recycle Bin?", text, "Send to Recycle Bin", destructive: true, root: XamlRoot))
            return;
        // Checked again after the question: another item may have started while it was open.
        if (StorageSession.Recycling is not null) return;

        StorageSession.Recycling = path;
        StorageSession.RecycleResult = null;
        StorageSession.Raise();
        string? error;
        try
        {
            error = DemoData.Active ? null : await RunOnStaThread(() => StorageSafety.SendToRecycleBin(path, _protected));
        }
        finally
        {
            StorageSession.Recycling = null;
        }
        if (error is not null)
        {
            // Nothing is taken out of the tree: what is still there is still counted. Scan again
            // after a partial move to see the new figures.
            StorageSession.RecycleResult = ($"\u201C{name}\u201D was not sent to the Recycle Bin", error, true);
            StorageSession.Raise();
            return;
        }
        // Looked up by path in the tree as it is now: the item's index belongs to the tree the
        // menu was built from, and a scan running in the background may have replaced it since
        // (the old index would take an unrelated folder's figures out of the new tree).
        if (StorageSession.Tree is { } tree && tree.Find(path) is { } found) tree.MarkRemoved(found);
        StorageSession.Forget(path);
        StorageSession.RecycleResult = item is { IsOnlineOnly: true }
            ? ($"Deleted \u201C{name}\u201D", $"{what}. It is also gone from the cloud; look for it in the recycle bin on the cloud service's website.", false)
            : ($"Sent \u201C{name}\u201D to the Recycle Bin",
                $"{what}. The space comes back when the Recycle Bin is emptied; until then you can restore it from there."
                + (online > 0 ? " Its online-only files are in the cloud service's recycle bin instead." : ""), false);
        _contentKey = null;
        int focused = FocusedRow();
        StorageSession.Raise();
        if (focused >= 0) DispatcherQueue.TryEnqueue(() => FocusRow(focused));
    }

    /// <summary>The list row holding the keyboard focus, or -1.</summary>
    private int FocusedRow()
    {
        if (XamlRoot is null || Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is not Control { FocusState: FocusState.Keyboard } focused)
            return -1;
        for (DependencyObject? d = focused; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is UIElement row && List.Children.IndexOf(row) is >= 0 and var i) return i;
        return -1;
    }

    /// <summary>The list was rebuilt without the row that had the keyboard: go on from the one
    /// now in its place (a folder row itself, or a file row's More button).</summary>
    private void FocusRow(int index)
    {
        for (int i = Math.Min(index, List.Children.Count - 1); i >= 0; i--)
        {
            if (RowButton(List.Children[i]) is { } target) { target.Focus(FocusState.Keyboard); return; }
        }
    }

    /// <summary>What the keyboard can reach in a row: the row itself, or a file row's More button.</summary>
    private static Button? RowButton(UIElement row) => row switch
    {
        Button card => card,
        Border { Child: Grid grid } => grid.Children.OfType<Button>().FirstOrDefault(),
        _ => null,
    };

    /// <summary>The shell's file operations expect a single-threaded apartment, and moving a big
    /// folder takes a while: run it on its own STA thread instead of the UI thread.</summary>
    private static Task<string?> RunOnStaThread(Func<string?> work)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { App.Log("Storage.Recycle", ex); tcs.SetResult(ex.Message); }
        }) { IsBackground = true, Name = "PowerX recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }
}
