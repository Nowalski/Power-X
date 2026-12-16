using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PowerX.App.Services;

/// <summary>
/// The one way to show a ContentDialog.
/// <para>
/// WinUI allows only one ContentDialog open per window, and throws if a second is shown while
/// one is up (a double click, or a background job finishing while a confirm is open). A dialog
/// raised after background work also often belongs to a page the user has since left: that
/// page's XamlRoot is null, and ShowAsync on it throws. Both used to surface as crashes out of
/// async void handlers. Here dialogs wait their turn, fall back to the main window's XamlRoot
/// when the page's is gone, and a failure is logged instead of thrown.
/// </para>
/// </summary>
internal static class Dialogs
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Show <paramref name="dialog"/> once any dialog before it has closed. Returns
    /// None when it could not be shown at all.</summary>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        await Gate.WaitAsync();
        try
        {
            // The page that built the dialog may be gone by now; the window outlives it.
            if (dialog.XamlRoot is null && App.Window?.Content?.XamlRoot is { } root)
                dialog.XamlRoot = root;
            if (dialog.XamlRoot is null) return ContentDialogResult.None;
            // A ContentDialog lives in the popup layer, outside the window's root element, so it
            // followed Windows' theme rather than the one picked in Settings.
            if (dialog.RequestedTheme == ElementTheme.Default && dialog.XamlRoot.Content is FrameworkElement themed)
                dialog.RequestedTheme = themed.ActualTheme;
            return await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            App.Log("Dialogs", ex);
            return ContentDialogResult.None;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>A message with an OK button.</summary>
    public static Task InfoAsync(string title, string? text, XamlRoot? root = null) =>
        ShowAsync(new ContentDialog
        {
            Title = title, Content = text ?? "", CloseButtonText = "OK", XamlRoot = Usable(root),
        });

    /// <summary>
    /// Ask before doing something. True only when the user pressed <paramref name="primary"/>.
    /// A <paramref name="destructive"/> question puts the default on Cancel, so Enter does not
    /// confirm it by accident.
    /// </summary>
    public static async Task<bool> ConfirmAsync(string title, object? text, string primary = "Continue",
                                                bool destructive = false, XamlRoot? root = null) =>
        await ShowAsync(new ContentDialog
        {
            Title = title, Content = text ?? "",
            PrimaryButtonText = primary, CloseButtonText = "Cancel",
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
            XamlRoot = Usable(root),
        }) == ContentDialogResult.Primary;

    /// <summary>A page's XamlRoot while it is still in the window, else the window's.</summary>
    private static XamlRoot? Usable(XamlRoot? root) => root ?? App.Window?.Content?.XamlRoot;
}
