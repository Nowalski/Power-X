using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerX.Core.Diagnostics;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed record FirewallVm(string Name, string Detail, string Tag, Brush TagBrush, Visibility FlagVisible);

public sealed partial class FirewallPage : Page
{
    private IReadOnlyList<FirewallRule> _all = [];
    private string _filter = "";
    private int _dir;
    private bool _reviewOnly;
    private bool _loaded;

    public FirewallPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        _ = LoadAsync();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) { _filter = Filter.Text.Trim(); if (_loaded) Render(); }
    private void Filter_Toggled(object sender, SelectionChangedEventArgs e) { _dir = (sender as ComboBox)?.SelectedIndex ?? 0; if (_loaded) Render(); }
    private void Toggle_Click(object sender, RoutedEventArgs e) { _reviewOnly = ReviewOnly.IsChecked == true; if (_loaded) Render(); }

    private void OpenFw_Click(object sender, RoutedEventArgs e)
    {
        try { SystemTools.OpenConsole("wf.msc"); }
        catch (Exception ex) { App.Log("Firewall.Open", ex); }
    }

    // Exceptions (a file held open by Excel, a folder that cannot be written) are reported
    // in a dialog by CsvExport, not swallowed here.
    private async void Export_Click(object sender, RoutedEventArgs e) =>
        await Services.CsvExport.SaveAsync("Firewall", "powerx-firewall-rules.csv", "Save the firewall rules",
            ["Name", "Direction", "Action", "Enabled", "Program", "Protocol", "LocalPorts", "RemotePorts", "Profiles", "WorthReviewing"],
            () => _all.Select(r => (IReadOnlyList<string>)[
                r.Name, r.Direction.ToString(), r.Action.ToString(), r.Enabled ? "yes" : "no",
                r.Program, r.Protocol, r.LocalPorts, r.RemotePorts,
                string.Join('/', new[] { r.Domain ? "domain" : null, r.Private ? "private" : null, r.Public ? "public" : null }.Where(x => x != null)),
                r.WorthReviewing ? "yes" : "no",
            ]));

    private async Task LoadAsync()
    {
        Summary.Text = "Reading firewall rules…";
        FirewallProfileState state;
        try
        {
            if (Services.DemoData.Active)
            {
                (_all, state) = (Services.DemoData.FirewallRules(), new FirewallProfileState(true, true, true));
            }
            else
            {
                (_all, state) = await Task.Run(() => (FirewallRules.Rules(), FirewallRules.ProfileState()));
            }
        }
        catch (Exception ex)
        {
            App.Log("Firewall.Load", ex);
            Summary.Text = "Could not read the firewall: " + ex.Message;
            return;
        }

        _loaded = true;
        Design.Show(OffBar, state.AnyOff || !state.Known);
        if (!state.Known)
        {
            OffBar.Title = "Could not read whether the firewall is on";
            OffBar.Message = "Windows did not answer. Check it in Windows Security.";
        }
        else if (state.AnyOff)
        {
            var off = new List<string>();
            if (!state.DomainOn) off.Add("Domain");
            if (!state.PrivateOn) off.Add("Private");
            if (!state.PublicOn) off.Add("Public");
            OffBar.Title = "Firewall is off for the " + string.Join(", ", off) + " profile" + (off.Count > 1 ? "s" : "");
            OffBar.Message = "Turn it back on in Windows Security unless you have a deliberate reason. PowerX does not change firewall settings.";
        }

        Render();
    }

    private void Render()
    {
        int review = _all.Count(r => r.WorthReviewing);
        Summary.Text = $"{_all.Count} rule{Fmt.S(_all.Count)}, {_all.Count(r => r.Enabled)} enabled."
                     + (review > 0 ? $"  {review} broad inbound-allow rule{Fmt.S(review)} worth a look." : "")
                     + "  Read-only; PowerX does not change firewall rules.";

        var caution = (Brush)AppResources.Get("SystemFillColorCautionBrush");
        var ok = (Brush)AppResources.Get("TextFillColorSecondaryBrush");
        var crit = (Brush)AppResources.Get("SystemFillColorCriticalBrush");

        IEnumerable<FirewallRule> shown = _all;
        if (_dir == 1) shown = shown.Where(r => r.Direction == FwDirection.In);
        if (_dir == 2) shown = shown.Where(r => r.Direction == FwDirection.Out);
        if (_reviewOnly) shown = shown.Where(r => r.WorthReviewing);
        if (_filter.Length > 0)
            shown = shown.Where(r =>
                r.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                r.Program.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                // A program-less rule's row reads "service: <name>"; that name must be findable.
                r.Service.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                r.Grouping.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        // No cap: the list is a virtualizing ListView, and a stock Windows 11 install already has
        // several hundred rules. The 600 it used to stop at hid the rest from "All" without a word.
        var rows = shown.Select(r =>
        {
            var profiles = new List<string>();
            if (r.Domain) profiles.Add("domain");
            if (r.Private) profiles.Add("private");
            if (r.Public) profiles.Add("public");

            string prog = string.IsNullOrWhiteSpace(r.Program)
                ? (string.IsNullOrWhiteSpace(r.Service) ? "any program" : "service: " + r.Service)
                : System.IO.Path.GetFileName(r.Program);
            string ports = r.Direction == FwDirection.In
                ? (string.IsNullOrWhiteSpace(r.LocalPorts) ? "" : $"local {r.LocalPorts}")
                : (string.IsNullOrWhiteSpace(r.RemotePorts) ? "" : $"remote {r.RemotePorts}");

            string detail = string.Join("  ", new[] { prog, r.Protocol, ports, string.Join("/", profiles), r.Enabled ? null : "disabled" }
                .Where(x => !string.IsNullOrEmpty(x)));

            string tag = $"{(r.Direction == FwDirection.In ? "IN" : "OUT")} {(r.Action == FwAction.Allow ? "allow" : "block")}";
            var tagBrush = r.Action == FwAction.Allow
                ? (r.Direction == FwDirection.In ? caution : ok)
                : ok;

            return new FirewallVm(r.Name, detail, tag, tagBrush, r.WorthReviewing ? Visibility.Visible : Visibility.Collapsed);
        }).ToList();
        List.ItemsSource = rows;

        EmptyText.Text = Fmt.NoMatch("rules", _filter, _all.Count, "No firewall rules were found.",
            _dir != 0 ? "choose All" : null, _reviewOnly ? "turn off Worth a look" : null);
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
