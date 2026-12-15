using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PowerX.Core.Processes;
using Windows.Storage.Streams;

namespace PowerX.App.Services;

/// <summary>
/// Program icons for the Processes list, one per process name. The first time a name is asked
/// for, its image path is looked up and its icon read on a background thread; until then (and
/// for processes with no icon, such as System) the caller shows a monogram. Lives for the app's
/// lifetime: a few hundred small images at most.
/// </summary>
internal static class ProcessIconCache
{
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Pending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on the UI thread when an icon has been loaded.</summary>
    public static event EventHandler? IconLoaded;

    /// <summary>The icon for <paramref name="name"/>, or null while it loads or when there is
    /// none. Call on the UI thread.</summary>
    public static ImageSource? Get(string name, int pid)
    {
        if (Icons.TryGetValue(name, out var icon)) return icon;
        // Demo PIDs are made up and may belong to some other real process on this PC.
        if (DemoData.Active || pid <= 4 || !Pending.Add(name)) return null;

        var queue = DispatcherQueue.GetForCurrentThread();
        _ = Task.Run(() =>
        {
            byte[]? png = null;
            try
            {
                var path = ProcessDetailsProvider.ImagePath(pid);
                if (!string.IsNullOrEmpty(path)) png = ProcessIcons.ExtractPng(path, 32);
            }
            catch (Exception)
            {
                // no icon: the monogram stays
            }
            queue?.TryEnqueue(() => _ = Store(name, png));
        });
        return null;
    }

    private static async Task Store(string name, byte[]? png)
    {
        ImageSource? image = null;
        if (png is not null)
        {
            try
            {
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(png);
                    await writer.StoreAsync();
                    await writer.FlushAsync();
                    writer.DetachStream();
                }
                stream.Seek(0);
                var bitmap = new BitmapImage { DecodePixelWidth = 32, DecodePixelHeight = 32 };
                await bitmap.SetSourceAsync(stream);
                image = bitmap;
            }
            catch (Exception)
            {
                image = null;
            }
        }
        Icons[name] = image;
        Pending.Remove(name);
        if (image is not null) IconLoaded?.Invoke(null, EventArgs.Empty);
    }
}
