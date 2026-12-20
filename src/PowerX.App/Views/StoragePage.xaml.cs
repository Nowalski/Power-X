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
/// files and duplicates. Removing something only ever sends it to the Recycle Bin, after a
/// confirmation that names it and its size, and never Windows, programs or profile folders.
/// </summary>
public sealed partial class StoragePage : Page
{
    /// <summary>Rows are built cards in a plain StackPanel (every one realized), so a long list
    /// stops here and says so; the rest are the smallest ones.</summary>
    private const int MaxRows = 400;

    private const long OldFileMinBytes = 1024 * 1024;

    private static readonly (string Label, int Days)[] OldChoices =
    [
        ("Not changed for 3 months", 90), ("Not changed for 6 months", 182),
        ("Not changed for 1 year", 365), ("Not changed for 2 years", 730), ("Not changed for 5 years", 1826),
    ];

    private readonly ProtectedFolders _protected = DemoData.Active
        ? new ProtectedFolders([@"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)"],
                               [@"C:\Users", @"C:\Users\user", @"C:\ProgramData", @"C:\Users\user\Documents", @"C:\Users\user\Downloads",
                                @"C:\Users\user\AppData", @"C:\Users\user\Videos", @"C:\Users\user\Pictures", @"C:\Users\user\Music"])
        : ProtectedFolders.Current();
    private bool _settingRoot;
    private bool _visited;
    private DispatcherQueueTimer? _clock;
    private object? _contentKey;

    public StoragePage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);

        var roots = DemoData.Active ? new[] { @"C:\", @"C:\Users\user" } : FolderSizer.Roots().ToArray();
        _settingRoot = true;
        foreach (var r in roots) RootBox.Items.Add(r);
        if (roots.Length > 0) RootBox.SelectedIndex = 0;
        foreach (var (label, days) in OldChoices) OldDaysBox.Items.Add(new ComboBoxItem { Content = label, Tag = days });
        OldDaysBox.SelectedIndex = Math.Max(0, Array.FindIndex(OldChoices, c => c.Days == StorageSession.OldDays));
        _settingRoot = false;

        Map.ItemInvoked += Map_ItemInvoked;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        StorageSession.Changed += Session_Changed;
        _contentKey = null;
        Render();
        // The first visit measures the first root (the user folder) straightaway, as before.
        if (!_visited && StorageSession.Tree is null && !StorageSession.Scanning && CurrentRootText() is { } first)
            StorageSession.Scan(first);
        _visited = true;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        StorageSession.Changed -= Session_Changed;
        _clock?.Stop();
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
        // Focus leaving the box submits its text too: the folder already shown is not rescanned.
        if (StorageSession.Tree is { } t && t.FindFolder(text) == StorageTree.Root) return;
        StartScan(text);
    }

    private void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentRootText() is { } root) StartScan(root, force: true);
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => StorageSession.StopScan();

    private void StartScan(string path, bool force = false)
    {
        if (path.Length == 2 && path[1] == ':') path += "\\";   // "D:" means the drive, not its current folder
        if (!DemoData.Active && !System.IO.Directory.Exists(path))
        {
            Summary.Text = $"\u201C{path}\u201D is not a folder this PC can open. Pick a drive from the list or type a full path.";
            return;
        }
        // Picking the root that is already scanned just goes back to its top.
        if (!force && StorageSession.Tree is { } t && !StorageSession.Scanning
            && t.FindFolder(path) == StorageTree.Root)
        {
            StorageSession.CurrentDir = StorageTree.Root;
            StorageSession.Raise();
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

    private static void Navigate(int dir)
    {
        StorageSession.CurrentDir = dir;
        StorageSession.TypeFilter = null;
        StorageSession.Raise();
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<StorageView>(tag, out var view))
        {
            if (view != StorageView.LargestFiles) StorageSession.TypeFilter = null;
            StorageSession.View = view;
        }
        StorageSession.Raise();   // also puts the pressed tab back on if it was clicked off
    }

    private void Map_Click(object sender, RoutedEventArgs e)
    {
        StorageSession.ShowMap = MapToggle.IsChecked == true;
        StorageSession.Raise();
    }

    private void OldDays_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_settingRoot || OldDaysBox.SelectedItem is not ComboBoxItem { Tag: int days }) return;
        StorageSession.OldDays = days;
        StorageSession.Raise();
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
                StorageSession.TypeFilter = category;
                StorageSession.View = StorageView.LargestFiles;
                StorageSession.Raise();
                break;
        }
    }

    // ---------------------------------------------------------------- render

    private void Render()
    {
        bool scanning = StorageSession.Scanning;
        var tree = StorageSession.Tree;

        ScanButton.IsEnabled = !scanning;
        ScanText.Text = tree is not null && CurrentRootText() is { } typed && tree.FindFolder(typed) == StorageTree.Root ? "Rescan" : "Scan";
        StopButton.IsEnabled = scanning;
        ProgressCard.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        if (scanning) RenderProgress();
        UpdateClock(scanning);

        bool showTree = tree is not null && !scanning;
        NavRow.Visibility = showTree ? Visibility.Visible : Visibility.Collapsed;
        ViewRow.Visibility = showTree ? Visibility.Visible : Visibility.Collapsed;

        if (scanning)
        {
            Summary.Text = $"Scanning {StorageSession.ScanningPath}. Every folder is measured once; browsing it afterwards is instant.";
            SetContent(null, () => { List.Children.Clear(); Map.Visibility = Visibility.Collapsed; });
            return;
        }
        if (tree is null)
        {
            Summary.Text = StorageSession.Error is { } err
                ? "Could not scan: " + err
                : "Pick a drive or folder and press Scan to see what is using the space.";
            SetContent(null, () =>
            {
                List.Children.Clear();
                Map.Visibility = Visibility.Collapsed;
                List.Children.Add(Muted("Nothing scanned yet. Pick a drive or your user folder above and press Scan."));
            });
            return;
        }

        int dir = Math.Clamp(StorageSession.CurrentDir, 0, tree.FolderCount - 1);
        if (tree.IsRemoved(dir)) dir = StorageTree.Root;
        StorageSession.CurrentDir = dir;
        RenderSummary(tree);
        RenderCrumbs(tree, dir);
        RenderViewRow(dir);

        var view = StorageSession.View;
        var key = (tree, dir, view, StorageSession.OldDays, StorageSession.ShowMap, StorageSession.TypeFilter,
                   StorageSession.Duplicates, StorageSession.FindingDuplicates, StorageSession.DuplicateProgress, tree.Folder(dir).Size);
        SetContent(key, () =>
        {
            List.Children.Clear();
            Map.Visibility = Visibility.Collapsed;
            switch (view)
            {
                case StorageView.LargestFiles: RenderLargest(tree, dir); break;
                case StorageView.FileTypes: RenderTypes(tree, dir); break;
                case StorageView.OldFiles: RenderOld(tree, dir); break;
                case StorageView.Duplicates: RenderDuplicates(tree, dir); break;
                default: RenderFolders(tree, dir); break;
            }
        });
    }

    /// <summary>Rebuild the list only when what it shows changed: progress ticks and clock
    /// updates leave it alone.</summary>
    private void SetContent(object? key, Action build)
    {
        if (key is not null && Equals(key, _contentKey)) return;
        _contentKey = key;
        build();
    }

    private void RenderProgress()
    {
        var p = StorageSession.Progress;
        ProgressFiles.Text = (p?.Files ?? 0).ToString("N0");
        ProgressBytes.Text = Fmt.Bytes((ulong)Math.Max(0, p?.Bytes ?? 0));
        ProgressElapsed.Text = Fmt.Clock(DateTimeOffset.Now - StorageSession.ScanStartedAt);
        ProgressFolder.Text = p?.CurrentFolder ?? StorageSession.ScanningPath;
        ToolTipService.SetToolTip(ProgressFolder, ProgressFolder.Text);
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

    private void RenderSummary(StorageTree tree)
    {
        var root = tree.Folder(StorageTree.Root);
        var parts = new System.Collections.Generic.List<string>
        {
            $"{Fmt.Bytes((ulong)Math.Max(0, root.Size))} in {root.Files:N0} files and {root.Folders:N0} folders " +
            $"({Fmt.Bytes((ulong)Math.Max(0, root.Allocated))} on disk), scanned {Fmt.Ago(DateTimeOffset.Now - tree.ScannedAt)} in {Took(tree.Elapsed)}.",
        };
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
        OldDaysBox.Visibility = view == StorageView.OldFiles ? Visibility.Visible : Visibility.Collapsed;
        DupesButton.Visibility = view == StorageView.Duplicates ? Visibility.Visible : Visibility.Collapsed;
        DupesButton.Content = StorageSession.FindingDuplicates ? "Stop"
            : StorageSession.Duplicates is not null && StorageSession.DuplicatesDir == dir ? "Search again" : "Find duplicates";
    }

    // ---------------------------------------------------------------- views

    private void RenderFolders(StorageTree tree, int dir)
    {
        var folder = tree.Folder(dir);
        var children = tree.Children(dir);
        long parentSize = Math.Max(1, folder.Size);

        if (StorageSession.ShowMap && children.Any(c => c.Size > 0))
        {
            Map.Visibility = Visibility.Visible;
            Map.SetItems(children.Where(c => c.Size > 0).Take(80).Select(c => new TreemapItem(
                c.Name,
                $"{Fmt.Bytes((ulong)c.Size)} \u00B7 {Percent(c.Size, parentSize)}",
                c.Size,
                Fill(c.IsDirectory ? null : c.Category),
                c)).ToList());
        }

        if (children.Count == 0)
        {
            List.Children.Add(Muted(folder.Denied
                ? "This folder could not be read (access denied). Run PowerX as administrator to include it."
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
        var filter = StorageSession.TypeFilter;
        var files = filter is { } cat ? tree.LargestOfCategory(dir, cat, 200) : tree.LargestFiles(dir, 200);
        if (filter is { } f)
        {
            var chip = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 4) };
            chip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            chip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            chip.Children.Add(new TextBlock { Text = $"Only {FileCategories.Label(f).ToLowerInvariant()}", VerticalAlignment = VerticalAlignment.Center });
            var clear = new HyperlinkButton { Content = "Show all types", Padding = new Thickness(4, 2, 4, 2) };
            clear.Click += (_, _) => { StorageSession.TypeFilter = null; StorageSession.Raise(); };
            Grid.SetColumn(clear, 1);
            chip.Children.Add(clear);
            List.Children.Add(chip);
        }
        if (files.Count == 0) { List.Children.Add(Muted("No files here.")); return; }
        long max = Math.Max(1, files[0].Size);
        foreach (var file in files) List.Children.Add(ItemRow(tree, file, max, relativeTo: dir, barIsShareOfParent: false));
        List.Children.Add(Muted($"The {files.Count} largest files below this folder. Online-only cloud files are left out: they take no space here."));
    }

    private void RenderTypes(StorageTree tree, int dir)
    {
        var cats = tree.Categories(dir);
        if (cats.Count == 0) { List.Children.Add(Muted("No files here.")); return; }
        long total = Math.Max(1, cats.Sum(c => c.Bytes));

        if (StorageSession.ShowMap)
        {
            Map.Visibility = Visibility.Visible;
            Map.SetItems(cats.Where(c => c.Bytes > 0).Select(c => new TreemapItem(
                c.Label, $"{Fmt.Bytes((ulong)c.Bytes)} \u00B7 {Percent(c.Bytes, total)}", c.Bytes, Fill(c.Category), c.Category)).ToList());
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
            title.Children.Add(Tertiary($"{c.Files:N0} file{(c.Files == 1 ? "" : "s")}"));
            var left = new StackPanel();
            left.Children.Add(title);
            left.Children.Add(Bar((double)c.Bytes / total, Fill(c.Category)));

            var grid = RowGrid(left, SizeBlock(c.Bytes, Percent(c.Bytes, total)), null);
            var card = CardButton(grid, $"{c.Label}: show the largest");
            ToolTipService.SetToolTip(card, $"Show the largest {c.Label.ToLowerInvariant()} below this folder");
            var category = c.Category;
            card.Click += (_, _) =>
            {
                StorageSession.TypeFilter = category;
                StorageSession.View = StorageView.LargestFiles;
                StorageSession.Raise();
            };
            List.Children.Add(card);
        }
        List.Children.Add(Muted("By file extension. Click a type to see its largest files."));
    }

    private void RenderOld(StorageTree tree, int dir)
    {
        int days = StorageSession.OldDays;
        var files = tree.OldFiles(dir, days, OldFileMinBytes, 200);
        if (files.Count == 0)
        {
            List.Children.Add(Muted($"No file of 1 MB or more below this folder has gone unchanged that long. Try a shorter time."));
            return;
        }
        long max = Math.Max(1, files[0].Size);
        long sum = files.Sum(f => f.Size);
        List.Children.Add(Muted($"{files.Count} file{Fmt.S(files.Count)} of 1 MB or more, {Fmt.Bytes((ulong)sum)} together, largest first. " +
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
                ? "Looking for files of the same size..."
                : $"{p.Stage}: {p.FilesDone:N0} of {p.FilesTotal:N0} files, {Fmt.Bytes((ulong)p.BytesRead)} read."));
            List.Children.Add(panel);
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
        if (result.Unreadable > 0) head += $" {result.Unreadable} file{Fmt.S(result.Unreadable)} could not be read (in use or denied).";
        List.Children.Add(Muted(head));
        if (result.Groups.Count == 0) return;

        int shown = 0;
        foreach (var g in result.Groups)
        {
            if (shown >= 100) break;
            shown++;
            var card = new StackPanel { Spacing = 2 };
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            title.Children.Add(new TextBlock
            {
                Text = $"{g.Paths.Count} copies of {System.IO.Path.GetFileName(g.Paths[0])}",
                Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            title.Children.Add(Tertiary($"{Fmt.Bytes((ulong)g.Size)} each, {Fmt.Bytes((ulong)g.Reclaimable)} could be freed"));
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
                ToolTipService.SetToolTip(text, path);
                row.Children.Add(text);
                var more = MoreButton(path, false, tree.Find(path), g.Size);
                Grid.SetColumn(more, 1);
                row.Children.Add(more);
                card.Children.Add(row);
            }
            List.Children.Add(new Border { Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 2, 0, 2), Child = card });
        }
        if (ListCapNote.Build(shown, result.Groups.Count, "The rest free less space.") is { } note) List.Children.Add(note);
    }

    // ---------------------------------------------------------------- rows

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
        ToolTipService.SetToolTip(nameText, path);
        ShrinkRow.SetShrinkOrder(nameText, 2);
        ShrinkRow.SetShrinkMin(nameText, 80);
        title.Children.Add(nameText);

        if (relativeTo is int baseDir && !item.IsDirectory && item.ParentDir != baseDir)
        {
            string rel = System.IO.Path.GetRelativePath(tree.PathOf(baseDir), tree.PathOf(item.ParentDir));
            var relText = Tertiary(rel);
            relText.TextTrimming = TextTrimming.CharacterEllipsis;
            ShrinkRow.SetShrinkOrder(relText, 1);
            title.Children.Add(relText);
        }
        if (item.IsDirectory && item.Files > 0) title.Children.Add(Tertiary($"{item.Files:N0} file{(item.Files == 1 ? "" : "s")}"));
        if (showModified && item.LastWriteUtc > DateTime.MinValue)
            title.Children.Add(Tertiary($"changed {item.LastWriteUtc.ToLocalTime():d MMM yyyy}"));
        if (item.OnlineOnly > 0)
            title.Children.Add(Tertiary(item.IsDirectory ? $"+{Fmt.Bytes((ulong)item.OnlineOnly)} online-only" : "online-only"));
        if (item.Denied) title.Children.Add(Tertiary("access denied"));

        var left = new StackPanel();
        left.Children.Add(title);
        double frac = (double)Math.Max(0, item.Size) / Math.Max(1, scale);
        left.Children.Add(Bar(frac, item.IsDirectory ? FolderBrush : Fill(item.Category)));

        string? pct = barIsShareOfParent ? Percent(item.Size, scale) : null;
        var grid = RowGrid(left, SizeBlock(item.Size, pct), MoreButton(path, item.IsDirectory, item, item.Size));

        if (item.IsDirectory)
        {
            var card = CardButton(grid, $"Open {item.Name}, {Fmt.Bytes((ulong)Math.Max(0, item.Size))}");
            card.Tag = item;
            card.Click += (_, _) => Navigate(item.Index);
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
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 9, 12, 11),
            Margin = new Thickness(0, 2, 0, 2),
            Content = content,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, name);
        return card;
    }

    /// <summary>Size and share, in a fixed-width column so every bar ends at the same x.</summary>
    private static FrameworkElement SizeBlock(long bytes, string? percent)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 84 };
        panel.Children.Add(new TextBlock
        {
            Text = Fmt.Bytes((ulong)Math.Max(0, bytes)),
            Style = (Style)AppResources.Get("MonoStyle"),
            TextAlignment = TextAlignment.Right,
            Foreground = AppResources.Brush("TextFillColorSecondaryBrush"),
        });
        if (percent is not null)
            panel.Children.Add(new TextBlock
            {
                Text = percent, FontSize = 11, TextAlignment = TextAlignment.Right,
                Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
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

    private static TextBlock Tertiary(string text) => new()
    {
        Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap,
        Foreground = AppResources.Brush("TextFillColorTertiaryBrush"),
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

    /// <summary>The folder blue, or a file type's colour. All dark enough for white labels on the map.</summary>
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
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\'));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, $"More actions for {name}");
        ToolTipService.SetToolTip(btn, "Open, copy path, send to Recycle Bin");
        return btn;
    }

    private MenuFlyout Menu(string path, bool isDir, StorageItem? item, long size)
    {
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = isDir ? "Open in Explorer" : "Show in folder", Icon = new FontIcon { Glyph = "\uE838" } };
        open.Click += (_, _) => OpenInExplorer(path, isDir);
        menu.Items.Add(open);
        var copy = new MenuFlyoutItem { Text = "Copy path", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) => Services.Clip.SetText(path);
        menu.Items.Add(copy);
        menu.Items.Add(new MenuFlyoutSeparator());
        var recycle = new MenuFlyoutItem { Text = "Send to Recycle Bin...", Icon = new FontIcon { Glyph = "\uE74D" } };
        if (StorageSafety.WhyNotRemovable(path, _protected) is { } why)
        {
            recycle.IsEnabled = false;
            ToolTipService.SetToolTip(recycle, why);
            recycle.Text = "Send to Recycle Bin (protected)";
        }
        else recycle.Click += async (_, _) => await RecycleAsync(path, isDir, item, size);
        menu.Items.Add(recycle);
        return menu;
    }

    private static void OpenInExplorer(string path, bool isDir)
    {
        if (DemoData.Active) return;
        try
        {
            var psi = isDir && System.IO.Directory.Exists(path)
                ? new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }
                : new System.Diagnostics.ProcessStartInfo(
                    System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    $"/select,\"{path}\"") { UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex) { App.Log("Storage.Open", ex); }
    }

    private async Task RecycleAsync(string path, bool isDir, StorageItem? item, long size)
    {
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;
        string what = isDir && item is not null
            ? $"{Fmt.Bytes((ulong)Math.Max(0, size))} in {item.Files:N0} file{(item.Files == 1 ? "" : "s")}"
            : Fmt.Bytes((ulong)Math.Max(0, size));
        var text = new StackPanel { Spacing = 8, MaxWidth = 460 };
        text.Children.Add(new TextBlock { Text = path, Style = (Style)AppResources.Get("MonoStyle"), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = $"{what}. You can restore it from the Recycle Bin. If Windows cannot recycle it (too big for the bin, " +
                   "or a drive without one), it asks before deleting it for good.",
            TextWrapping = TextWrapping.Wrap,
        });
        if (!await Dialogs.ConfirmAsync($"Send \u201C{name}\u201D to the Recycle Bin?", text, "Send to Recycle Bin", destructive: true, root: XamlRoot))
            return;

        string? error = DemoData.Active ? null : await RunOnStaThread(() => StorageSafety.SendToRecycleBin(path, _protected));
        if (error is not null)
        {
            // Nothing is taken out of the tree: what is still there is still counted. Scan again
            // after a partial move to see the new figures.
            await Dialogs.InfoAsync("Not sent to the Recycle Bin", error, XamlRoot);
            return;
        }
        // Looked up by path in the tree as it is now: the item's index belongs to the tree the
        // menu was built from, and a scan running in the background may have replaced it since
        // (the old index would take an unrelated folder's figures out of the new tree).
        if (StorageSession.Tree is { } tree && tree.Find(path) is { } found) tree.MarkRemoved(found);
        StorageSession.Forget(path);
        _contentKey = null;
        StorageSession.Raise();
    }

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
