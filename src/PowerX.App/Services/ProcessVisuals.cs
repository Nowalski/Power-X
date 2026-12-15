using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PowerX.Core.Processes;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.UI;

namespace PowerX.App.Services;

/// <summary>
/// What the process list draws next to a process: its image path, a friendly name (the file's
/// description, as Task Manager shows it) and its icon. Everything is cached: a path per PID (and
/// start time, so a reused PID is read again), a description and an icon per path, so twenty
/// svchosts read one file once. Descriptions and icons load in the background; <see cref="Changed"/>
/// fires on the UI thread when new ones arrive so the list can redraw.
/// </summary>
internal sealed class ProcessVisuals
{
    public static ProcessVisuals Instance { get; } = new();

    /// <summary>Raised on the UI thread after a description or icon has been loaded.</summary>
    public event EventHandler? Changed;

    private readonly Dictionary<int, (long Start, string? Path)> _paths = [];
    private readonly Dictionary<string, string?> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _describing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _iconQueue = new();
    private readonly HashSet<string> _iconQueued = new(StringComparer.OrdinalIgnoreCase);
    private bool _iconLoopRunning;
    private bool _changePosted;
    private DispatcherQueue? _ui;

    // Friendly names for the demo's made-up processes, which have no file to read one from.
    private static readonly Dictionary<string, string> DemoNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome.exe"] = "Google Chrome", ["Code.exe"] = "Visual Studio Code", ["Spotify.exe"] = "Spotify",
        ["Teams.exe"] = "Microsoft Teams", ["steam.exe"] = "Steam", ["steamwebhelper.exe"] = "Steam Client WebHelper",
        ["obs64.exe"] = "OBS Studio", ["PowerX.App.exe"] = "PowerX", ["WindowsTerminal.exe"] = "Windows Terminal",
        ["OneDrive.exe"] = "Microsoft OneDrive", ["nvcontainer.exe"] = "NVIDIA Container", ["Discord.exe"] = "Discord",
        ["EpicGamesLauncher.exe"] = "Epic Games Launcher", ["NVIDIA Web Helper.exe"] = "NVIDIA Web Helper Service",
        ["LightingService.exe"] = "Aura Lighting Service", ["RtkAudUService64.exe"] = "Realtek HD Audio Universal Service",
        ["GoogleCrashHandler.exe"] = "Google Crash Handler", ["armsvc.exe"] = "Adobe Acrobat Update Service",
        ["jusched.exe"] = "Java Update Scheduler", ["igfxCUIService.exe"] = "Intel HD Graphics Control Panel Service",
        ["nvsphelper64.exe"] = "NVIDIA ShadowPlay Helper", ["ONENOTEM.EXE"] = "Send to OneNote Tool",
        ["MsMpEng.exe"] = "Antimalware Service Executable", ["System"] = "System", ["Registry"] = "Registry",
    };

    /// <summary>The demo's apps: the names that "own a window" in a screenshot.</summary>
    public static readonly IReadOnlySet<string> DemoAppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "Code.exe", "Spotify.exe", "Teams.exe", "steam.exe", "obs64.exe", "PowerX.App.exe",
        "WindowsTerminal.exe", "Discord.exe", "explorer.exe", "EpicGamesLauncher.exe",
    };

    /// <summary>The image path of <paramref name="p"/>, read once per process. Null when Windows
    /// will not tell (protected processes when not elevated, System, Registry).</summary>
    public string? PathOf(ProcessInfo p)
    {
        long start = p.StartTime?.UtcTicks ?? 0;
        if (_paths.TryGetValue(p.Pid, out var hit) && hit.Start == start) return hit.Path;
        string? path = p.ImagePath;
        if (path is null)
        {
            try { path = DemoData.Active ? DemoPath(p.Name) : ProcessDetailsProvider.ImagePath(p.Pid); }
            catch (Exception) { path = null; }
        }
        _paths[p.Pid] = (start, path);
        return path;
    }

    /// <summary>In a demo, a Windows process's real file if it is on this PC (for its real icon
    /// and description); the made-up third-party ones have none.</summary>
    private static string? DemoPath(string name)
    {
        if (!ProcessGrouping.WindowsNames.Contains(name) && !name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var dir in new[] { Path.Combine(win, "System32"), win })
        {
            string f = Path.Combine(dir, name);
            if (File.Exists(f)) return f;
        }
        return null;
    }

    /// <summary>Forget the PIDs that are gone, so the cache does not grow for ever.</summary>
    public void Prune(IReadOnlyList<ProcessInfo> alive)
    {
        if (_paths.Count < alive.Count + 64) return;
        var live = alive.Select(p => p.Pid).ToHashSet();
        foreach (var pid in _paths.Keys.Where(k => !live.Contains(k)).ToList()) _paths.Remove(pid);
    }

    /// <summary>The friendly name to show for an executable: its file description when there is
    /// a useful one, else the executable name. Starts loading the description if it is new.</summary>
    public string DisplayName(string exeName, string? path)
    {
        if (path is null)
            return DemoData.Active && DemoNames.TryGetValue(exeName, out var demo) ? demo : exeName;
        if (_descriptions.TryGetValue(path, out var desc)) return desc ?? exeName;
        if (_describing.Add(path))
        {
            Capture();
            string p = path;
            _ = Task.Run(() =>
            {
                string? d = null;
                try
                {
                    var fi = FileVersionInfo.GetVersionInfo(p);
                    d = string.IsNullOrWhiteSpace(fi.FileDescription) ? null : fi.FileDescription.Trim();
                }
                catch (Exception) { /* unreadable: keep the exe name */ }
                _ui?.TryEnqueue(() =>
                {
                    _descriptions[p] = d;
                    _describing.Remove(p);
                    PostChanged();
                });
            });
        }
        return DemoData.Active && DemoNames.TryGetValue(exeName, out var dn) ? dn : exeName;
    }

    /// <summary>The icon for an image path, or null (draw a monogram) while it loads or when the
    /// file has none.</summary>
    public ImageSource? IconOf(string? path)
    {
        if (path is null) return null;
        if (_icons.TryGetValue(path, out var icon)) return icon;
        if (_iconQueued.Add(path))
        {
            Capture();
            _iconQueue.Enqueue(path);
            if (!_iconLoopRunning) _ = LoadIconsAsync();
        }
        return null;
    }

    /// <summary>Loads queued icons one at a time on the UI thread (BitmapImage must be made
    /// there); the file and thumbnail calls themselves are asynchronous.</summary>
    private async Task LoadIconsAsync()
    {
        _iconLoopRunning = true;
        try
        {
            while (_iconQueue.Count > 0)
            {
                string path = _iconQueue.Dequeue();
                ImageSource? source = null;
                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(path);
                    using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 32, ThumbnailOptions.UseCurrentScale);
                    if (thumb is not null && thumb.Size > 0)
                    {
                        var bmp = new BitmapImage { DecodePixelWidth = 32 };
                        await bmp.SetSourceAsync(thumb);
                        source = bmp;
                    }
                }
                catch (Exception)
                {
                    // Access denied or no icon: the monogram stays.
                }
                _icons[path] = source;
                _iconQueued.Remove(path);
                PostChanged();
            }
        }
        finally
        {
            _iconLoopRunning = false;
        }
    }

    private void Capture() => _ui ??= DispatcherQueue.GetForCurrentThread();

    /// <summary>One Changed per burst: a page opening asks for a hundred icons at once.</summary>
    private void PostChanged()
    {
        if (_changePosted || _ui is null) return;
        _changePosted = true;
        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            _changePosted = false;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        timer.Start();
    }

    // ---- monograms -------------------------------------------------------

    private static readonly Color[] MonogramColors =
    [
        Color.FromArgb(0xFF, 0x4C, 0x8B, 0xF5), Color.FromArgb(0xFF, 0xA9, 0x6B, 0xF0),
        Color.FromArgb(0xFF, 0x3F, 0xB9, 0x50), Color.FromArgb(0xFF, 0xE0, 0x9B, 0x3A),
        Color.FromArgb(0xFF, 0x33, 0xB0, 0xA6), Color.FromArgb(0xFF, 0xE0, 0x5F, 0x8A),
        Color.FromArgb(0xFF, 0x6C, 0x7A, 0xE0), Color.FromArgb(0xFF, 0xC0, 0x7A, 0x4C),
    ];

    private static readonly SolidColorBrush?[] MonogramBrushes = new SolidColorBrush?[MonogramColors.Length];

    /// <summary>A steady colour per name, for the letter tile drawn when there is no icon.</summary>
    public static SolidColorBrush MonogramBrush(string name)
    {
        int h = 17;
        foreach (char c in name.ToLowerInvariant()) h = unchecked(h * 31 + c);
        int i = (int)((uint)h % (uint)MonogramColors.Length);
        return MonogramBrushes[i] ??= new SolidColorBrush(MonogramColors[i]);
    }

    public static string Monogram(string name)
    {
        foreach (char c in name)
            if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
        return "?";
    }

    public static readonly SolidColorBrush Transparent = new(Colors.Transparent);
}
