using System.Collections.ObjectModel;
using System.ServiceProcess;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.Core.Services;
using CoreServices = PowerX.Core.Services.ServiceProvider;

namespace PowerX.App.Views;

public sealed partial class ServicesPage : Page
{
    private readonly ObservableCollection<ServiceVm> _view = [];
    private List<ServiceVm> _all = [];
    private string _filter = "";
    private int _show;
    private bool _loaded;

    public ServicesPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        List.ItemsSource = _view;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        RefreshButton.IsEnabled = false;
        IReadOnlyList<ServiceEntry> entries;
        try
        {
            entries = Services.DemoData.Active ? Services.DemoData.ServiceList() : await Task.Run(() => CoreServices.Enumerate());
        }
        catch (Exception ex)
        {
            App.Log("Services.Enumerate", ex);
            Summary.Text = "Could not read services: " + ex.Message;
            return;
        }
        finally { RefreshButton.IsEnabled = true; }
        _all = entries.Select(e => new ServiceVm { Entry = e }).ToList();
        Summary.Text = $"{_all.Count} service{Fmt.S(_all.Count)} · {_all.Count(s => s.IsRunning)} running";
        _loaded = true;
        Render();
    }

    /// <summary>The page is cached, so without this the list kept the states it read on the first
    /// visit: a service started or stopped by Windows, services.msc or a tweak stayed as it was.</summary>
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    /// <summary>The service list as a file, like the Drivers, Event log, Firewall and Scheduled
    /// tasks pages offer.</summary>
    // Exceptions (a file held open by Excel, a folder that cannot be written) are reported
    // in a dialog by CsvExport, not swallowed here.
    private async void Export_Click(object sender, RoutedEventArgs e) =>
        await Services.CsvExport.SaveAsync("Services", "powerx-services.csv", "Save the service list",
            ["Name", "DisplayName", "Status", "StartType", "Account", "Critical", "Path", "Description"],
            () => _all.Select(s => (IReadOnlyList<string>)[
                s.Entry.Name, s.Entry.DisplayName, s.Entry.StatusText, s.Entry.StartModeText,
                s.Entry.Account, s.Entry.IsCritical ? "yes" : "no", s.Entry.ImagePath, s.Entry.Description,
            ]));

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        _filter = Filter.Text.Trim();
        if (_loaded) Render();
    }

    private void Show_Changed(object sender, SelectionChangedEventArgs e)
    {
        _show = (sender as ComboBox)?.SelectedIndex ?? 0;
        if (_loaded) Render();
    }

    private void Render()
    {
        IEnumerable<ServiceVm> shown = _all;
        shown = _show switch
        {
            1 => shown.Where(s => s.IsRunning),
            2 => shown.Where(s => !s.IsRunning),
            3 => shown.Where(s => s.Entry.StartMode is ServiceStartMode2.Automatic or ServiceStartMode2.AutomaticDelayed),
            _ => shown,
        };
        if (_filter.Length > 0)
            shown = shown.Where(s =>
                s.DisplayName.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                s.Description.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        _view.Clear();
        // No cap: a virtualizing ListView (in a star row). Windows 11 has well over 300 services
        // and the 500 it used to stop at could hide the end of "All" without a word.
        foreach (var vm in shown) _view.Add(vm);

        EmptyText.Text = Fmt.NoMatch("services", _filter, _all.Count, null, _show != 0 ? "choose All" : null);
        EmptyText.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- actions

    private ServiceVm? Vm(object sender) =>
        (sender as FrameworkElement)?.Tag is string name ? _all.FirstOrDefault(s => s.Name == name) : null;

    /// <summary>The demo rows carry the names of real services: acting on one would act on this PC.</summary>
    private async Task<bool> RefusedInDemo()
    {
        if (!Services.DemoData.Active) return false;
        await Services.Dialogs.InfoAsync("Demo mode", "These services are sample data, so nothing was changed.", XamlRoot);
        return true;
    }

    private async void StartStop_Click(object sender, RoutedEventArgs e)
    {
        if (Vm(sender) is not { } vm || vm.Busy || await RefusedInDemo()) return;
        bool starting = !vm.IsRunning;

        // The row's button is off while the service starts or stops, and a control that is
        // switched off loses the keyboard focus. Give it back at the end, unless the user has
        // moved on from where Windows put it.
        var button = sender as Button;
        var state = button?.FocusState ?? FocusState.Unfocused;
        vm.SetBusy(true);
        object? parked = Focused();
        try
        {
            if (!starting && !await ConfirmStop(vm, restart: false))
                return;

            await Run(vm, () => starting ? CoreServices.Start(vm.Name) : CoreServices.Stop(vm.Name), starting ? "start" : "stop");
        }
        finally
        {
            vm.SetBusy(false);
            // The Tag: scrolled away meanwhile, the button may be another service's by now.
            if (state != FocusState.Unfocused && button?.Tag as string == vm.Name && ReferenceEquals(Focused(), parked))
                button.Focus(state);
        }
    }

    private object? Focused() =>
        XamlRoot is { } root ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) : null;

    private async void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (Vm(sender) is not { } vm || vm.Busy || await RefusedInDemo()) return;
        if (!await ConfirmStop(vm, restart: true)) return;
        await Run(vm, () => CoreServices.Restart(vm.Name), "restart");
    }

    private async void ModeAuto_Click(object s, RoutedEventArgs e) => await SetMode(s, ServiceStartMode2.Automatic);
    private async void ModeDelayed_Click(object s, RoutedEventArgs e) => await SetMode(s, ServiceStartMode2.AutomaticDelayed);
    private async void ModeManual_Click(object s, RoutedEventArgs e) => await SetMode(s, ServiceStartMode2.Manual);
    private async void ModeDisabled_Click(object s, RoutedEventArgs e) => await SetMode(s, ServiceStartMode2.Disabled);

    private async Task SetMode(object sender, ServiceStartMode2 mode)
    {
        if (Vm(sender) is not { } vm || vm.Busy || await RefusedInDemo()) return;
        if (mode == ServiceStartMode2.Disabled && vm.IsCritical &&
            !await Confirm(vm, $"Disable {vm.DisplayName}?", "This is a core Windows service. Disabling it may break boot or sign-in."))
            return;

        await Run(vm, () => CoreServices.SetStartMode(vm.Name, mode), "change start type");
    }

    /// <summary>The short service name (wuauserv, not "Windows Update"), the one sc.exe,
    /// PowerShell and support articles ask for.</summary>
    private void CopyName_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string name) Services.Clip.SetText(name);
    }

    private void OpenMsc_Click(object sender, RoutedEventArgs e)
    {
        try { Services.SystemTools.OpenConsole("services.msc"); }
        catch (Exception ex) { App.Log("services.msc", ex); }
    }

    private async Task Run(ServiceVm vm, Func<PowerX.Core.Processes.ActionResult> op, string verb)
    {
        vm.SetBusy(true);
        PowerX.Core.Processes.ActionResult result;
        try
        {
            result = await Task.Run(op);
            // Re-read every row, not only this one: stopping a service stops the services that
            // depend on it too, and those rows went on saying Running.
            var fresh = (await Task.Run(() => CoreServices.Enumerate()))
                .ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var row in _all)
                if (fresh.TryGetValue(row.Name, out var entry)) row.Refresh(entry);
        }
        catch (Exception ex)
        {
            App.Log("Services.Run", ex);
            result = PowerX.Core.Processes.ActionResult.Fail(ex.Message);
        }
        finally { vm.SetBusy(false); }
        Summary.Text = $"{_all.Count} service{Fmt.S(_all.Count)} · {_all.Count(s => s.IsRunning)} running";

        if (!result.Success)
            await Services.Dialogs.InfoAsync($"Could not {verb} the service", result.Message ?? "Unknown error.", XamlRoot);
    }

    /// <summary>Ask before stopping a core service, or one that takes others down with it.</summary>
    private async Task<bool> ConfirmStop(ServiceVm vm, bool restart)
    {
        vm.SetBusy(true);   // reading the dependents takes a moment: no second click meanwhile
        try
        {
            var names = await Task.Run(() => CoreServices.RunningDependents(vm.Name));
            var shown = names.Select(n => _all.FirstOrDefault(s => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? n).ToList();
            return CoreServices.StopWarning(vm.IsCritical, shown, restart) is not { } warning
                || await Confirm(vm, $"{(restart ? "Restart" : "Stop")} {vm.DisplayName}?", warning);
        }
        finally { vm.SetBusy(false); }
    }

    /// <summary>Ask first, with the row switched off while the question is open so a double
    /// click cannot ask twice or act behind it.</summary>
    private async Task<bool> Confirm(ServiceVm vm, string title, string body)
    {
        vm.SetBusy(true);
        try { return await Services.Dialogs.ConfirmAsync(title, body, "Continue", destructive: true, XamlRoot); }
        finally { vm.SetBusy(false); }
    }
}
