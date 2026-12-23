using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PowerX.App.Services;
using PowerX.Core.Telemetry;

namespace PowerX.App.Views;

/// <summary>What can be done with one listening port or connection: a menu on its row.</summary>
public sealed partial class NetworkPage
{
    private void ConnMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el) ShowRowMenu(el, null);
    }

    private void ConnRow_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        e.Handled = true;
        ShowRowMenu(el, e.TryGetPosition(el, out var at) ? at : null);
    }

    /// <summary>The connection is taken from the row now: a refresh can put another one in it while
    /// the menu or a question is open.</summary>
    private void ShowRowMenu(FrameworkElement row, Windows.Foundation.Point? at)
    {
        var c = row.Tag switch { ConnVm vm => vm.Source, ListenVm vm => vm.Source, _ => null };
        if (c is null) return;
        // The process as last seen. Without its start time there is no telling it from a later one
        // with the same ID, and then it is not offered to be ended.
        var process = TelemetryHub.Instance.LastProcesses?.Processes.FirstOrDefault(p => p.Pid == c.Pid && p.Name == c.ProcessName);
        long? started = process?.StartTime?.ToFileTime();

        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action run)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        // Not ID 0, which holds closed connections waiting to time out: the list has no line for it.
        if (process is not null && c.Pid > 0) Add("Go to process", "\uE8AD", () => ProcessesPage.GoTo(c.Pid));
        Add("Copy", "\uE8C8", () => Services.Clip.SetText(string.Join('\t', c.ProcessName, c.Pid, c.Protocol, c.LocalEndpoint, RemoteText(c), c.State)));
        bool canEnd = process is not null && c.Pid > 4 && (started is not null || DemoData.Active);
        if (ConnectionProvider.CanClose(c) || canEnd) menu.Items.Add(new MenuFlyoutSeparator());
        if (ConnectionProvider.CanClose(c)) Add("Close connection", "\uE711", () => _ = CloseConnectionAsync(c));
        if (canEnd) Add("End task", "\uE71A", () => _ = EndOwnerAsync(c, started ?? 0));

        var options = new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        if (at is { } p) options.Position = p;
        menu.ShowAt(row, options);
    }

    private async Task CloseConnectionAsync(NetworkConnection c)
    {
        if (DemoData.Active)
        {
            await Dialogs.InfoAsync("Demo mode", "This is sample data, so nothing was changed.", XamlRoot);
            return;
        }
        if (!await Dialogs.ConfirmAsync("Close this connection?",
                $"{c.ProcessName} loses its connection to {RemoteText(c)}. A transfer over it is cut off. The program keeps running and may connect again.",
                "Close connection", destructive: true, XamlRoot)) return;
        var result = await Task.Run(() => ConnectionProvider.Close(c));
        if (!result.Success) await Dialogs.InfoAsync("Could not close the connection", result.Message, XamlRoot);
        await RefreshConnectionsAsync();
    }

    private async Task EndOwnerAsync(NetworkConnection c, long startedAt)
    {
        if (await EndTaskPrompt.EndAsync(c.Pid, c.ProcessName, startedAt, XamlRoot)) await RefreshConnectionsAsync();
    }
}
