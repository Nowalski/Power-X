using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PowerX.Core.Processes;

/// <summary>
/// A program's own icon, as a PNG, for the Processes list. Read with the shell's documented
/// <c>SHDefExtractIcon</c> at the size asked for and copied out of GDI, so the App can show it with
/// a plain BitmapImage. Read-only; returns null when the file has no icon or can't be read.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe partial class ProcessIcons
{
    public static byte[]? ExtractPng(string path, int size = 32)
    {
        if (string.IsNullOrWhiteSpace(path) || size is < 8 or > 256) return null;
        nint icon = 0, small = 0;
        try
        {
            // nIconSize: low word the large size, high word the small size.
            uint sizes = (uint)size | ((uint)Math.Max(16, size / 2) << 16);
            if (SHDefExtractIconW(path, 0, 0, &icon, &small, sizes) != 0 || icon == 0) return null;
            var rgba = IconPixels(icon, out int w, out int h);
            return rgba is null ? null : Png.Encode(w, h, rgba);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (icon != 0) DestroyIcon(icon);
            if (small != 0) DestroyIcon(small);
        }
    }

    /// <summary>The icon's pixels as straight-alpha RGBA, top row first.</summary>
    private static byte[]? IconPixels(nint icon, out int w, out int h)
    {
        w = h = 0;
        ICONINFO info;
        if (!GetIconInfo(icon, &info)) return null;
        try
        {
            if (info.hbmColor == 0) return null;   // a monochrome icon: not worth drawing
            BITMAP bm;
            if (GetObjectW(info.hbmColor, sizeof(BITMAP), &bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
            w = bm.bmWidth;
            h = bm.bmHeight;
            var color = Dib(info.hbmColor, w, h);
            if (color is null) return null;

            bool hasAlpha = false;
            for (int i = 3; i < color.Length; i += 4)
                if (color[i] != 0) { hasAlpha = true; break; }

            // An old-style icon has no alpha: its mask says which pixels are transparent
            // (white in the mask, as GDI expands it to 32 bpp).
            byte[]? mask = hasAlpha || info.hbmMask == 0 ? null : Dib(info.hbmMask, w, h);

            var rgba = new byte[w * h * 4];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                rgba[i] = color[i + 2];       // DIB is BGRA
                rgba[i + 1] = color[i + 1];
                rgba[i + 2] = color[i];
                rgba[i + 3] = hasAlpha ? color[i + 3] : mask is not null && mask[i] != 0 ? (byte)0 : (byte)255;
            }
            return rgba;
        }
        finally
        {
            if (info.hbmColor != 0) DeleteObject(info.hbmColor);
            if (info.hbmMask != 0) DeleteObject(info.hbmMask);
        }
    }

    private static byte[]? Dib(nint bitmap, int w, int h)
    {
        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(BITMAPINFOHEADER),
            biWidth = w,
            biHeight = -h,          // top-down
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,      // BI_RGB
        };
        // Room for the header plus a colour table, which GDI may write for a 1 bpp source.
        byte* info = stackalloc byte[sizeof(BITMAPINFOHEADER) + 256 * 4];
        *(BITMAPINFOHEADER*)info = bmi;

        var pixels = new byte[w * h * 4];
        nint dc = GetDC(0);
        if (dc == 0) return null;
        try
        {
            fixed (byte* p = pixels)
                return GetDIBits(dc, bitmap, 0, (uint)h, p, info, 0) == h ? pixels : null;
        }
        finally
        {
            ReleaseDC(0, dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public nint bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHDefExtractIconW(string iconFile, int index, uint flags, nint* large, nint* small, uint iconSize);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(nint icon, ICONINFO* info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hwnd, nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial int GetObjectW(nint obj, int size, void* buffer);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, void* bits, void* info, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);
}

/// <summary>A minimal PNG writer: 8-bit RGBA, no interlace, zlib-compressed, filter 0.</summary>
public static class Png
{
    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (width <= 0 || height <= 0 || rgba.Length != width * height * 4)
            throw new ArgumentException("RGBA buffer does not match the size.", nameof(rgba));

        using var output = new MemoryStream();
        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> ihdr = stackalloc byte[13];
        WriteBE(ihdr, (uint)width);
        WriteBE(ihdr[4..], (uint)height);
        ihdr[8] = 8;    // bit depth
        ihdr[9] = 6;    // colour type: RGBA
        ihdr[10] = 0;   // deflate
        ihdr[11] = 0;   // adaptive filtering (each row says filter 0)
        ihdr[12] = 0;   // no interlace
        Chunk(output, "IHDR", ihdr);

        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            {
                int stride = width * 4;
                for (int y = 0; y < height; y++)
                {
                    z.WriteByte(0);
                    z.Write(rgba.Slice(y * stride, stride));
                }
            }
            Chunk(output, "IDAT", raw.ToArray());
        }
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> buf = stackalloc byte[4];
        WriteBE(buf, (uint)data.Length);
        s.Write(buf);
        Span<byte> typeBytes = stackalloc byte[4];
        for (int i = 0; i < 4; i++) typeBytes[i] = (byte)type[i];
        s.Write(typeBytes);
        s.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFFu, typeBytes), data) ^ 0xFFFFFFFFu;
        WriteBE(buf, crc);
        s.Write(buf);
    }

    private static void WriteBE(Span<byte> b, uint v)
    {
        b[0] = (byte)(v >> 24); b[1] = (byte)(v >> 16); b[2] = (byte)(v >> 8); b[3] = (byte)v;
    }

    private static readonly uint[] CrcTable = MakeTable();

    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
