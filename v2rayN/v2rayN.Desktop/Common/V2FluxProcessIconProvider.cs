using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Extracts and caches executable shell icons on Windows as Avalonia bitmaps.
/// Returns null on non-Windows platforms or when an icon cannot be loaded.
/// </summary>
public static class V2FluxProcessIconProvider
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    private const int MaxCacheEntries = 256;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> CacheOrder = new();

    internal static int MaxCacheSize => MaxCacheEntries;
    internal static int CacheCount
    {
        get
        {
            lock (CacheLock) return Cache.Count;
        }
    }

    public static Bitmap? TryGetIcon(string? exePath)
    {
        if ((!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) || string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        lock (CacheLock)
        {
            if (Cache.TryGetValue(exePath, out var cached))
            {
                return cached;
            }
        }

        Bitmap? icon = null;
        try
        {
            if (OperatingSystem.IsWindows() && File.Exists(exePath))
            {
                icon = LoadWindowsIcon(exePath);
            }
            else if (OperatingSystem.IsMacOS())
            {
                icon = TryLoadMacOsAppIcon(exePath);
            }
        }
        catch
        {
            icon = null;
        }

        lock (CacheLock)
        {
            if (!Cache.ContainsKey(exePath))
            {
                while (Cache.Count >= MaxCacheEntries && CacheOrder.Count > 0)
                {
                    var oldest = CacheOrder.Dequeue();
                    Cache.Remove(oldest);
                }
                Cache[exePath] = icon;
                CacheOrder.Enqueue(exePath);
            }
            return Cache[exePath];
        }
    }

    private static Bitmap? LoadWindowsIcon(string exePath)
    {
        var shfi = new SHFILEINFO();
        var result = SHGetFileInfoW(
            exePath,
            0,
            out shfi,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_LARGEICON);
        if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
        {
            return null;
        }

        var hIcon = shfi.hIcon;
        var iconInfo = new ICONINFO();
        var hdc = IntPtr.Zero;
        try
        {
            if (!GetIconInfo(hIcon, out iconInfo) || iconInfo.hbmColor == IntPtr.Zero)
            {
                return null;
            }

            if (GetObject(iconInfo.hbmColor, Marshal.SizeOf<BITMAP>(), out var colorBmp) == 0
                || colorBmp.bmWidth <= 0
                || colorBmp.bmHeight <= 0)
            {
                return null;
            }

            var width = colorBmp.bmWidth;
            var height = colorBmp.bmHeight;
            var pixels = new byte[width * height * 4];

            hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero)
            {
                return null;
            }

            var bi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            if (GetDIBits(hdc, iconInfo.hbmColor, 0, (uint)height, pixels, ref bi, DIB_RGB_COLORS) == 0)
            {
                return null;
            }

            var hasAlpha = false;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            if (!hasAlpha)
            {
                ApplyMaskAlpha(hdc, iconInfo.hbmMask, width, height, pixels);
            }

            var wb = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Unpremul);
            using (var fb = wb.Lock())
            {
                var srcStride = width * 4;
                if (fb.RowBytes == srcStride)
                {
                    Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
                }
                else
                {
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(pixels, y * srcStride, fb.Address + (y * fb.RowBytes), srcStride);
                    }
                }
            }

            return wb;
        }
        finally
        {
            if (hdc != IntPtr.Zero)
            {
                ReleaseDC(IntPtr.Zero, hdc);
            }
            if (iconInfo.hbmColor != IntPtr.Zero)
            {
                DeleteObject(iconInfo.hbmColor);
            }
            if (iconInfo.hbmMask != IntPtr.Zero)
            {
                DeleteObject(iconInfo.hbmMask);
            }
            DestroyIcon(hIcon);
        }
    }

    private static void ApplyMaskAlpha(IntPtr hdc, IntPtr hbmMask, int width, int height, byte[] pixels)
    {
        if (hbmMask != IntPtr.Zero
            && GetObject(hbmMask, Marshal.SizeOf<BITMAP>(), out var maskBmp) != 0
            && maskBmp.bmWidth == width
            && maskBmp.bmHeight >= height)
        {
            var maskHeight = maskBmp.bmHeight;
            var maskPixels = new byte[width * maskHeight * 4];
            var maskInfo = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -maskHeight, // top-down; top `height` rows are the AND mask
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            if (GetDIBits(hdc, hbmMask, 0, (uint)maskHeight, maskPixels, ref maskInfo, DIB_RGB_COLORS) != 0)
            {
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i + 3] = maskPixels[i] == 0 ? (byte)0xFF : (byte)0x00;
                }
                return;
            }
        }

        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xFF;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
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
        public IntPtr bmBits;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, byte[]? lpvBits, ref BITMAPINFO lpbi, uint uUsage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private static Bitmap? TryLoadMacOsAppIcon(string exePath)
    {
        var normalized = exePath.Replace('\\', '/');
        var idx = normalized.IndexOf(".app/Contents/", StringComparison.OrdinalIgnoreCase);
        if (idx <= 0)
        {
            return null;
        }
        var resourcesDir = Path.Combine(normalized[..(idx + 4)], "Contents", "Resources");
        if (!Directory.Exists(resourcesDir))
        {
            return null;
        }

        var icon = ReadBundleIcon(resourcesDir)
            ?? Directory.EnumerateFiles(resourcesDir, "*.icns").FirstOrDefault()
            ?? Directory.EnumerateFiles(resourcesDir, "*.png").FirstOrDefault();
        if (icon is null) return null;
        if (icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(icon);
            return Bitmap.DecodeToWidth(stream, 32);
        }

        if (!File.Exists("/usr/bin/sips")) return null;

        var tempPng = Path.Combine(Path.GetTempPath(), $"v2flux-icon-{Guid.NewGuid():N}.png");
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/usr/bin/sips",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add("format");
            psi.ArgumentList.Add("png");
            psi.ArgumentList.Add("-Z");
            psi.ArgumentList.Add("32");
            psi.ArgumentList.Add(icon);
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(tempPng);
            if (RunIconTool(psi) is null || !File.Exists(tempPng)) return null;
            using var stream = File.OpenRead(tempPng);
            return new Bitmap(stream);
        }
        finally
        {
            try { if (File.Exists(tempPng)) File.Delete(tempPng); } catch { /* Best-effort cleanup. */ }
        }
    }

    private static string? ReadBundleIcon(string resources)
    {
        var plist = Path.Combine(Path.GetDirectoryName(resources)!, "Info.plist");
        if (!File.Exists(plist) || !File.Exists("/usr/bin/plutil")) return null;
        // plutil handles both binary and XML property lists.
        var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/plutil")
        {
            ArgumentList = { "-extract", "CFBundleIconFile", "raw", "-o", "-", plist },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var name = RunIconTool(psi)?.Trim();
        if (string.IsNullOrEmpty(name) || Path.GetFileName(name) != name) return null;
        var path = Path.Combine(resources, name);
        if (File.Exists(path)) return path;
        return File.Exists(path + ".icns") ? path + ".icns" : null;
    }

    private static string? RunIconTool(System.Diagnostics.ProcessStartInfo psi)
    {
        using var process = System.Diagnostics.Process.Start(psi);
        if (process is null) return null;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(1500))
        {
            ServiceLib.V2Flux.V2FluxProcessKiller.TryKillByPid(process.Id, Path.GetFileName(psi.FileName));
            return null;
        }
        Task.WhenAll(output, errors).GetAwaiter().GetResult();
        return process.ExitCode == 0 ? output.Result : null;
    }
}
