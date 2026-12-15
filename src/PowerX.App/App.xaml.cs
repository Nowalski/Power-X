using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace PowerX.App;

public partial class App : Application
{
    public static MainWindow? Window { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("Task", e.Exception); e.SetObserved(); };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ApplyAccent();
        Window = new MainWindow();
        Window.Activate();
    }

    private static readonly string[] AccentKeys =
    [
        "SystemAccentColor",
        "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
        "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
    ];

    /// <summary>
    /// Override the accent colour and its six tints in the app's resources, so a custom accent
    /// flows through every brush derived from them. "System" removes the overrides, which hands
    /// those keys back to Windows' own accent. At launch this runs before any brush resolves
    /// them; when the setting changes later, <see cref="MainWindow.RefreshThemeResources"/> makes
    /// the window resolve them again.
    /// </summary>
    internal static void ApplyAccent()
    {
        try
        {
            var res = Current.Resources;
            var hex = Services.AppSettings.Current.Accent;
            if (string.IsNullOrWhiteSpace(hex) || hex.Equals("System", StringComparison.OrdinalIgnoreCase)
                || !TryParseHex(hex, out var baseColor))
            {
                foreach (var key in AccentKeys)
                    if (res.ContainsKey(key)) res.Remove(key);
                return;
            }

            res["SystemAccentColor"] = baseColor;
            res["SystemAccentColorLight1"] = Mix(baseColor, 255, 0.20);
            res["SystemAccentColorLight2"] = Mix(baseColor, 255, 0.40);
            res["SystemAccentColorLight3"] = Mix(baseColor, 255, 0.60);
            res["SystemAccentColorDark1"] = Mix(baseColor, 0, 0.20);
            res["SystemAccentColorDark2"] = Mix(baseColor, 0, 0.40);
            res["SystemAccentColorDark3"] = Mix(baseColor, 0, 0.60);
        }
        catch (Exception ex) { Log("ApplyAccent", ex); }
    }

    private static bool TryParseHex(string hex, out Windows.UI.Color color)
    {
        color = default;
        hex = hex.TrimStart('#');
        if (hex.Length != 6 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v))
            return false;
        color = Windows.UI.Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    private static Windows.UI.Color Mix(Windows.UI.Color c, byte toward, double amount) => Windows.UI.Color.FromArgb(
        255,
        (byte)(c.R + (toward - c.R) * amount),
        (byte)(c.G + (toward - c.G) * amount),
        (byte)(c.B + (toward - c.B) * amount));

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // e.Message carries the XAML line/detail that e.Exception.ToString() omits.
        Log("UI", new Exception($"{e.Message}\n--- exception ---\n{e.Exception}", e.Exception));
        // keep the app alive so a single bad page can't take down the whole tool
        e.Handled = true;
    }

    internal static void Log(string source, Exception? ex)
    {
        if (ex is null) return;
        try
        {
            // PowerX runs elevated and this folder belongs to the user, so it is only written
            // after checking it is not a link planted to redirect the write (DataFolder).
            var dir = PowerX.Core.Diagnostics.DataFolder.Writable();
            if (dir is null)
            {
                Debug.WriteLine($"{source}: {ex} (not logged: the PowerX data folder failed its safety check)");
                return;
            }
            string file = Path.Combine(dir, "crash.log");
            // Keep the log bounded: once it passes 1 MB, the previous copy becomes crash.log.old.
            var info = new FileInfo(file);
            if (info.Exists && info.Length > 1_048_576)
                File.Move(file, file + ".old", overwrite: true);
            // Through SafeFile: a link planted at crash.log must not redirect this elevated write.
            PowerX.Core.Diagnostics.SafeFile.AppendAllText(file,
                $"[{DateTimeOffset.Now:o}] {source}: {ex}\n\n");
        }
        catch (Exception logEx)
        {
            Debug.WriteLine(logEx);
        }
    }
}
