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
        // Before the window exists, so the first frame already has the chosen accent.
        Services.AccentTheme.Apply();
        Window = new MainWindow();
        Window.Activate();
    }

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
