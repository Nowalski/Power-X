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
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        // A result belongs to the exact input checked, including when the user picks
        // another file before the lookup returns.
        PathBox.TextChanged += (_, _) =>
        {
            _hashCts?.Cancel();
            HashText.Visibility = Visibility.Collapsed;
            Design.Show(HashResultBar, false);
        };
        _onPage = true;
        _ = LoadAsync();
        _ = LoadAutostartAsync();
    }

    /// <summary>The autostart findings Health check reports (the same ones: Low is left to
    /// <c>powerx autoruns</c>); its button leads here, so they have to be on this page.</summary>
    private async Task LoadAutostartAsync()
    {
        if (Services.DemoData.Active) return;
        AutostartHijackReport report;
        try
        {
            report = await Task.Run(() => AutostartHijacks.Read());
        }
        catch (Exception ex)
        {
            App.Log("Security.Autostart", ex);
            report = new AutostartHijackReport { Errors = [ex.Message] };
        }
        if (!_onPage) return;
        var found = report.Findings.Where(f => f.Severity != RecommendationImpact.Low).ToList();
        if (found.Count == 0 && report.Errors.Count == 0) return;

        AutostartList.Children.Clear();
        if (report.Errors.Count > 0)
            AutostartList.Children.Add(new TextBlock
            {
                Text = "Could not check all autostart settings.\n" + string.Join("\n", report.Errors),
                Style = (Style)AppResources.Get("MutedStyle"), TextWrapping = TextWrapping.Wrap,
            });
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
        IReadOnlyList<DefenderThreat>? threats;
        try
        {
            if (Services.DemoData.Active)
                (status, threats) = (Services.DemoData.DefenderStatus(), Services.DemoData.DefenderThreats());
            else
            {
                var (now, history) = await Task.Run(() => (Defender.Status(), Defender.ReadThreatHistory(60)));
                (status, threats) = (now, history.Value);
            }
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
        Design.Show(UnprotectedBar, status.Unprotected);

        // When Defender could not be asked, everything below is a default, not a reading: no red
        // "off", and no "No quick scan recorded" either.
        bool known = status.Mode != DefenderMode.NotAvailable;
        ModeText.Text = known || status.OtherAntivirus is not null ? status.ModeText : "Windows gave no information about Defender on this PC.";
        Chips.Visibility = DefsText.Visibility = ScansText.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        Chips.Children.Clear();
        if (known)
        {
            // Off is only a problem while Defender is the one protecting the PC. Beside another
            // antivirus it is how Windows sets it up.
            bool guarding = status.OtherAntivirus is null && status.Mode != DefenderMode.Passive;
            // The preferences come from a second query. Without them cloud protection reads as
            // off and PUA as unknown, and neither is something Windows said.
            bool preferences = status.PuaProtection != "unknown";
            AddChip("Real-time protection", status.RealTimeProtection, guarding ? ChipTone.Bad : ChipTone.Neutral);
            AddChip("Cloud protection", preferences ? status.CloudProtection : null, guarding ? ChipTone.Caution : ChipTone.Neutral);
            AddChip("Behavior monitor", status.BehaviorMonitor, guarding ? ChipTone.Caution : ChipTone.Neutral);
            AddChip("Tamper protection", status.TamperProtection, guarding ? ChipTone.Caution : ChipTone.Neutral);
            AddChip("Network inspection", status.NetworkProtection, guarding ? ChipTone.Caution : ChipTone.Neutral);
            if (status.PuaProtection == "audit")
                Chips.Children.Add(Design.Chip("Unwanted app blocking: audit only", ChipTone.Neutral));
            else
                AddChip("Unwanted app blocking", preferences ? status.PuaProtection == "on" : null, ChipTone.Neutral);
        }

        // Defender reports 65535 days when it never had definitions.
        string age = status.SignatureAgeDays switch
        {
            <= 0 => "",
            >= 65535 => ", never updated",
            var days => $", {days} day{Fmt.S(days)} old",
        };
        DefsText.Text = (string.IsNullOrEmpty(status.SignatureVersion)
                ? "Definition version unknown"
                : $"Definitions {status.SignatureVersion}{age}"
                  + (status.SignatureUpdated is { } su ? $" (updated {su.LocalDateTime:g})" : ""))
            + (status.ExclusionCount > 0 ? $"  ·  {status.ExclusionCount} exclusion{Fmt.S(status.ExclusionCount)} configured" : "");

        ScansText.Text = (status.LastQuickScan is { } q ? $"Last quick scan {q.LocalDateTime:g}" : "No quick scan recorded")
                       + (status.LastFullScan is { } f ? $"  ·  Last full scan {f.LocalDateTime:g}" : "");

        RenderThreats(threats);
    }

    /// <summary>One protection with its state in words, so the colour only repeats it.</summary>
    private void AddChip(string label, bool? on, ChipTone whenOff) =>
        Chips.Children.Add(on switch
        {
            true => Design.Chip(label + ": on", ChipTone.Good),
            false => Design.Chip(label + ": off", whenOff),
            null => Design.Chip(label + ": unknown"),
        });

    private void RenderThreats(IReadOnlyList<DefenderThreat>? threats)
    {
        ThreatList.Children.Clear();
        // Null: the history query failed, which is not the same as nothing recorded.
        if (threats is null || threats.Count == 0)
        {
            ThreatList.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = threats is not null
                    ? "Nothing recorded. Anything Defender detects on this PC is listed here."
                    : "Defender's history could not be read.",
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
            head.Children.Add(Design.Chip(t.Severity == "Unknown" ? "Severity unknown" : t.Severity, t.Severity switch
            {
                "Severe" or "High" => ChipTone.Bad,
                "Moderate" => ChipTone.Caution,
                _ => ChipTone.Neutral,
            }));
            head.Children.Add(t.State switch
            {
                DefenderThreatState.ActionFailed => Design.Chip("Action failed", ChipTone.Bad),
                DefenderThreatState.Cleaned or DefenderThreatState.Quarantined or DefenderThreatState.Removed
                    or DefenderThreatState.Blocked => Design.Chip(t.State.ToString(), ChipTone.Good),
                DefenderThreatState.Allowed => Design.Chip("Allowed", ChipTone.Caution),
                DefenderThreatState.Unknown => Design.Chip("Outcome unknown"),
                _ => Design.Chip(t.State.ToString()),
            });
            if (t.Active)
                head.Children.Add(Design.Chip("Still active", ChipTone.Bad));
            row.Children.Add(head);

            // No time reported comes through as year 1.
            var where = new TextBlock
            {
                Text = (t.When.Year < 2000 ? "Date unknown" : t.When.LocalDateTime.ToString("ddd d MMM yyyy, HH:mm"))
                     + (t.Resource is { } r ? $"  ·  {r}" : ""),
                FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)AppResources.Get("TextFillColorTertiaryBrush"),
            };
            ToolTipService.SetToolTip(where, where.Text);
            row.Children.Add(where);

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
        if (DemoData.RefuseChanges()) return;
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
        if (DemoData.RefuseChanges()) return;
        string input = PathBox.Text.Trim().Trim('"');
        if (input.Length == 0) return;

        _hashCts?.Cancel();
        var cts = new CancellationTokenSource();
        _hashCts = cts;
        CheckButton.IsEnabled = false;
        HashText.Visibility = Visibility.Collapsed;
        Design.Show(HashResultBar, false);

        bool hashed = false;
        try
        {
            string sha256;
            if (input.Length == 64 && input.All(Uri.IsHexDigit))
            {
                sha256 = input.ToLowerInvariant();
            }
            else if (await Task.Run(() => File.Exists(input)))   // a share that is gone answers slowly
            {
                if (cts.IsCancellationRequested) return;
                HashText.Text = "Hashing the file…";
                HashText.Visibility = Visibility.Visible;
                sha256 = await HashLookup.Sha256FileAsync(input, cts.Token);
                if (cts.IsCancellationRequested) return;
                HashText.Text = "SHA-256  " + sha256;
                hashed = true;
            }
            else
            {
                if (cts.IsCancellationRequested) return;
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
            if (cts.IsCancellationRequested) return;
            App.Log("Security.HashCheck", ex);
            Show(InfoBarSeverity.Warning, "Could not check the file", ex.Message);
        }
        finally
        {
            CheckButton.IsEnabled = true;
            // A file that could not be read left "Hashing the file…" standing under the error.
            if (!hashed) HashText.Visibility = Visibility.Collapsed;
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
}
