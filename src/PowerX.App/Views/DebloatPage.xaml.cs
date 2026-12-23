using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Debloat;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class DebloatPage : Page
{
    // Made on first use: demo mode never asks Windows for packages.
    private AppInventory? _inventoryField;
    private AppInventory _inventory => _inventoryField ??= new();
    private List<AppVm> _apps = [];
    private string _filter = "";
    private string _category = "All categories";
    private bool _loaded;

    /// <summary>
    /// A removal (or its confirmation) is under way. Everything that could start another one, or
    /// change the list under it, is off until it ends: during a batch the checkboxes, each row's
    /// Remove and Refresh used to stay live, so a second removal could run beside the first or
    /// Refresh could rebuild the list the batch was still working through.
    /// </summary>
    private bool _busy;

    /// <summary>The live controls of each row, to switch them off while busy.</summary>
    private readonly List<(AppVm Vm, CheckBox Check, Button Remove)> _rowControls = [];

    /// <param name="scanning">Only reading the list again: the search box keeps working (and the
    /// focus, when F5 was pressed in it).</param>
    private void SetBusy(bool busy, bool scanning = false)
    {
        _busy = busy;
        RefreshButton.IsEnabled = !busy;
        Filter.IsEnabled = CategoryBox.IsEnabled = !busy || scanning;
        foreach (var (vm, check, remove) in _rowControls)
            check.IsEnabled = remove.IsEnabled = !busy && vm.CanRemove;
        if (busy) RemoveSelected.IsEnabled = false;
        else UpdateSelection();
    }

    public DebloatPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        // The apps on screen stay until the new list is in, and what was ticked stays ticked.
        Summary.Text = "Scanning installed apps…";
        SetBusy(true, scanning: true);

        List<PowerX.Core.Debloat.InstalledApp> installed;
        try
        {
            installed = DemoData.Active ? DemoData.Apps().ToList()
                : (await Task.Run(() => _inventory.Enumerate())).ToList();
        }
        catch (Exception ex)
        {
            App.Log("Debloat.Enumerate", ex);
            Summary.Text = "Could not read installed apps: " + ex.Message;
            SetBusy(false);
            return;
        }
        var ticked = _apps.Where(a => a.Selected).Select(a => a.App.PackageFamilyName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _apps = installed.Select(a => new AppVm { App = a }).ToList();
        foreach (var vm in _apps) vm.Selected = vm.CanRemove && ticked.Contains(vm.App.PackageFamilyName);
        foreach (var vm in _apps) vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppVm.Selected)) UpdateSelection(); };

        UpdateSummary();

        var cats = new List<string> { "All categories" };
        cats.AddRange(_apps.Select(a => a.Category).Distinct().OrderBy(c => c == AppVm.KeptCategory).ThenBy(c => c));
        _loaded = false;
        CategoryBox.ItemsSource = cats;
        // Keep the category picked before a Refresh. Category_Changed ignores this selection
        // (the page is not loaded yet), so _category must be set here: before, the box went
        // back to "All categories" while the list stayed filtered to the old category.
        int keep = cats.IndexOf(_category);
        if (keep < 0) { keep = 0; _category = "All categories"; }
        CategoryBox.SelectedIndex = keep;

        _loaded = true;
        Render();
        SetBusy(false);   // also brings the "n apps selected" line in step with the new list
    }

    /// <summary>The counts line. Also after a removal: it used to keep the numbers from the
    /// scan, so it went on counting apps that were already gone until Refresh.</summary>
    private void UpdateSummary()
    {
        int removable = _apps.Count(a => a.CanRemove);
        Summary.Text = $"{removable} app{Fmt.S(removable)} can be removed · {_apps.Count - removable} belong{(_apps.Count - removable == 1 ? "s" : "")} to Windows and stay{(_apps.Count - removable == 1 ? "s" : "")}";
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        _filter = Filter.Text.Trim();
        if (_loaded) Render();
    }

    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || CategoryBox.SelectedItem is not string c) return;
        _category = c;
        Render();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await LoadAsync();
    }

    private void Render()
    {
        IEnumerable<AppVm> shown = _apps;
        if (_category != "All categories") shown = shown.Where(a => a.Category == _category);
        if (_filter.Length > 0)
            shown = shown.Where(a =>
                a.DisplayName.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                a.App.PackageFamilyName.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        Sections.Children.Clear();
        _rowControls.Clear();
        foreach (var group in shown.GroupBy(a => a.Category)
                     .OrderBy(g => g.Key == AppVm.KeptCategory).ThenBy(g => g.Key))
        {
            Sections.Children.Add(new TextBlock
            {
                Text = group.Key,
                Style = (Style)AppResources.Get("SectionHeaderStyle"),
                Margin = new Thickness(2, 12, 0, 2),
            });
            foreach (var vm in group.OrderByDescending(a => a.App.Class == RemovalClass.RecommendedRemovable).ThenBy(a => a.DisplayName))
                Sections.Children.Add(BuildRow(vm));
        }

        if (Sections.Children.Count == 0)
            Sections.Children.Add(new TextBlock { Text = Fmt.NoMatch("apps", _filter, _apps.Count, "No installed apps were found.", _category != "All categories" ? "choose All categories" : null), TextWrapping = TextWrapping.Wrap, Style = (Style)AppResources.Get("MutedStyle"), Margin = new Thickness(2, 8, 0, 0) });
    }

    private Border BuildRow(AppVm vm)
    {
        var check = new CheckBox { IsChecked = vm.Selected, IsEnabled = vm.CanRemove && !_busy, VerticalAlignment = VerticalAlignment.Center, MinWidth = 32 };
        check.Checked += (_, _) => vm.Selected = true;
        check.Unchecked += (_, _) => vm.Selected = false;
        // Row controls name their app: a screen reader otherwise hears 80 unnamed check boxes
        // and 80 buttons all called "Remove".
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, $"Select {vm.DisplayName}");

        // A WrapPanel, not a horizontal StackPanel: a StackPanel measures at infinite width, so a
        // long name next to both chips ran past the card edge and was clipped. Here the chips move
        // to a second line when they do not fit beside the name, and a name wider than the card
        // wraps instead of being cut off.
        var title = new Controls.WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 4 };
        title.Children.Add(new TextBlock
        {
            Text = vm.DisplayName, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 4, 0),
        });
        if (vm.CanRemove)
        {
            title.Children.Add(Design.Chip(vm.ClassLabel, vm.App.Class switch
            {
                RemovalClass.RecommendedRemovable => ChipTone.Good,
                RemovalClass.Advanced => ChipTone.Caution,
                _ => ChipTone.Neutral,
            }));
            title.Children.Add(new TextBlock
            {
                Text = vm.RestoreLabel, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
            });
        }

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(title);
        text.Children.Add(new TextBlock { Text = vm.Description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush") });
        text.Children.Add(new TextBlock { Text = $"{vm.Publisher} · {vm.App.PackageFamilyName}", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush") });

        // Nothing to tick or press on a package Windows keeps: a check box and a button that are
        // always off only raise the question why. The heading over the group says it.
        if (!vm.CanRemove)
            return new Border { Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 3, 0, 3), Child = text };

        var remove = new Button { Content = "Remove", VerticalAlignment = VerticalAlignment.Center, IsEnabled = vm.CanRemove && !_busy };
        remove.Click += async (_, _) => await RemoveOne(vm);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, $"Remove {vm.DisplayName}");
        ToolTipService.SetToolTip(remove, $"Remove {vm.DisplayName}");
        _rowControls.Add((vm, check, remove));

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(check, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(remove, 2);
        grid.Children.Add(check);
        grid.Children.Add(text);
        grid.Children.Add(remove);

        return new Border { Style = (Style)AppResources.Get("CardStyle"), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 3, 0, 3), Child = grid };
    }

    /// <summary>The demo rows carry real package names: removing one would remove it from this PC.</summary>
    private async Task<bool> RefusedInDemo()
    {
        if (!DemoData.Active) return false;
        await Services.Dialogs.InfoAsync("Demo mode", "These apps are sample data, so nothing was removed.", XamlRoot);
        return true;
    }

    private async Task RemoveOne(AppVm vm)
    {
        if (_busy || await RefusedInDemo()) return;
        // Off before the question is asked, so a double click cannot ask twice.
        SetBusy(true);
        try
        {
            if (!await Confirm([vm])) return;
            vm.Removing = true;
            SelectionText.Text = $"Removing {vm.DisplayName}…";
            PowerX.Core.Processes.ActionResult result;
            try { result = await _inventory.RemoveAsync(vm.App.PackageFullName, vm.App.PackageFamilyName); }
            finally { vm.Removing = false; }

            if (result.Success)
            {
                _apps.Remove(vm);
                UpdateSummary();
                Render();
            }
            else
            {
                await Error(vm.DisplayName, result.Message);
            }
        }
        catch (Exception ex)
        {
            App.Log("Debloat.Remove", ex);
            await Error(vm.DisplayName, ex.Message);
        }
        finally { SetBusy(false); }
    }

    private async void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var picked = _apps.Where(a => a.Selected && a.CanRemove).ToList();
        if (picked.Count == 0 || await RefusedInDemo()) return;

        SetBusy(true);
        int ok = 0, failed = 0;
        var errors = new List<string>();
        try
        {
            if (!await Confirm(picked)) return;
            foreach (var vm in picked)
            {
                vm.Removing = true;
                SelectionText.Text = $"Removing {vm.DisplayName} ({ok + failed + 1} of {picked.Count})…";
                try
                {
                    var r = await _inventory.RemoveAsync(vm.App.PackageFullName, vm.App.PackageFamilyName);
                    if (r.Success) { _apps.Remove(vm); ok++; }
                    else { failed++; errors.Add($"{vm.DisplayName}: {r.Message}"); }
                }
                catch (Exception ex)
                {
                    App.Log("Debloat.RemoveSelected", ex);
                    failed++; errors.Add($"{vm.DisplayName}: {ex.Message}");
                }
                finally { vm.Removing = false; }
            }
            UpdateSummary();
            Render();
        }
        finally { SetBusy(false); }

        if (ok + failed > 0)
            await Services.Dialogs.InfoAsync(failed == 0 ? "Removal complete" : ok == 0 ? "Nothing was removed" : "Some apps were not removed",
                $"{ok} removed" + (failed > 0 ? $", {failed} failed:\n\n{string.Join('\n', errors)}" : "."), XamlRoot);
    }

    private void UpdateSelection()
    {
        int n = _apps.Count(a => a.Selected && a.CanRemove);
        SelectionText.Text = n == 0 ? "Nothing selected" : $"{n} app{(n == 1 ? "" : "s")} selected";
        RemoveSelected.IsEnabled = n > 0 && !_busy;
    }

    private async Task<bool> Confirm(IReadOnlyList<AppVm> apps)
    {
        // RemoveAsync removes the package for every account on the PC and deprovisions it, so the
        // question has to say that, not "for your user account".
        string body = apps.Count == 1
            ? $"Remove {apps[0].DisplayName} for every user account on this PC?\n\n"
              + $"Windows also stops installing it for new accounts. {apps[0].RestoreLabel}."
            : $"Remove these {apps.Count} apps for every user account on this PC? "
              + "Windows also stops installing them for new accounts.\n\n"
              + string.Join('\n', apps.Select(a => $"• {a.DisplayName}"));
        return await Services.Dialogs.ConfirmAsync(apps.Count == 1 ? "Remove app" : "Remove apps",
            body, "Remove", destructive: true, XamlRoot);
    }

    private Task Error(string name, string? message) =>
        Services.Dialogs.InfoAsync($"Could not remove {name}", message ?? "Unknown error.", XamlRoot);
}
