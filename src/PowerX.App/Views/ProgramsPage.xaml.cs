using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PowerX.Core.Programs;

namespace PowerX.App.Views;

/// <summary>A record: rows for the same entry are equal, so a refresh leaves them alone.</summary>
public sealed record ProgramVm
{
    public required InstalledProgram Program { get; init; }
    public string Name => Program.Name;
    public string Publisher => string.IsNullOrWhiteSpace(Program.Publisher) ? "Unknown publisher" : Program.Publisher;
    public string Size => Program.EstimatedSizeBytes > 0 ? Fmt.Bytes((ulong)Program.EstimatedSizeBytes) : "size not given";

    /// <summary>The line under the name: publisher, version, date, and who it is installed for.</summary>
    public string Detail => string.Join("  ·  ", new[]
    {
        Publisher,
        // Some installers write the "v" themselves.
        string.IsNullOrWhiteSpace(Program.Version) ? null
            : char.IsAsciiDigit(Program.Version.Trim()[0]) ? $"v{Program.Version.Trim()}" : Program.Version.Trim(),
        Program.InstalledOn is { } d ? $"installed {d:d}" : null,
        Program.Scope switch
        {
            "machine" => "all users",
            "machine (32-bit)" => "all users, 32-bit",
            "user" => "this user only",
            var other => other,
        },
    }.Where(x => !string.IsNullOrEmpty(x)));
    /// <summary>What a screen reader announces for the row's button: every row has one.</summary>
    public string UninstallLabel => $"Uninstall {Name}";
}

public sealed partial class ProgramsPage : Page
{
    private readonly ObservableCollection<ProgramVm> _view = [];
    private List<ProgramVm> _all = [];
    private string _filter = "";
    private int _sort;
    private bool _loaded;

    public ProgramsPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        List.ItemsSource = _view;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        RefreshButton.IsEnabled = false;
        IReadOnlyList<InstalledProgram> progs;
        try
        {
            progs = Services.DemoData.Active ? Services.DemoData.Programs() : await Task.Run(() => InstalledPrograms.Enumerate());
        }
        catch (Exception ex)
        {
            App.Log("Programs.Enumerate", ex);
            Summary.Text = "Could not read installed programs: " + ex.Message;
            RefreshButton.IsEnabled = true;
            return;
        }
        RefreshButton.IsEnabled = true;
        _loaded = true;
        Show(progs);
        Render();
    }

    private void Show(IReadOnlyList<InstalledProgram> progs)
    {
        _all = progs.Select(p => new ProgramVm { Program = p }).ToList();
        long totalSize = _all.Sum(p => p.Program.EstimatedSizeBytes);
        Summary.Text = $"{_all.Count} program{Fmt.S(_all.Count)} · {Fmt.Bytes((ulong)totalSize)} on disk (reported)";
    }

    /// <summary>Set while the page is on screen; leaving it ends the wait for an uninstaller.</summary>
    private CancellationTokenSource? _visit;

    /// <summary>The page is cached, so without this it kept the list of its first visit.</summary>
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _visit = new CancellationTokenSource();
        if (_loaded) _ = UpdateAsync(_visit.Token);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _visit?.Cancel();
    }

    /// <summary>Read the list again and change only the rows that differ, keeping the place.</summary>
    private async Task UpdateAsync(CancellationToken ct)
    {
        if (Services.DemoData.Active) return;
        try
        {
            var progs = await Task.Run(() => InstalledPrograms.Enumerate(), ct);
            // A Rescan pressed meanwhile shows its own result.
            if (ct.IsCancellationRequested || !RefreshButton.IsEnabled || progs.SequenceEqual(_all.Select(p => p.Program))) return;
            Show(progs);
            Render(keepRows: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("Programs.Update", ex); }   // the list on screen stays
    }

    /// <summary>Take the program out of the list once its uninstaller has removed its entry.</summary>
    private async Task WatchUninstallAsync(InstalledProgram program, CancellationToken ct)
    {
        try
        {
            // Long enough for a big suite; a cancelled uninstaller just lets this run out.
            for (int i = 0; i < 600; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                if (await Task.Run(() => InstalledPrograms.IsListed(program), ct)) continue;
                await UpdateAsync(ct);
                return;
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        _filter = Filter.Text.Trim();
        if (_loaded) Render();
    }

    private void Sort_Changed(object sender, SelectionChangedEventArgs e)
    {
        _sort = (sender as ComboBox)?.SelectedIndex ?? 0;
        if (_loaded) Render();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void Render(bool keepRows = false)
    {
        IEnumerable<ProgramVm> shown = _all;
        if (_filter.Length > 0)
            shown = shown.Where(p =>
                p.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                p.Publisher.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        shown = _sort switch
        {
            1 => shown.OrderByDescending(p => p.Program.EstimatedSizeBytes),
            2 => shown.OrderByDescending(p => p.Program.InstalledOn ?? DateTimeOffset.MinValue),
            _ => shown.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        };

        if (keepRows)
        {
            // The same order and search as before: take out what is gone, put in what is new.
            var want = shown.ToList();
            var keep = want.ToHashSet();
            for (int i = _view.Count - 1; i >= 0; i--)
                if (!keep.Contains(_view[i])) _view.RemoveAt(i);
            for (int i = 0; i < want.Count; i++)
                if (i >= _view.Count || _view[i] != want[i]) _view.Insert(i, want[i]);
            while (_view.Count > want.Count) _view.RemoveAt(_view.Count - 1);
            shown = [];
        }
        else _view.Clear();
        // No cap: the list is a virtualizing ListView (in a star row), so only the rows on screen
        // are realized. The 1000 it used to stop at hid the rest of a big machine's programs.
        foreach (var p in shown) _view.Add(p);

        EmptyText.Text = Fmt.NoMatch("programs", _filter, _all.Count,
            "No installed programs were found. Press Rescan to read the list again.");
        EmptyText.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The installed-program list as a file, like the Drivers, Event log, Firewall and
    /// Scheduled tasks pages offer: the usual "what is on this PC" question from a support chat.</summary>
    // Exceptions (a file held open by Excel, a folder that cannot be written) are reported
    // in a dialog by CsvExport, not swallowed here.
    private async void Export_Click(object sender, RoutedEventArgs e) =>
        await Services.CsvExport.SaveAsync("Programs", "powerx-programs.csv", "Save the installed program list",
            ["Name", "Publisher", "Version", "InstalledOn", "SizeBytes", "Scope"],
            () => _all.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => (IReadOnlyList<string>)[
                p.Program.Name, p.Program.Publisher, p.Program.Version,
                p.Program.InstalledOn?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                p.Program.EstimatedSizeBytes > 0 ? p.Program.EstimatedSizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture) : "",
                p.Program.Scope,
            ]));

    /// <summary>The uninstall question is on screen or on its way: a second click on the button
    /// would queue it again and could start the uninstaller twice.</summary>
    private bool _asking;

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        // The row's own item, not a lookup by name: two versions of one program (or a machine
        // and a per-user install) share a name, and the name alone could pick the other one.
        if ((sender as FrameworkElement)?.DataContext is not ProgramVm vm || _asking) return;
        _asking = true;
        try { await UninstallAsync(vm); }
        finally { _asking = false; }
    }

    private async Task UninstallAsync(ProgramVm vm)
    {
        if (Services.DemoData.Active)
        {
            await Services.Dialogs.InfoAsync("Demo mode", "These programs are sample data, so nothing was started.", XamlRoot);
            return;
        }

        var ok = await Services.Dialogs.ShowAsync(new ContentDialog
        {
            Title = $"Uninstall {vm.Name}?",
            Content = vm.Program.IsPerUser
                ? "This launches the program's own uninstaller with your normal rights, as Settings does for apps installed just for you. Follow its prompts. PowerX doesn't delete anything itself."
                : "This launches the program's own uninstaller. Follow its prompts. PowerX doesn't delete anything itself.",
            PrimaryButtonText = "Uninstall",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        });
        if (ok != ContentDialogResult.Primary) return;

        var result = InstalledPrograms.Uninstall(vm.Program, quiet: false);
        if (!result.Success)
            await Services.Dialogs.ShowAsync(new ContentDialog
            {
                Title = "Could not start the uninstaller",
                Content = result.Message ?? "Unknown error.",
                CloseButtonText = "OK", XamlRoot = XamlRoot,
            });
        else if (_visit is { IsCancellationRequested: false } visit)
            _ = WatchUninstallAsync(vm.Program, visit.Token);
    }
}
