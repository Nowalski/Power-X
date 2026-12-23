using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.Core.Programs;

namespace PowerX.App.Views;

public sealed class ProgramVm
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
        _all = progs.Select(p => new ProgramVm { Program = p }).ToList();
        long totalSize = _all.Sum(p => p.Program.EstimatedSizeBytes);
        Summary.Text = $"{_all.Count} program{Fmt.S(_all.Count)} · {Fmt.Bytes((ulong)totalSize)} on disk (reported)";
        RefreshButton.IsEnabled = true;
        _loaded = true;
        Render();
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

    private void Render()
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

        _view.Clear();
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
    }
}
