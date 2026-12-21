using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using PowerX.App.Services;

namespace PowerX.App.Views;

public sealed partial class SecurityPage : Page
{
    private CancellationTokenSource? _hashCts;
    private bool _onPage;

    public SecurityPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, 1000);
        _onPage = true;
        _ = LoadAsync();
        _ = LoadAutostartAsync();
    }

    /// <summary>The autostart findings Health check reports (the same ones: Low is left to
    /// <c>powerx autoruns</c>); its button leads here, so they have to be on this page.</summary>
    private async Task LoadAutostartAsync()
    {
        if (Services.DemoData.Active) return;
        List<AutostartHijack> found;
        try
        {
            found = await Task.Run(() => AutostartHijacks.Read().Findings
                .Where(f => f.Severity != RecommendationImpact.Low).ToList());
        }
        catch (Exception ex)
        {
            App.Log("Security.Autostart", ex);
            return;
        }
        if (!_onPage || found.Count == 0) return;

        AutostartList.Children.Clear();
        foreach (var f in found)
        {
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(new TextBlock
            {
                Text = f.Title, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)AppResources.Get(f.Severity == RecommendationImpact.High
                    ? "SystemFillColorCriticalBrush" : "SystemFillColorCautionBrush"),
            });
            row.Children.Add(new TextBlock { Text = f.Explanation, Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(new TextBlock
            {
                Text = $"{f.Location}\n{f.ValueName} = {f.Value}",
                Style = (Style)AppResources.Get("MonoStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            });
            AutostartList.Children.Add(new Border
            {
                Style = (Style)AppResources.Get("CardStyle"),
                Padding = new Thickness(12, 8, 12, 8),
                Child = row,
            });
        }
        AutostartCard.Visibility = Visibility.Visible;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _onPage = true;
        Services.DefenderScanSession.Changed += Scan_Changed;
        Services.DefenderScanSession.Finished += Scan_Finished;
        RenderScan();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _onPage = false;
        // A running scan carries on without the page (see DefenderScanSession); only Stop ends it.
        Services.DefenderScanSession.Changed -= Scan_Changed;
        Services.DefenderScanSession.Finished -= Scan_Finished;
        _hashCts?.Cancel();
    }

    private async Task LoadAsync()
    {
        DefenderStatus status;
        IReadOnlyList<DefenderThreat> threats;
        try
        {
            (status, threats) = Services.DemoData.Active
                ? (Services.DemoData.DefenderStatus(), Services.DemoData.DefenderThreats())
                : await Task.Run(() => (Defender.Status(), Defender.ThreatHistory(60)));
        }
        catch (Exception ex)
        {
            App.Log("Defender.Load", ex);
            if (_onPage) Summary.Text = "Could not read Defender status: " + ex.Message;
            return;
        }
        if (!_onPage) return;

        Summary.Text = status.Detail
            ?? (status.Unprotected ? "No active real-time antivirus." : "Defender's own status and history. PowerX is not an antivirus.");
        UnprotectedBar.IsOpen = status.Unprotected;

        ModeText.Text = status.ModeText;
        Chips.Children.Clear();
        // When Defender could not be asked, these are defaults, not readings: no red "off" for them.
        if (status.Mode != DefenderMode.NotAvailable)
        {
            AddChip("Real-time", status.RealTimeProtection);
            AddChip("Cloud", status.CloudProtection);
            AddChip("Behavior monitor", status.BehaviorMonitor);
            AddChip("Tamper protection", status.TamperProtection);
            AddChip("Network protection", status.NetworkProtection);
            AddChip($"PUA: {status.PuaProtection}", status.PuaProtection == "on", neutral: status.PuaProtection is "audit");
        }

        DefsText.Text = string.IsNullOrEmpty(status.SignatureVersion)
            ? "Definition version unknown."
            : $"Definitions {status.SignatureVersion}, {status.SignatureAgeDays} day{Fmt.S(status.SignatureAgeDays)} old"
              + (status.SignatureUpdated is { } su ? $" (updated {su.LocalDateTime:g})" : "")
              + (status.ExclusionCount > 0 ? $".   {status.ExclusionCount} exclusion{Fmt.S(status.ExclusionCount)} configured." : ".");

        ScansText.Text = (status.LastQuickScan is { } q ? $"Last quick scan {q.LocalDateTime:g}." : "No quick scan recorded.")
                       + (status.LastFullScan is { } f ? $"   Last full scan {f.LocalDateTime:g}." : "");

        RenderThreats(threats);
    }

    private void AddChip(string label, bool on, bool neutral = false)
    {
        var fg = neutral
            ? (Brush)AppResources.Get("SystemFillColorCautionBrush")
            : on ? (Brush)AppResources.Get("SystemFillColorSuccessBrush")
                 : (Brush)AppResources.Get("SystemFillColorCriticalBrush");
        Chips.Children.Add(new Border
        {
            Background = (Brush)AppResources.Get("LayerFillColorDefaultBrush"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 3, 9, 4),
            Child = new TextBlock { Text = (on || neutral ? "" : "off ") + label, FontSize = 11, Foreground = fg },
        });
    }

    private void RenderThreats(IReadOnlyList<DefenderThreat> threats)
    {
        ThreatList.Children.Clear();
        if (threats.Count == 0)
        {
            ThreatList.Children.Add(new TextBlock
            {
                Text = "Nothing recorded. Defender has not reported any detections on this machine.",
                Style = (Style)AppResources.Get("MutedStyle"),
            });
            return;
        }

        foreach (var t in threats)
        {
            var row = new StackPanel { Spacing = 2 };
            // ShrinkRow: a long threat name trims and the severity and state chips stay on the card.
            var head = new Controls.ShrinkRow { Spacing = 8 };
            var name = new TextBlock
            {
                Text = t.Name, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            };
            Controls.ShrinkRow.SetShrinkOrder(name, 1);
            Controls.ShrinkRow.SetShrinkMin(name, 80);
            ToolTipService.SetToolTip(name, t.Name);
            head.Children.Add(name);
            head.Children.Add(Chip(t.Severity, t.Severity is "Severe" or "High"
                ? (Brush)AppResources.Get("SystemFillColorCriticalBrush")
                : t.Severity == "Moderate" ? (Brush)AppResources.Get("SystemFillColorCautionBrush")
                : (Brush)AppResources.Get("TextFillColorSecondaryBrush")));
            head.Children.Add(Chip(t.State.ToString().ToLowerInvariant(),
                t.State == DefenderThreatState.ActionFailed
                    ? (Brush)AppResources.Get("SystemFillColorCriticalBrush")
                    : (Brush)AppResources.Get("TextFillColorSecondaryBrush")));
            if (t.Active)
                head.Children.Add(Chip("still active", (Brush)AppResources.Get("SystemFillColorCriticalBrush")));
            row.Children.Add(head);

            row.Children.Add(new TextBlock
            {
                Text = t.When.LocalDateTime.ToString("ddd d MMM yyyy, HH:mm")
                     + (t.Resource is { } r ? $"   {r}" : ""),
                FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
            });

            ThreatList.Children.Add(new Border
            {
                Style = (Style)AppResources.Get("CardStyle"),
                Padding = new Thickness(12, 8, 12, 8),
                Child = row,
            });
        }
    }

    // ---------------------------------------------------------------- scan

    private void QuickScan_Click(object s, RoutedEventArgs e) => Services.DefenderScanSession.Start(full: false);
    private void FullScan_Click(object s, RoutedEventArgs e) => Services.DefenderScanSession.Start(full: true);
    private void StopScan_Click(object s, RoutedEventArgs e) => Services.DefenderScanSession.Stop();

    private void Scan_Changed(object? sender, EventArgs e) => RenderScan();

    private void Scan_Finished(object? sender, EventArgs e)
    {
        if (_onPage) _ = LoadAsync();   // refresh "last scan" and threat history
    }

    private void RenderScan()
    {
        bool running = Services.DefenderScanSession.Running;
        QuickScanButton.IsEnabled = FullScanButton.IsEnabled = !running;
        StopScanButton.IsEnabled = running;
        if (!running && !Services.DefenderScanSession.HasOutput) return;
        ScanOut.Visibility = Visibility.Visible;
        ScanOut.Text = Services.DefenderScanSession.Output;
        ScanOut.Select(ScanOut.Text.Length, 0);
    }

    // ---------------------------------------------------------------- hash check

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            nint hwnd = App.Window is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : 0;
            string? path = Services.NativeFileDialog.PickFile(hwnd, "Choose a file to check");
            if (!string.IsNullOrEmpty(path)) PathBox.Text = path;
        }
        catch (Exception ex)
        {
            App.Log("Security.Browse", ex);
            Show(InfoBarSeverity.Warning, "Could not open the file picker", "Type or paste the file path instead.");
        }
    }

    /// <summary>Enter in the box runs the check, as it would in a search field.</summary>
    private void PathBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || !CheckButton.IsEnabled) return;
        e.Handled = true;
        Check_Click(CheckButton, new RoutedEventArgs());
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        string input = PathBox.Text.Trim().Trim('"');
        if (input.Length == 0) return;

        _hashCts?.Cancel();
        var cts = new CancellationTokenSource();
        _hashCts = cts;
        CheckButton.IsEnabled = false;
        HashText.Visibility = Visibility.Collapsed;
        Design.Show(HashResultBar, false);

        try
        {
            string sha256;
            if (input.Length == 64 && input.All(Uri.IsHexDigit))
            {
                sha256 = input.ToLowerInvariant();
            }
            else if (File.Exists(input))
            {
                HashText.Text = "Hashing the file…";
                HashText.Visibility = Visibility.Visible;
                sha256 = await HashLookup.Sha256FileAsync(input, cts.Token);
                HashText.Text = "SHA-256  " + sha256;
            }
            else
            {
                Show(InfoBarSeverity.Warning, "Not found", "That is not a file on disk or a SHA-256 hash.");
                return;
            }

            var r = await HashLookup.CheckAsync(sha256, cts.Token);
            if (cts.IsCancellationRequested) return;

            if (r.Error is { } err && !r.Found)
                Show(InfoBarSeverity.Warning, "Lookup problem", $"{r.Summary} ({err})");
            else if (r.KnownMalicious)
                Show(InfoBarSeverity.Error, "Known malicious", r.Summary);
            else if (r.Found && r.Trust is >= 50)
                Show(InfoBarSeverity.Success, "Known good file", r.Summary);
            else if (r.Found)
                Show(InfoBarSeverity.Informational, "Known file", r.Summary);
            else
                Show(InfoBarSeverity.Informational, "Not catalogued", r.Summary);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("Security.HashCheck", ex);
            Show(InfoBarSeverity.Warning, "Could not check the file", ex.Message);
        }
        finally
        {
            CheckButton.IsEnabled = true;
            if (_hashCts == cts) _hashCts = null;
            cts.Dispose();
        }
    }

    private void Show(InfoBarSeverity severity, string title, string message)
    {
        HashResultBar.Severity = severity;
        HashResultBar.Title = title;
        HashResultBar.Message = message;
        Design.Show(HashResultBar, true);
    }

    // ---------------------------------------------------------------- helpers

    private static Border Chip(string text, Brush fg) => new()
    {
        Background = (Brush)AppResources.Get("LayerFillColorDefaultBrush"),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = fg },
    };
}
