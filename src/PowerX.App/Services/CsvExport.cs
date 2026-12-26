using System.Text;
using PowerX.Core.Diagnostics;

namespace PowerX.App.Services;

/// <summary>Writes a small CSV file from a header row and data rows, RFC-4180-ish quoting. Used by
/// the "Export" button on the list-heavy pages so a machine's data can leave PowerX as a file.</summary>
internal static class CsvExport
{
    /// <summary>
    /// The whole Export button: ask where to save, write the file, and say so in a dialog when
    /// that fails. Every page goes through here, so a file held open by Excel (a sharing
    /// violation) or a folder the user cannot write to is reported the same way everywhere,
    /// instead of being logged and dropped while the user believes the file was saved.
    /// <paramref name="rows"/> is enumerated only after a path was chosen.
    /// </summary>
    public static async Task SaveAsync(string page, string suggestedName, string dialogTitle,
                                       IReadOnlyList<string> header, Func<IEnumerable<IReadOnlyList<string>>> rows)
    {
        if (DemoData.RefuseChanges()) return;
        string? path;
        try
        {
            nint hwnd = App.Window is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : 0;
            path = NativeFileDialog.SaveFile(hwnd, suggestedName, "csv", dialogTitle);
        }
        catch (Exception ex)
        {
            App.Log($"{page}.Export", ex);
            await Dialogs.InfoAsync("Export failed", "Could not open the save dialog: " + ex.Message);
            return;
        }
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            Write(path, header, rows());
        }
        catch (Exception ex)
        {
            App.Log($"{page}.Export", ex);
            await Dialogs.InfoAsync("Export failed", FileSaveErrors.Describe(ex));
        }
    }

    public static void Write(string path, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', header.Select(Quote)));
        foreach (var row in rows)
            sb.AppendLine(string.Join(',', row.Select(Quote)));
        // Keep the UTF-8 signature for Excel even though SafeFile writes plain UTF-8.
        SafeFile.ReplaceText(path, "\uFEFF" + sb);
    }

    private static string Quote(string s)
    {
        s ??= "";
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;
    }
}
