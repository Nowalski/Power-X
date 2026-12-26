using System.ComponentModel;
using System.ServiceProcess;
using Microsoft.UI.Xaml;
using PowerX.Core.Services;

namespace PowerX.App.Views;

public sealed class ServiceVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public required ServiceEntry Entry { get; set; }

    public string DisplayName => Entry.DisplayName;
    public string Name => Entry.Name;
    public string Description => string.IsNullOrWhiteSpace(Entry.Description)
        ? Entry.ImagePath : Entry.Description;

    /// <summary>The description on one line: some carry line breaks, and a tooltip shows the rest.</summary>
    public string DescriptionLine => Description.ReplaceLineEndings(" ");
    /// <summary>Null, not "", when there is nothing to say: an empty text would still pop up a box.</summary>
    public string? DescriptionTip => Description.Length > 0 ? Description : null;

    public string StatusText => Entry.StatusText;

    /// <summary>The labels beside the name. A new element on every read: list rows are recycled,
    /// and one element cannot sit in two of them.</summary>
    public UIElement StatusChip => Design.Chip(StatusText, Entry.Status switch
    {
        ServiceControllerStatus.Running => ChipTone.Good,
        ServiceControllerStatus.Stopped => ChipTone.Neutral,
        _ => ChipTone.Caution,
    });

    /// <summary>A fact about the service, not a warning: stopping one asks first.</summary>
    public UIElement? CoreChip => Entry.IsCritical ? Design.Chip("Core Windows service") : null;
    public string StartModeText => Entry.StartModeText;

    /// <summary>The metadata line under the description. Plenty of services have a short name
    /// identical to their display name, and repeating it directly under the heading reads like a
    /// rendering fault, so it is only shown when it actually adds something.</summary>
    public string NameAndStartMode =>
        string.Equals(Entry.Name, Entry.DisplayName, StringComparison.OrdinalIgnoreCase)
            ? $"Start type: {Entry.StartModeText}"
            : $"{Entry.Name}  ·  Start type: {Entry.StartModeText}";
    public bool IsRunning => Entry.Status == ServiceControllerStatus.Running;
    public bool IsCritical => Entry.IsCritical;
    public string StartStopLabel => Entry.Status switch
    {
        null => "—",
        ServiceControllerStatus.Running => "Stop",
        ServiceControllerStatus.Paused => "Resume",
        _ => "Start",
    };

    /// <summary>Screen-reader names and tooltips for the row's buttons, naming the service: a
    /// list of 300 buttons all called "Stop" says nothing about which one has the focus.</summary>
    public string StartStopName => Entry.Status is null
        ? $"Status unknown for {DisplayName}. Refresh to check again."
        : $"{StartStopLabel} {DisplayName}";
    public string RestartName => $"Restart {DisplayName}";
    public string MoreActionsName => $"More actions for {DisplayName}";

    public bool Busy { get; private set; }

    public void Refresh(ServiceEntry fresh)
    {
        if (Entry == fresh) return;
        Entry = fresh;
        RaiseAll();
    }

    public void SetBusy(bool b)
    {
        Busy = b;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Busy)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowEnabled)));
    }

    public bool RowEnabled => !Busy && Entry.Status.HasValue;

    private void RaiseAll()
    {
        foreach (var p in new[] { nameof(DisplayName), nameof(StatusText), nameof(StatusChip), nameof(StartModeText), nameof(NameAndStartMode), nameof(IsRunning), nameof(RowEnabled), nameof(StartStopLabel), nameof(StartStopName), nameof(RestartName), nameof(MoreActionsName), nameof(Description), nameof(DescriptionLine), nameof(DescriptionTip) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }
}
