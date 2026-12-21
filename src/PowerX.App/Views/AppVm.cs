using System.ComponentModel;
using PowerX.Core.Debloat;

namespace PowerX.App.Views;

public sealed class AppVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public required InstalledApp App { get; init; }

    /// <summary>The name to show. A few Windows packages are named with a bare GUID, which says
    /// nothing; the package itself is on the line below in any case.</summary>
    public string DisplayName => !Guid.TryParse(App.DisplayName, out _) ? App.DisplayName
        : App.PackageFamilyName.StartsWith("1527c705-839a-4832-9118-54d4bd6a0c89", StringComparison.OrdinalIgnoreCase) ? "File Picker"
        : $"{(CanRemove ? "Unnamed app" : "Unnamed Windows component")} ({App.DisplayName.Trim('{', '}')[..8]})";

    /// <summary>The heading for what cannot be removed. The list is about removing apps, so these
    /// come last instead of being spread between the ones there is a choice about.</summary>
    public const string KeptCategory = "Part of Windows (left alone)";
    public string Category => CanRemove ? App.Category : KeptCategory;
    public string Publisher => Shorten(App.Publisher);
    public string Description => App.Catalog?.Description ?? (CanRemove
        ? "PowerX has no description of this app. Remove it only if you know what it is."
        : "Windows uses this package.");
    public string ClassLabel => App.Class switch
    {
        RemovalClass.RecommendedRemovable => "Safe to remove",
        RemovalClass.Optional => "Optional",
        RemovalClass.Advanced => "Advanced",
        _ => "Keep",
    };
    // Only the catalogue knows: an app from outside it (Edge, a sideloaded package) was also said
    // to be "Reinstallable from the Store".
    public string RestoreLabel => App.Catalog?.Restore switch
    {
        null => "May not be in the Store",
        RestoreDifficulty.Difficult => "Hard to reinstall",
        _ => "Reinstallable from the Store",
    };

    // Curated non-"Keep" entries are removable (we run elevated and remove for all users +
    // deprovision). Un-catalogued packages fall back to the system-signature check.
    public bool CanRemove => App.Catalog is not null
        ? App.Catalog.Class != RemovalClass.KeepSystem
        : !App.NonRemovable;

    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; Raise(nameof(Selected)); }
    }

    private bool _removing;
    public bool Removing
    {
        get => _removing;
        set { if (_removing == value) return; _removing = value; Raise(nameof(Removing)); Raise(nameof(RowEnabled)); }
    }

    public bool RowEnabled => !_removing;

    private static string Shorten(string publisher)
    {
        // "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US" -> "Microsoft Corporation"
        int cn = publisher.IndexOf("CN=", StringComparison.OrdinalIgnoreCase);
        if (cn < 0) return publisher;
        string rest = publisher[(cn + 3)..];
        int comma = rest.IndexOf(',');
        return comma > 0 ? rest[..comma].Trim() : rest.Trim();
    }

    private void Raise(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}
