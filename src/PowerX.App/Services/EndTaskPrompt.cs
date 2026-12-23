using Microsoft.UI.Xaml;
using PowerX.Core.Processes;

namespace PowerX.App.Services;

/// <summary>"End this program?" for the pages that show programs by what they hold open (a file, a
/// port). The Processes page has its own, for groups and trees.</summary>
internal static class EndTaskPrompt
{
    /// <summary>Asks, then ends the process that had this ID at <paramref name="startedAt"/>. True
    /// when it is gone. A critical Windows process is never ended from here.</summary>
    public static async Task<bool> EndAsync(int pid, string name, long startedAt, XamlRoot root)
    {
        if (DemoData.Active)
        {
            await Dialogs.InfoAsync("Demo mode", "This is sample data, so nothing was changed.", root);
            return false;
        }
        if (pid == Environment.ProcessId)
        {
            await Dialogs.InfoAsync("This is PowerX itself", "Close its window instead of ending it here.", root);
            return false;
        }
        if (ProcessActions.IsCritical(pid))
        {
            await Dialogs.InfoAsync($"{name} is a critical Windows process", "Ending it makes Windows stop or restart immediately, so PowerX does not do that here.", root);
            return false;
        }
        if (AppSettings.Current.ConfirmProcessActions
            && !await Dialogs.ConfirmAsync($"End {name}?", "Unsaved work in this program will be lost.", "End task", destructive: true, root)) return false;
        var result = await Task.Run(() => ProcessActions.EndTask(pid, startedAt));
        if (ProcessActions.Ended(result)) return true;
        await Dialogs.InfoAsync("Could not end task", result.Message ?? "Unknown error.", root);
        return false;
    }
}
