using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PowerX.App.Services;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Views;

/// <summary>The "What is using this file?" card.</summary>
public sealed partial class ToolsPage
{
    private CancellationTokenSource? _useCts;

    private void UseFile_Click(object sender, RoutedEventArgs e) =>
        PickUse(hwnd => NativeFileDialog.PickFile(hwnd, "Choose the file that is in use"));

    private void UseFolder_Click(object sender, RoutedEventArgs e) =>
        PickUse(hwnd => NativeFolderDialog.PickFolder(hwnd, "Choose the folder that is in use"));

    private void PickUse(Func<nint, string?> pick)
    {
        try
        {
            nint hwnd = App.Window is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : 0;
            if (pick(hwnd) is not { Length: > 0 } path) return;
            UsePath.Text = path;
            _ = FindUseAsync();
        }
        catch (Exception ex)
        {
            App.Log("Tools.FileUse.Browse", ex);
            UseStatus.Text = "The file picker could not be opened. Paste the path instead.";
        }
    }

    private void UsePath_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        _ = FindUseAsync();
    }

    private void UseFind_Click(object sender, RoutedEventArgs e) => _ = FindUseAsync();

    /// <summary>One search at a time: a new one replaces the one still running.</summary>
    private async Task FindUseAsync()
    {
        string path = FileLocks.Clean(UsePath.Text);
        _useCts?.Cancel();
        var cts = _useCts = new CancellationTokenSource();
        UseRows.Children.Clear();
        UseRows.Visibility = Visibility.Collapsed;   // empty, it would still take the spacing above it
        UseStatus.Text = "Looking…";
        try
        {
            var result = DemoData.Active && FileLocks.Refusal(path) is null
                ? Core.Telemetry.ProviderResult<FileLockReport>.Ok(DemoData.FileLocks(path))
                : await Task.Run(() => FileLocks.Find(path, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            if (result.Value is { } report) ShowUse(report);
            else UseStatus.Text = result.Detail ?? "This could not be checked.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("Tools.FileUse", ex);
            if (!cts.IsCancellationRequested) UseStatus.Text = "This could not be checked: " + ex.Message;
        }
    }

    private void ShowUse(FileLockReport r)
    {
        int n = r.Holders.Count;
        string scope = r.IsFolder ? $" ({r.Checked:N0} file{Fmt.S(r.Checked)} checked)" : "";
        string text = n == 0
            ? $"No program was found with {(r.IsFolder ? "a file in this folder" : "this file")} open{scope}. "
              + "Windows does not report drivers, or a program that only has the folder itself open."
            : $"{n} program{Fmt.S(n)} {(n == 1 ? "has" : "have")} {(r.IsFolder ? "a file in this folder" : "this file")} open{scope}.";
        if (r.Capped) text += $" The folder holds more than {FileLocks.MaxFiles:N0} files, and only the first ones were checked.";
        if (r.NotChecked > 0) text += $" Windows gave no answer for {r.NotChecked:N0} file{Fmt.S(r.NotChecked)}.";
        if (r.FoldersNotOpened > 0) text += $" {r.FoldersNotOpened:N0} folder{Fmt.S(r.FoldersNotOpened)} inside it could not be opened, so nothing in {(r.FoldersNotOpened == 1 ? "it" : "them")} was checked.";
        UseStatus.Text = text;
        foreach (var h in r.Holders) UseRows.Children.Add(UseRow(h));
        UseRows.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Grid UseRow(FileLockHolder h)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = h.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                MutedLine(h.Service is { } s ? $"Service {s} · PID {h.Pid}" : $"PID {h.Pid}"),
            },
        });

        FrameworkElement action;
        if (h.Critical)
            action = MutedLine("Part of Windows");
        else if (h.Service is not null)
        {
            // Ending its process would take down every service that shares it.
            var open = new Button { Content = "Open Services" };
            open.Click += (_, _) => App.Window?.Navigate("services");
            action = open;
        }
        else
        {
            var end = new Button { Content = "End task", AllowFocusWhenDisabled = true };
            AutomationProperties.SetName(end, $"End {h.Name}");
            end.Click += async (_, _) =>
            {
                end.IsEnabled = false;
                if (await EndTaskPrompt.EndAsync(h.Pid, h.Name, h.StartedAt, XamlRoot))
                {
                    if (end.FocusState != FocusState.Unfocused) UsePath.Focus(end.FocusState);   // this row goes
                    await FindUseAsync();
                }
                else end.IsEnabled = true;
            };
            action = end;
        }
        action.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(action, 1);
        row.Children.Add(action);
        return row;
    }
}
