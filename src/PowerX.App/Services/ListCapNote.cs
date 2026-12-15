using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Services;

/// <summary>The <see cref="ListCap"/> note as the muted line a capped panel ends with.</summary>
internal static class ListCapNote
{
    /// <summary>Null when <paramref name="total"/> fits in <paramref name="shown"/>.</summary>
    public static TextBlock? Build(int shown, int total, string? hint = null) =>
        ListCap.Note(shown, total, hint) is { } text
            ? new TextBlock
            {
                Text = text,
                Style = (Style)Application.Current.Resources["MutedStyle"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            }
            : null;
}
