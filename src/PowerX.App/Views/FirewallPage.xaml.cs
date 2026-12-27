using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.Core.Diagnostics;
using PowerX.App.Services;

namespace PowerX.App.Views;

/// <summary>One rule's row. <paramref name="Effect"/> says in words what the rule does; whether it
/// deserves attention is the label's job, so an ordinary inbound rule is not coloured as a warning.</summary>
public sealed record FirewallVm(string Name, string FullName, string Detail, string Effect, bool WorthReviewing, bool Enabled)
{
    // A new element on every read: list rows are recycled, and one element cannot sit in two of them.
    public UIElement? FlagChip => WorthReviewing ? Design.Chip("Worth a look", ChipTone.Caution) : null;
    public UIElement? OffChip => Enabled ? null : Design.Chip("Off");
}

public sealed partial class FirewallPage : Page
{
    private IReadOnlyList<FirewallRule> _all = [];
    private readonly ObservableCollection<FirewallVm> _rows = [];
    private string _filter = "";
    private int _dir;
    private bool _reviewOnly;
    private bool _loaded;
    /// <summary>Why the rules are missing or incomplete.</summary>
    private string? _problem;
    private bool _unavailable;

    public FirewallPage()
    {
        InitializeComponent();
        PageLayout.CapListPage(this);
        List.ItemsSource = _rows;
        _ = LoadAsync();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) { _filter = Filter.Text.Trim(); if (_loaded) Render(fromTop: true); }
    private void Filter_Toggled(object sender, SelectionChangedEventArgs e) { _dir = (sender as ComboBox)?.SelectedIndex ?? 0; if (_loaded) Render(fromTop: true); }
    private void Toggle_Click(object sender, RoutedEventArgs e) { _reviewOnly = ReviewOnly.IsChecked == true; if (_loaded) Render(fromTop: true); }

    private void OpenFw_Click(object sender, RoutedEventArgs e)
    {
        if (DemoData.RefuseChanges()) return;
        try { SystemTools.OpenConsole("wf.msc"); }
        catch (Exception ex) { App.Log("Firewall.Open", ex); _ = Dialogs.InfoAsync("Could not open Windows' firewall console", ex.Message, XamlRoot); }
    }

    // Exceptions (a file held open by Excel, a folder that cannot be written) are reported
    // in a dialog by CsvExport, not swallowed here.
    private async void Export_Click(object sender, RoutedEventArgs e) =>
        await Services.CsvExport.SaveAsync("Firewall", "powerx-firewall-rules.csv", "Save the firewall rules",
            ["Name", "Direction", "Action", "Enabled", "Program", "Protocol", "LocalPorts", "RemotePorts", "Profiles", "WorthReviewing", "DisplayName", "Group"],
            () => _all.Select(r => (IReadOnlyList<string>)[
                r.Name, r.Direction.ToString(), r.Action.ToString(), r.Enabled ? "yes" : "no",
                r.Program, r.Protocol, r.LocalPorts, r.RemotePorts,
                string.Join('/', new[] { r.Domain ? "domain" : null, r.Private ? "private" : null, r.Public ? "public" : null }.Where(x => x != null)),
                r.WorthReviewing ? "yes" : "no", r.DisplayName, r.DisplayGroup,
            ]));

    /// <summary>The page is cached, so without this it kept the rules it read on the first visit
    /// for the whole run, whatever was changed in Windows since.</summary>
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        RefreshButton.IsEnabled = false;
        try { await ReadAsync(); }
        finally { RefreshButton.IsEnabled = true; }
    }

    private async Task ReadAsync()
    {
        Summary.Text = "Reading firewall rules…";
        FirewallProfileState state;
        try
        {
            if (Services.DemoData.Active)
            {
                (_all, state, _problem, _unavailable) = (Services.DemoData.FirewallRules(), new FirewallProfileState(true, true, true), null, false);
            }
            else
            {
                var (read, profiles) = await Task.Run(() => (FirewallRules.ReadRules(), FirewallRules.ProfileState()));
                (_all, state, _problem, _unavailable) = (read.Value ?? [], profiles, read.Detail, !read.HasValue);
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

    /// <param name="fromTop">A new search or filter starts at the top. The rows are changed in place,
    /// so the list would otherwise stay scrolled to where it was, past the first matches.</param>
    private void Render(bool fromTop = false)
    {
        int review = _all.Count(r => r.WorthReviewing);
        Summary.Text = _unavailable
            ? "Could not read the firewall rules. Try Refresh. (" + _problem + ")"
            : $"{_all.Count} rule{Fmt.S(_all.Count)}, {_all.Count(r => r.Enabled)} enabled."
              + (review > 0 ? $" {review} broad inbound rule{Fmt.S(review)} worth a look." : "")
              + " Read-only."
              + (_problem is null ? "" : " " + _problem);

        IEnumerable<FirewallRule> shown = _all;
        if (_dir == 1) shown = shown.Where(r => r.Direction == FwDirection.In);
        if (_dir == 2) shown = shown.Where(r => r.Direction == FwDirection.Out);
        if (_reviewOnly) shown = shown.Where(r => r.WorthReviewing);
        int port = int.TryParse(_filter, out var p) && p is > 0 and <= 65535 ? p : 0;
        if (_filter.Length > 0)
            shown = shown.Where(r =>
                (port > 0 && r.NamesPort(port)) ||
                r.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                r.DisplayName.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                r.Program.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                // A program-less rule's row reads "service: <name>"; that name must be findable.
                r.Service.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                r.Grouping.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                r.DisplayGroup.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        // No cap: the list is a virtualizing ListView, and a stock Windows 11 install already has
        // several hundred rules. The 600 it used to stop at hid the rest from "All" without a word.
        var rows = shown.Select(r =>
        {
            var profiles = new List<string>();
            if (r.Domain) profiles.Add("domain");
            if (r.Private) profiles.Add("private");
            if (r.Public) profiles.Add("public");

            string prog = string.IsNullOrWhiteSpace(r.Program)
                ? (string.IsNullOrWhiteSpace(r.Service) || r.Service == "*" ? "Any program" : "Service: " + r.Service)
                : System.IO.Path.GetFileName(r.Program);
            // The port on this PC for an inbound rule, the port on the other side for an outbound one.
            string port = r.Direction == FwDirection.In ? r.LocalPorts : r.RemotePorts;
            string ports = string.IsNullOrWhiteSpace(port) || port == "*" ? "" : $"port {port}";
            string networks = profiles.Count switch
            {
                0 => "",
                3 => "all networks",
                _ => string.Join(" and ", profiles) + $" network{Fmt.S(profiles.Count)}",
            };
            string protocol = r.Protocol == "any" ? "any protocol" : r.Protocol;

            string detail = string.Join("  ·  ", new[] { prog, protocol, ports, networks }.Where(x => !string.IsNullOrEmpty(x)));
            string effect = (r.Action == FwAction.Allow ? "Allows " : "Blocks ") + (r.Direction == FwDirection.In ? "inbound" : "outbound");

            string tip = r.DisplayName;
            if (r.DisplayName != r.Name) tip += "\n" + r.Name;
            if (!string.IsNullOrWhiteSpace(r.DisplayGroup)) tip += "\nGroup: " + ShownName(r.DisplayGroup);
            return new FirewallVm(ShownName(r.DisplayName), tip, detail, effect, r.WorthReviewing, r.Enabled);
        }).ToList();
        ListSync.Sync(_rows, rows);
        if (fromTop && _rows.Count > 0) List.ScrollIntoView(_rows[0], ScrollIntoViewAlignment.Leading);

        EmptyText.Text = _unavailable ? "No rules to show." : Fmt.NoMatch("rules", _filter, _all.Count, "No firewall rules were found.",
            _dir != 0 ? "choose All directions" : null, _reviewOnly ? "turn off Worth a look" : null);
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Rules that Store apps add can carry a resource reference instead of a name:
    /// "@{Microsoft.Todos_2.1.0.0_x64__8wekyb3d8bbwe?ms-resource://…}". Show the package's own
    /// name out of it; the full text stays in the tooltip and the export.</summary>
    private static string ShownName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "(rule without a name)";
        if (!name.StartsWith("@{", StringComparison.Ordinal)) return name;
        int end = name.IndexOfAny(['_', '?', '}']);
        return end > 2 ? name[2..end] : name;
    }
}
