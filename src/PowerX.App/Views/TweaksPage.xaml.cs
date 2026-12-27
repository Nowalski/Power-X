using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;

namespace PowerX.App.Views;

public sealed partial class TweaksPage : Page
{
    private readonly TweakEngine _engine = new(TweakCatalog.Default);
    private string _filter = "";
    private bool _recOnly;

    public TweaksPage()
    {
        InitializeComponent();
        PageLayout.LeftCap(this, Root, PageLayout.ContentWidth);
        BuildProfileStrip();   // the tweak list follows in OnNavigatedTo
        _ = ShowAccountNoticeAsync();
    }

    /// <summary>Over-the-shoulder elevation: per-user tweaks would change someone else's account,
    /// and every switch would still report success.</summary>
    private async Task ShowAccountNoticeAsync()
    {
        if (DemoData.Active) return;
        // The name lookup can ask a domain controller, so not on the UI thread.
        if (await Task.Run(SignedInAccount.Mismatch) is not { } who) return;
        AccountNotice.Message = $"{who.SignedIn} is signed in, but PowerX was started as {who.RunningAs}. "
            + $"Tweaks for your own account (Explorer, taskbar, most privacy settings) read and change {who.RunningAs}'s settings, not {who.SignedIn}'s. "
            + "Settings for the whole PC work as usual.";
        AccountNotice.Visibility = Visibility.Visible;
        AccountNotice.IsOpen = true;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        TweakSession.Changed += Session_Changed;
        // A change started here (or in Settings) may have finished while the page was away.
        _ = RebuildAsync();
        ApplyBusy();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        // A running profile apply carries on; its summary is shown wherever the user is then.
        TweakSession.Changed -= Session_Changed;
    }

    private void Session_Changed(object? sender, EventArgs e)
    {
        if (!TweakSession.Busy) _ = RefreshRowsAsync();
        ApplyBusy();
    }

    /// <summary>A tweak's row on screen: the parts that change with its state.</summary>
    private sealed class Row(ToggleSwitch toggle, TextBlock hint)
    {
        public ToggleSwitch Switch { get; } = toggle;
        public TextBlock Hint { get; } = hint;
        public bool Togglable { get; set; }
    }

    /// <summary>The rows on screen, by tweak id.</summary>
    private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);

    /// <summary>The tweak or profile whose change this page started. Its own switch or button stays
    /// enabled while it runs, because a control that is switched off loses the keyboard focus. A
    /// second press does nothing: <see cref="TweakSession"/> takes one change at a time.</summary>
    private string? _activeId;

    /// <summary>
    /// While any tweak change runs (here or in Settings), the profile buttons and every switch
    /// are off and the summary line says what is running, so nothing can start a second change
    /// beside it.
    /// </summary>
    private void ApplyBusy()
    {
        bool busy = TweakSession.Busy;
        foreach (var b in _profileButtons) b.IsEnabled = !busy || (string)b.Tag == _activeId;
        foreach (var (id, row) in _rows) row.Switch.IsEnabled = row.Togglable && (!busy || id == _activeId);
        if (busy && TweakSession.Activity is { } what) Summary.Text = what;
    }

    /// <summary>The profile strip's apply/restore buttons.</summary>
    private readonly List<Button> _profileButtons = [];

    private void BuildProfileStrip()
    {
        ProfileStrip.Children.Clear();
        _profileButtons.Clear();
        foreach (var profile in Profiles.All)
        {
            if (profile.Tone != ProfileTone.Restore)
            {
                ProfileStrip.Children.Add(BuildProfileCard(profile));
                continue;
            }
            RestoreName.Text = profile.Name;
            RestoreText.Text = profile.Description;
            RestoreButton.Tag = profile.Id;
            _profileButtons.Add(RestoreButton);
        }
    }

    /// <summary>Four columns or two, never three: where three cards of 232 px would fit but not
    /// four, a wider minimum makes it two by two.</summary>
    private void ProfileStrip_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double min = e.NewSize.Width is >= 720 and < 964 ? 320 : 232;
        if (ProfileStrip.MinItemWidth != min) ProfileStrip.MinItemWidth = min;
    }

    private static (string Tone, string Glyph, Windows.UI.Color Color) ProfileLook(ProfileTone tone) => tone switch
    {
        ProfileTone.Conservative => ("Conservative", "", Windows.UI.Color.FromArgb(0xFF, 0x3A, 0xA0, 0x55)), // shield
        ProfileTone.Balanced => ("Balanced", "", Windows.UI.Color.FromArgb(0xFF, 0x2A, 0x9D, 0xB3)),         // tiles
        ProfileTone.Aggressive => ("Aggressive", "", Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x7B, 0x2A)),     // lightning
        _ => ("Restore", "", Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A)),                              // undo
    };

    private Border BuildProfileCard(OptimizationProfile profile)
    {
        var (toneText, glyph, toneColor) = ProfileLook(profile.Tone);
        var toneBrush = new SolidColorBrush(toneColor);

        // circular tinted icon badge
        var badge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x24, toneColor.R, toneColor.G, toneColor.B)),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 16,
                Foreground = toneBrush,
            },
        };

        var name = new TextBlock
        {
            Text = profile.Name,
            Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"),
            TextWrapping = TextWrapping.Wrap,
        };
        var tone = new TextBlock
        {
            Text = toneText.ToUpperInvariant(),
            FontSize = 10,
            CharacterSpacing = 60,
            // 10 px text: the theme's status colour for the tone, not the badge hue, which was
            // too pale to read on a light card. The badge keeps the hue.
            Foreground = AppResources.Brush(profile.Tone switch
            {
                ProfileTone.Conservative => "SystemFillColorSuccessBrush",
                ProfileTone.Balanced => "AccentTextFillColorPrimaryBrush",
                ProfileTone.Aggressive => "SystemFillColorCautionBrush",
                _ => "TextFillColorSecondaryBrush",
            }),
        };
        var titleText = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titleText.Children.Add(name);
        titleText.Children.Add(tone);

        // A Grid, not a horizontal StackPanel: the StackPanel measured the name at infinite width,
        // so a long one ("Restore Windows defaults") was clipped at the card edge instead of wrapping.
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(titleText, 1);
        head.Children.Add(badge);
        head.Children.Add(titleText);

        var count = $"{profile.TweakIds.Count} tweak{Fmt.S(profile.TweakIds.Count)} · all reversible";

        // No line cap: the strip sizes every card to the tallest description at the current width.
        var desc = Muted(profile.Description, 12);
        desc.VerticalAlignment = VerticalAlignment.Top;

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(head);
        body.Children.Add(desc);

        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(Muted(count, 11, tertiary: true));
        var apply = new Button
        {
            Content = "Preview & apply",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Tag = profile.Id,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(apply, $"Preview and apply {profile.Name}");
        // The highlight goes to the safe set most people want. It used to sit on the aggressive
        // one, which read as a suggestion for this PC; Health check makes that one where it applies.
        if (profile.Tone == ProfileTone.Conservative)
            apply.Style = (Style)AppResources.Get("AccentButtonStyle");
        apply.Click += ProfileApply_Click;
        apply.IsEnabled = !TweakSession.Busy;
        _profileButtons.Add(apply);
        footer.Children.Add(apply);

        // description stretches, footer pinned to the bottom so buttons line up across cards
        var layout = new Grid { RowSpacing = 8 };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 0);
        Grid.SetRow(footer, 1);
        layout.Children.Add(body);
        layout.Children.Add(footer);

        return new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Padding = new Thickness(16),
            Child = layout,
        };
    }

    private async void ProfileApply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string profileId }) return;
        if (DemoData.RefuseChanges()) return;
        var profile = Profiles.Get(profileId);
        if (profile is null) return;

        bool restore = profile.Tone == ProfileTone.Restore;
        // Taken before the preview is shown, so a double click (or a switch, or Settings) cannot
        // start a second change while this one is being confirmed or applied.
        string? before = _activeId;
        _activeId = profile.Id;
        if (!TweakSession.TryBegin(restore ? "Restoring Windows defaults…" : $"Applying {profile.Name}…"))
        {
            _activeId = before;
            return;
        }
        try
        {
            await ApplyProfileAsync(profile, restore);
        }
        catch (Exception ex)
        {
            App.Log("Tweaks.Profile", ex);
            await Dialogs.InfoAsync("Profile could not finish", ex.Message);
        }
        finally
        {
            TweakSession.End();
            _activeId = null;
        }
    }

    private async Task ApplyProfileAsync(OptimizationProfile profile, bool restore)
    {
        // Compute the concrete diff against the live machine state.
        var willChange = new List<string>();
        var already = 0;
        var unavailable = 0;
        var unreadable = 0;
        var action = restore ? ChangeAction.Revert : ChangeAction.Apply;
        IReadOnlyList<string> ids;

        if (restore)
        {
            // Only what PowerX applied: a setting Windows, a policy or another tool turned on is
            // not PowerX's to undo.
            ids = await Task.Run(() => _engine.RestoreTargets());
            willChange.AddRange(ids.Select(id => _engine.Find(id)!.Name));
        }
        else
        {
            // Only what the preview says will run. The tweaks it lists as skipped used to be
            // passed on as well, so each one came back as a failure ("Not applicable to Windows
            // build ...") in the summary and in Change history after a profile that had worked.
            var run = new List<string>();
            var states = (await TweakSession.DetectAsync()).ToDictionary(s => s.Definition.Id, StringComparer.Ordinal);
            foreach (var id in profile.TweakIds)
            {
                if (!states.TryGetValue(id, out var st)) continue;
                switch (st.State)
                {
                    case TweakState.Applied: already++; run.Add(id); break;
                    case TweakState.Default or TweakState.Custom: willChange.Add(st.Definition.Name); run.Add(id); break;
                    case TweakState.NotApplicable: unavailable++; break;
                    default: unreadable++; break;
                }
            }
            ids = run;
        }

        if (willChange.Count == 0)
        {
            await Dialogs.InfoAsync(profile.Name, restore
                    ? "No tweak that PowerX applied is still on, so there is nothing to restore."
                    : unavailable + unreadable > 0
                        ? $"No changes to apply. {already} already configured, {unavailable} not applicable, {unreadable} could not be read."
                        : "Everything in this profile is already configured on this PC. No changes needed.", XamlRoot);
            return;
        }

        var list = new StackPanel { Spacing = 4 };
        list.Children.Add(new TextBlock
        {
            Text = restore
                ? $"{willChange.Count} tweak{Fmt.S(willChange.Count)} will be reverted to Windows defaults:"
                : $"{willChange.Count} tweak{Fmt.S(willChange.Count)} will be turned on:",
            TextWrapping = TextWrapping.Wrap,
        });
        foreach (var name in willChange)
            list.Children.Add(Muted("•  " + name, 13));
        if (already > 0) list.Children.Add(Muted($"{already} already configured. These stay as they are.", 12, tertiary: true));
        if (unavailable > 0) list.Children.Add(Muted($"{unavailable} not applicable to this Windows build, so they are skipped.", 12, tertiary: true));
        if (unreadable > 0) list.Children.Add(Muted($"{unreadable} could not be read on this PC, so they are skipped.", 12, tertiary: true));

        var restorePoint = new CheckBox
        {
            Content = "Create a system restore point first (recommended)",
            IsChecked = !restore,
            Margin = new Thickness(0, 10, 0, 0),
        };
        list.Children.Add(restorePoint);

        var scroll = new ScrollViewer { Content = list, MaxHeight = 360 };
        if (!await Dialogs.ConfirmAsync(restore ? "Restore Windows defaults" : $"Apply {profile.Name}",
                scroll, restore ? "Restore" : "Apply", destructive: true, XamlRoot)) return;

        string? rpNote = null;
        if (restorePoint.IsChecked == true)
        {
            TweakSession.Report("Creating a restore point…");
            var rp = await Task.Run(() => SystemRestore.Create($"PowerX before {profile.Name}"));
            rpNote = rp.Success ? $"Restore point created. {rp.Message} ".Replace("  ", " ") : $"Restore point skipped ({rp.Message}). ";
        }

        TweakSession.Report(restore
            ? $"Reverting {ids.Count} tweak{Fmt.S(ids.Count)}…"
            : $"Applying {profile.Name}: {willChange.Count} tweak{Fmt.S(willChange.Count)}…");
        var result = await Task.Run(() => _engine.ApplyMany(ids, action));

        var parts = new List<string>();
        if (result.Succeeded > 0) parts.Add($"{result.Succeeded} changed");
        if (result.AlreadyConfigured > 0) parts.Add($"{result.AlreadyConfigured} already set");
        if (result.Failed > 0) parts.Add($"{result.Failed} failed");
        var summary = parts.Count > 0 ? string.Join(", ", parts) + "." : "No changes.";

        var restartMsg = result.Restart.Sentence() is { } needs ? "\n\n" + needs : "";

        string failureDetails = result.Failed > 0
            ? "\n\n" + string.Join("\n", result.Records
                .Where(r => !r.Success)
                .Select(r => $"{r.TweakName}: {r.Message ?? "Unknown error."}"))
            : "";

        // Through Dialogs: the user may have gone to another page while it ran, and the
        // summary must still reach them rather than throw on this page's missing XamlRoot.
        await Dialogs.InfoAsync(
            result.Failed > 0 ? "Profile finished with failures" : restore ? "Restore complete" : $"{profile.Name} applied",
            (rpNote ?? "") + summary + restartMsg + failureDetails);
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        _filter = Filter.Text.Trim();
        Refilter();
    }

    private void RecOnly_Click(object sender, RoutedEventArgs e)
    {
        _recOnly = RecOnly.IsChecked == true;
        Refilter();
    }

    /// <summary>The states from the last <see cref="Rebuild"/>, for the search box and the filter:
    /// only a visit or a finished change can alter them, and reading ~100 tweaks from the registry
    /// and service manager on every key made typing lag.</summary>
    private IReadOnlyList<TweakStatus> _statuses = [];
    private int _readGen;

    /// <summary>Read every tweak's state off the UI thread. False when a newer read has started
    /// meanwhile, or this one failed (the summary line then says so).</summary>
    private async Task<bool> ReadStatusesAsync()
    {
        int gen = ++_readGen;
        try
        {
            var statuses = await TweakSession.DetectAsync();
            if (gen != _readGen) return false;
            _statuses = statuses;
            return true;
        }
        catch (Exception ex)
        {
            App.Log("Tweaks.Read", ex);
            if (gen == _readGen) Summary.Text = "The tweaks could not be read: " + ex.Message;
            return false;
        }
    }

    private async Task RebuildAsync()
    {
        if (_statuses.Count == 0) Summary.Text = "Reading the tweaks…";
        if (await ReadStatusesAsync()) Refilter();
    }

    /// <summary>After a change: the same rows with their new states, updated where they are. Which
    /// rows are shown does not depend on a state, and rebuilding them all took the keyboard focus
    /// off the switch that had just been flipped.</summary>
    private async Task RefreshRowsAsync()
    {
        if (!await ReadStatusesAsync()) return;
        // The first read may still have been under way when the change ended.
        if (_rows.Count == 0) { Refilter(); return; }
        // Not the switch whose change is running by now: this read is from before it, and put the
        // switch back while its question was open. It is read again when that change ends.
        foreach (var status in _statuses)
            if (status.Definition.Id != _activeId && _rows.TryGetValue(status.Definition.Id, out var row)) ShowState(row, status);
        UpdateSummary();
        ApplyBusy();
    }

    private void Refilter()
    {
        if (_statuses.Count == 0) return;   // still being read; the box is applied when it is in
        RenderList();
        ApplyBusy();   // while a change runs, the summary line goes on saying what it is doing
    }

    private void UpdateSummary() =>
        Summary.Text = $"{_statuses.Count} tweak{Fmt.S(_statuses.Count)} · {_statuses.Count(s => s.State == TweakState.Applied)} applied";

    private void RenderList()
    {
        var all = _statuses;
        UpdateSummary();

        IEnumerable<TweakStatus> shown = all;
        if (_recOnly) shown = shown.Where(s => s.Definition.Recommended);
        if (_filter.Length > 0)
            shown = shown.Where(s =>
                s.Definition.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                s.Definition.Id.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                s.Definition.Category.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                s.Definition.WhatItDoes.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                s.Definition.Tags.Any(t => t.Contains(_filter, StringComparison.OrdinalIgnoreCase)));

        Sections.Children.Clear();
        _rows.Clear();
        foreach (var group in shown
                     .GroupBy(s => s.Definition.Category)
                     .OrderBy(g => g.Key))
        {
            Sections.Children.Add(new TextBlock
            {
                Text = group.Key,
                Style = (Style)AppResources.Get("SectionHeaderStyle"),
                Margin = new Thickness(2, 14, 0, 4),
            });
            foreach (var status in group.OrderByDescending(s => s.Definition.Recommended).ThenBy(s => s.Definition.Name))
                Sections.Children.Add(BuildCard(status));
        }

        if (Sections.Children.Count == 0)
            Sections.Children.Add(new TextBlock
            {
                Text = Fmt.NoMatch("tweaks", _filter, all.Count, null, _recOnly ? "turn off Recommended only" : null),
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)AppResources.Get("TextFillColorSecondaryBrush"),
                Margin = new Thickness(2, 8, 0, 0),
            });
    }

    private Border BuildCard(TweakStatus status)
    {
        var d = status.Definition;

        // Wraps, so a long name pushes its chips onto a second line instead of under the switch.
        var title = new PowerX.App.Controls.WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
        title.Children.Add(new TextBlock { Text = d.Name, Style = (Style)AppResources.Get("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        if (d.Recommended) title.Children.Add(Design.Chip("Recommended", ChipTone.Good));
        // Most tweaks are low risk; colour is kept for the ones to think about.
        title.Children.Add(d.Risk switch
        {
            TweakRisk.Low => Design.Chip("Low risk"),
            TweakRisk.Moderate => Design.Chip("Moderate risk", ChipTone.Caution),
            TweakRisk.Advanced => Design.Chip(RiskLabel(d.Risk), ChipTone.Caution),
            _ => Design.Chip(RiskLabel(d.Risk), ChipTone.Bad),
        });
        if (d.Restart != RestartScope.None)
            title.Children.Add(Design.Chip($"Needs {d.Restart.Label()}"));

        var text = new StackPanel { Spacing = 3 };
        text.Children.Add(title);
        text.Children.Add(Muted(d.WhatItDoes, 13));
        text.Children.Add(Muted($"Downside: {d.Downside}", 12, tertiary: true));
        var hint = Muted("", 12, tertiary: true);
        text.Children.Add(hint);

        // MinWidth 0, as on Startup and Scheduled tasks: the default 154 px left a wide empty gap
        // between "On" and the card edge. On and Off share one cell, so the switches still line up.
        var toggle = new ToggleSwitch
        {
            OnContent = "On",
            OffContent = "Off",
            VerticalAlignment = VerticalAlignment.Center,
            Tag = d.Id,
            MinWidth = 0,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, d.Name);
        toggle.Toggled += Toggle_Toggled;
        var row = _rows[d.Id] = new Row(toggle, hint);
        ShowState(row, status);
        toggle.IsEnabled = row.Togglable && (!TweakSession.Busy || d.Id == _activeId);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 0);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(text);
        grid.Children.Add(toggle);

        return new Border
        {
            Style = (Style)AppResources.Get("CardStyle"),
            Margin = new Thickness(0, 3, 0, 3),
            Child = grid,
        };
    }

    /// <summary>Put a tweak's state into its row: the switch, and the line that explains a state
    /// that is not simply on or off.</summary>
    private void ShowState(Row row, TweakStatus status)
    {
        bool on = status.State == TweakState.Applied;
        if (row.Switch.IsOn != on)
        {
            row.Switch.Toggled -= Toggle_Toggled;
            row.Switch.IsOn = on;
            row.Switch.Toggled += Toggle_Toggled;
        }

        // Custom = some of a multi-value tweak's keys are set: treat as "off", let the user apply all.
        row.Togglable = status.State is TweakState.Applied or TweakState.Default or TweakState.Custom;
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(status.Note)) lines.Add(status.Note);
        if (status.State == TweakState.Custom)
            lines.Add("Partly set. Switch it on to apply the rest.");
        else if (!row.Togglable && lines.Count == 0)
            lines.Add("Not available on this edition or build of Windows.");
        row.Hint.Text = string.Join('\n', lines);
        row.Hint.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: string id } sw) return;

        // Use the state shown on this switch. The engine checks it off the UI thread
        // after any confirmation, immediately before making the requested change.
        if (_statuses.FirstOrDefault(s => s.Definition.Id == id) is not { } shown) return;
        var current = shown.State;
        bool currentlyOn = current == TweakState.Applied;
        if (sw.IsOn == currentlyOn) return; // spurious / programmatic

        var def = _engine.Find(id)!;
        var action = sw.IsOn ? ChangeAction.Apply : ChangeAction.Revert;

        void Revert(bool on) { sw.Toggled -= Toggle_Toggled; sw.IsOn = on; sw.Toggled += Toggle_Toggled; }

        if (DemoData.RefuseChanges()) { Revert(currentlyOn); return; }

        // Another change is running (a profile, or Settings' restore): this one waits its turn.
        string? before = _activeId;
        _activeId = id;
        if (!TweakSession.TryBegin($"Changing {def.Name}…")) { _activeId = before; Revert(currentlyOn); return; }
        TweakRecordView? rec = null;
        try
        {
            if (action == ChangeAction.Apply && NeedsConfirm(def.Risk) &&
                !await Dialogs.ConfirmAsync(def.Name,
                    $"{def.WhatItDoes}\n\nWhy: {def.WhyYouMightWant}\n\nDownside: {def.Downside}\n\nRisk: {RiskLabel(def.Risk)}",
                    "Apply", destructive: true, XamlRoot))
            {
                Revert(currentlyOn);
                return;
            }

            var r = await Task.Run(() => _engine.Execute(id, action, expectedState: current));
            rec = new TweakRecordView(r.Success, r.Message, r.PreviousState, r.ResultingState);
            // The page reads every tweak again after this, which takes a moment. A second flip of the
            // switch in that time was compared with the old state, dropped, and then flipped back.
            if (Enum.TryParse<TweakState>(r.ResultingState, out var now))
                _statuses = _statuses.Select(s => s.Definition.Id == id ? s with { State = now } : s).ToList();
        }
        catch (Exception ex)
        {
            App.Log("Tweaks.Toggle", ex);
            rec = new TweakRecordView(false, ex.Message, null, null);
        }
        finally
        {
            TweakSession.End();
            _activeId = null;
        }

        if (!rec.Success)
        {
            bool? observedOn = rec.ResultingState switch
            {
                nameof(TweakState.Applied) => true,
                nameof(TweakState.Default) => false,
                _ => null,
            };
            Revert(observedOn ?? currentlyOn);
            await Dialogs.InfoAsync("Change finished with an issue", rec.Message ?? "Unknown error.", XamlRoot);
        }

        if (rec.PreviousState != rec.ResultingState && def.Restart != RestartScope.None)
        {
            await Dialogs.InfoAsync("Restart required", def.Restart.Sentence(), XamlRoot);
        }
    }

    /// <summary>What a single switch change did, also when it threw.</summary>
    private sealed record TweakRecordView(bool Success, string? Message, string? PreviousState, string? ResultingState);

    private static bool NeedsConfirm(TweakRisk r) => r is TweakRisk.Advanced or TweakRisk.SecurityTradeoff or TweakRisk.Destructive;

    private static string RiskLabel(TweakRisk r) => r switch
    {
        TweakRisk.SecurityTradeoff => "Security trade-off",
        _ => r.ToString(),
    };

    private TextBlock Muted(string text, double size, bool tertiary = false) => new()
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Foreground = (Brush)AppResources.Get(tertiary ? "TextFillColorTertiaryBrush" : "TextFillColorSecondaryBrush"),
    };
}
