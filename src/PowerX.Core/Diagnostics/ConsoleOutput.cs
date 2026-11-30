using System.Runtime.InteropServices;
using System.Text;

namespace PowerX.Core.Diagnostics;

/// <summary>
/// How to decode what a Windows console tool writes into a redirected pipe.
/// <para>
/// Reading everything as UTF-8 garbled it. SFC writes UTF-16LE when its output is redirected, so
/// as UTF-8 every other byte was a NUL and the console showed "V e r i f i c a t i o n" or
/// nothing readable at all. DISM, chkdsk, ipconfig, netsh and the rest write in the OEM code page
/// of the hidden console they get (850, 437, 866... depending on the language of Windows), so
/// accented and Cyrillic text came out as replacement characters.
/// </para>
/// </summary>
public static class ConsoleOutput
{
    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    private static readonly Lazy<Encoding> Oem = new(() =>
    {
        try
        {
            // Code pages other than UTF-8/UTF-16/Latin-1 need the provider registered first.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            int cp = (int)GetOEMCP();
            return cp is 0 or 65001 ? new UTF8Encoding(false) : Encoding.GetEncoding(cp);
        }
        catch (Exception)
        {
            return new UTF8Encoding(false);
        }
    });

    /// <summary>The OEM code page of this machine (what a hidden console uses).</summary>
    public static Encoding OemEncoding => Oem.Value;

    /// <summary>True for tools that write UTF-16LE when redirected.</summary>
    internal static bool WritesUtf16(string file) =>
        Path.GetFileNameWithoutExtension(file).Equals("sfc", StringComparison.OrdinalIgnoreCase);

    /// <summary>The encoding to read <paramref name="file"/>'s output with.</summary>
    public static Encoding For(string file) =>
        WritesUtf16(file) ? new UnicodeEncoding(bigEndian: false, byteOrderMark: false) : OemEncoding;

    /// <summary>
    /// A line as it should be shown: NULs dropped (a UTF-16 tool read with the wrong width, or a
    /// stray one in a tool's padding, otherwise ends the TextBox's text early) and trailing
    /// spaces trimmed.
    /// </summary>
    public static string Clean(string line) =>
        (line.Contains('\0') ?line.Replace("\0", "") : line).TrimEnd();
}
