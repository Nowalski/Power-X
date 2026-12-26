using PowerX.Core.Debloat;

namespace PowerX.App.Services;

/// <summary>One removal batch across page visits. A new page waits for it before scanning.</summary>
internal static class DebloatSession
{
    public static Task<IReadOnlyList<AppRemovalResult>>? Current { get; private set; }
    public static bool Running => Current is { IsCompleted: false };

    public static Task<IReadOnlyList<AppRemovalResult>> RunAsync(
        AppInventory inventory, IReadOnlyList<InstalledApp> apps, Action<string> report)
    {
        if (Running || DemoData.Active) throw new InvalidOperationException("Cannot start app removal.");
        return Current = RemoveAsync();

        async Task<IReadOnlyList<AppRemovalResult>> RemoveAsync()
        {
            var results = new List<AppRemovalResult>();
            foreach (var app in apps)
            {
                report($"Removing {app.DisplayName} ({results.Count + 1} of {apps.Count})…");
                results.Add(await inventory.RemoveAsync(app));
            }
            return results;
        }
    }
}
