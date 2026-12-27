using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PowerX.App.Services;

/// <summary>Puts the keyboard focus on a control that took the place of the one that had it, when a
/// list was built again. Left to itself the focus goes to the first control of the window.</summary>
internal static class FocusReturn
{
    /// <summary>Focus <paramref name="control"/>, which may only just have been added to the page: a
    /// control takes the focus once it is loaded.</summary>
    public static void To(Control control, FocusState state = FocusState.Programmatic)
    {
        if (control.IsLoaded) { control.Focus(state); return; }
        void Loaded(object s, RoutedEventArgs e)
        {
            control.Loaded -= Loaded;
            control.Focus(state);
        }
        control.Loaded += Loaded;
    }
}
