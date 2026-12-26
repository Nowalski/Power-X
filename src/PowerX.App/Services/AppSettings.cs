using System.Text.Json;

namespace PowerX.App.Services;

/// <summary>Per-user app preferences, persisted to %LOCALAPPDATA%\PowerX\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerX", "settings.json");

    public string Theme { get; set; } = "System";           // System | Light | Dark
    public string Backdrop { get; set; } = "Mica";          // Mica | Acrylic | None
    public string Accent { get; set; } = "System";          // System | #RRGGBB
    /// <summary>How often the live dashboards sample. Two seconds by default: a tick costs about
    /// 10 ms of work, so this keeps PowerX to roughly half a percent of one core while idling in
    /// the background, and the charts still move often enough to watch. Settings offers 0.5 s
    /// through 5 s for anyone who wants it livelier or cheaper.</summary>
    public int SamplingMs { get; set; } = 2000;
    public int ReorderSeconds { get; set; } = 3;
    public string ProcessColumnWidths { get; set; } = "";
    /// <summary>Processes page: sort into Apps / Background / Windows and fold same-name
    /// processes into groups (Task Manager's view). Off shows one flat list of executables.</summary>
    public bool ProcessGrouping { get; set; } = true;
    public bool ConfirmProcessActions { get; set; } = true;
    public bool BackgroundThrottle { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>The page PowerX opens on: a navigation tag ("home", "health", "processes"...), or
    /// "last" for <see cref="LastPage"/>.</summary>
    public string StartPage { get; set; } = "home";
    /// <summary>The page that was showing when PowerX last closed.</summary>
    public string LastPage { get; set; } = "home";
    /// <summary>When an update check last succeeded. A failed check does not move this, so the
    /// daily silent check retries next launch instead of waiting another 20 hours.</summary>
    public DateTimeOffset LastUpdateCheck { get; set; } = DateTimeOffset.MinValue;
    /// <summary>When an update check last failed, and why. Settings shows it when it is newer
    /// than <see cref="LastUpdateCheck"/>.</summary>
    public DateTimeOffset LastUpdateFailure { get; set; } = DateTimeOffset.MinValue;
    public string LastUpdateError { get; set; } = "";
    public string DismissedUpdateVersion { get; set; } = "";
    /// <summary>What the history charts show: "recent" (the last HistoryCapacity samples) or "hour".</summary>
    public string ChartRange { get; set; } = "recent";
    /// <summary>Command palette entries the user pinned, by command key ("nav:cpu", "tweak:..."), in pin order.</summary>
    public List<string> PinnedCommands { get; set; } = [];
    /// <summary>Command palette entries run most recently, newest first, by command key.</summary>
    public List<string> RecentCommands { get; set; } = [];
    /// <summary>Home page cards the user switched off (by key: pinned, actions, cpu, tiles, bottom).</summary>
    public List<string> HiddenHomeCards { get; set; } = [];
    /// <summary>True once the first-run welcome has been shown or dismissed.</summary>
    public bool WelcomeDone { get; set; }
    /// <summary>Storage explorer: the drive or folder last scanned, offered (and scanned) first on
    /// the next visit. Empty for the first root in the list.</summary>
    public string StorageRoot { get; set; } = "";
    /// <summary>Storage explorer: the view last picked (Folders, LargestFiles, FileTypes, OldFiles, Duplicates).</summary>
    public string StorageView { get; set; } = "Folders";

    // Main window placement in physical pixels (AppWindow coordinates), as it was when PowerX
    // last closed. Width 0 = never saved. X/Y/Width/Height are the restored (not maximized)
    // bounds, so un-maximizing after a restart returns to the size the user chose.
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppSettings Current { get; private set; } = DemoData.Active ? new() : Load();

    private static AppSettings Load()
    {
        foreach (var p in new[] { Path, Path + ".bak" })
        {
            try
            {
                if (File.Exists(p) && File.ReadAllText(p) is { } json && JsonSerializer.Deserialize<AppSettings>(json) is { } s)
                {
                    // Settings from before the welcome existed: this is someone upgrading, not a
                    // first launch, so they do not get the first-run welcome.
                    if (!json.Contains("\"WelcomeDone\"", StringComparison.Ordinal)) s.WelcomeDone = true;
                    // An explicit null in the file (hand-edited, or written by a tool) overrides
                    // the initialisers above, and the Home page and the Processes page then threw
                    // on every launch reading these.
                    s.PinnedCommands ??= new List<string>();
                    s.RecentCommands ??= new List<string>();
                    s.HiddenHomeCards ??= new List<string>();
                    s.ProcessColumnWidths ??= "";
                    s.StorageRoot ??= "";
                    s.StorageView ??= "Folders";
                    return s;
                }
            }
            catch (Exception) { /* corrupt / unreadable — try the backup, then defaults */ }
        }
        return new AppSettings();
    }

    private static readonly Lock SaveGate = new();

    public void Save()
    {
        if (DemoData.Active) { Current = this; return; }
        try
        {
            // Written elevated into a folder the user owns: only after checking it is still a
            // real folder at the expected place, not a junction planted to redirect the write.
            // Reading (Load) needs no such check.
            string? dir = PowerX.Core.Diagnostics.DataFolder.Writable();
            if (dir is null || !System.IO.Path.GetFullPath(dir).Equals(
                    System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)), StringComparison.OrdinalIgnoreCase))
            {
                PowerX.App.App.Log("Settings", new IOException(
                    $"Settings were not saved: {System.IO.Path.GetDirectoryName(Path)} failed its safety check (a link, or outside your profile)."));
                return;
            }
            string json = JsonSerializer.Serialize(this, JsonOpts);
            lock (SaveGate)
            {
                // Write to a temp file and swap it in, so a crash (or the installer killing us)
                // mid-write can't leave settings.json truncated. Keep the previous good copy as .bak.
                // A random temp name created new: a fixed name could already be a link to a system file.
                string tmp = PowerX.Core.Diagnostics.SafeFile.WriteNewTemp(Path, json);
                if (File.Exists(Path)) File.Replace(tmp, Path, Path + ".bak", ignoreMetadataErrors: true);
                else File.Move(tmp, Path);
            }
            Current = this;
        }
        catch (Exception ex) { PowerX.App.App.Log("Settings", ex); }
    }

    public static string LogFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerX");
}
