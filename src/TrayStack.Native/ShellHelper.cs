using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TrayStack.Native;

/// <summary>
/// Win32 Shell utilities for known folders, native file/folder icon extraction,
/// IShellItemImageFactory thumbnails, and natural string sorting.
/// </summary>
public static class ShellHelper
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_SMALLICON = 0x000000001;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        ref SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        out IShellItemImageFactory ppv);

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [Flags]
    private enum SIIGBF : uint
    {
        SIIGBF_RESIZETOFIT = 0x00000000,
        SIIGBF_BIGGERSIZEOK = 0x00000001,
        SIIGBF_MEMORYONLY = 0x00000002,
        SIIGBF_ICONONLY = 0x00000004,
        SIIGBF_THUMBNAILONLY = 0x00000008,
        SIIGBF_INCACHEONLY = 0x00000010
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    private const int MaxThumbnailCacheSize = 100;
    private static readonly Guid IidShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private static readonly object ThumbnailCacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Value)>> ThumbnailCacheMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, ImageSource Value)> ThumbnailCacheLru = new();
    private static readonly HashSet<string> PreviewableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tiff", ".tif", ".ico", ".heic",
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".pdf"
    };

    /// <summary>
    /// Natural Windows Explorer string comparison (e.g., "file2" before "file10").
    /// </summary>
    public static int CompareLogical(string? x, string? y) =>
        StrCmpLogicalW(x ?? string.Empty, y ?? string.Empty);

    /// <summary>
    /// Resolves the user's Windows Downloads folder path.
    /// </summary>
    public static string GetDownloadsPath()
    {
        IntPtr outPath = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(FolderIdDownloads, 0, IntPtr.Zero, out outPath) == 0 && outPath != IntPtr.Zero)
            {
                string? path = Marshal.PtrToStringUni(outPath);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return path;
                }
            }
        }
        finally
        {
            if (outPath != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(outPath);
            }
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>
    /// Extracts the native Windows Shell icon for a file or directory as a frozen WPF ImageSource.
    /// </summary>
    public static ImageSource? GetIcon(string path, bool isDirectory, bool largeIcon = false)
    {
        var shinfo = new SHFILEINFO();
        uint flags = SHGFI_ICON | (largeIcon ? SHGFI_LARGEICON : SHGFI_SMALLICON);

        IntPtr hImg = SHGetFileInfo(path, 0, ref shinfo, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        if (hImg == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero)
        {
            uint attr = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            hImg = SHGetFileInfo(path, attr, ref shinfo, (uint)Marshal.SizeOf<SHFILEINFO>(), flags | SHGFI_USEFILEATTRIBUTES);
        }

        if (hImg == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero) return null;

        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                shinfo.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            DestroyIcon(shinfo.hIcon);
        }
    }

    /// <summary>
    /// Resolves a relative or absolute icon path against AppContext.BaseDirectory.
    /// </summary>
    public static string ResolveIconPath(string iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return string.Empty;
        return Path.IsPathRooted(iconPath)
            ? iconPath
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, iconPath));
    }

    /// <summary>
    /// Loads a custom icon from a local .ico, .png, or .exe file as a frozen high-resolution ImageSource.
    /// Supports both relative paths (e.g., icons/{guid}.png) and legacy absolute paths.
    /// </summary>
    public static ImageSource? LoadCustomIcon(string iconPath)
    {
        string resolvedPath = ResolveIconPath(iconPath);
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
        {
            return null;
        }

        string ext = Path.GetExtension(resolvedPath).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".ico")
        {
            try
            {
                var decoder = BitmapDecoder.Create(
                    new Uri(resolvedPath, UriKind.Absolute),
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);

                BitmapFrame? bestFrame = decoder.Frames
                    .OrderByDescending(f => f.PixelWidth * f.PixelHeight)
                    .FirstOrDefault();

                if (bestFrame != null)
                {
                    bestFrame.Freeze();
                    return bestFrame;
                }
            }
            catch
            {
                // Fall back to Shell icon extraction below.
            }
        }

        return GetIcon(resolvedPath, isDirectory: false, largeIcon: true);
    }

    /// <summary>
    /// Converts a source icon/image/exe into a standard PNG file capped at maxSize x maxSize pixels.
    /// </summary>
    public static bool SaveIconAsPng(string sourcePath, string destPngPath, int maxSize = 128)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return false;

        ImageSource? loaded = LoadCustomIcon(sourcePath);
        if (loaded is not BitmapSource bitmap) return false;

        try
        {
            BitmapSource output = bitmap;
            if (bitmap.PixelWidth > maxSize || bitmap.PixelHeight > maxSize)
            {
                double scale = Math.Min((double)maxSize / bitmap.PixelWidth, (double)maxSize / bitmap.PixelHeight);
                var scaled = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
                scaled.Freeze();
                output = scaled;
            }

            string? dir = Path.GetDirectoryName(destPngPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(output));
            using FileStream fs = File.Create(destPngPath);
            encoder.Save(fs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Returns true if the file extension is an image, video, or document type that benefits from shell thumbnails.
    /// </summary>
    public static bool IsPreviewableFile(string path, bool isDirectory)
    {
        if (isDirectory) return false;
        string ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && PreviewableExtensions.Contains(ext);
    }

    /// <summary>
    /// Clears all cached thumbnails from memory.
    /// </summary>
    public static void ClearThumbnailCache()
    {
        lock (ThumbnailCacheLock)
        {
            ThumbnailCacheMap.Clear();
            ThumbnailCacheLru.Clear();
        }
    }

    /// <summary>
    /// Asynchronously extracts a high-DPI thumbnail using Win32 IShellItemImageFactory with in-memory caching,
    /// falling back to the standard shell icon if thumbnail extraction fails.
    /// </summary>
    public static Task<ImageSource?> GetThumbnailAsync(string path, int pixelSize, bool isDirectory, long versionKey = 0)
    {
        int clampedSize = Math.Clamp(pixelSize, 16, 128);
        string cacheKey = $"{path}|{clampedSize}|{versionKey}";

        lock (ThumbnailCacheLock)
        {
            if (ThumbnailCacheMap.TryGetValue(cacheKey, out var node))
            {
                ThumbnailCacheLru.Remove(node);
                ThumbnailCacheLru.AddFirst(node);
                return Task.FromResult<ImageSource?>(node.Value.Value);
            }
        }

        return Task.Run(() =>
        {
            ImageSource? result = TryExtractShellThumbnail(path, clampedSize);
            if (result == null)
            {
                result = GetIcon(path, isDirectory, largeIcon: clampedSize >= 32);
            }

            if (result != null)
            {
                lock (ThumbnailCacheLock)
                {
                    if (!ThumbnailCacheMap.ContainsKey(cacheKey))
                    {
                        var newNode = new LinkedListNode<(string Key, ImageSource Value)>((cacheKey, result));
                        ThumbnailCacheLru.AddFirst(newNode);
                        ThumbnailCacheMap[cacheKey] = newNode;

                        while (ThumbnailCacheMap.Count > MaxThumbnailCacheSize && ThumbnailCacheLru.Last is { } oldest)
                        {
                            ThumbnailCacheLru.RemoveLast();
                            ThumbnailCacheMap.Remove(oldest.Value.Key);
                        }
                    }
                }
            }

            return result;
        });
    }

    private static ImageSource? TryExtractShellThumbnail(string path, int pixelSize)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, IidShellItemImageFactory, out factory);
            if (hr != 0 || factory == null) return null;

            var size = new SIZE { cx = pixelSize, cy = pixelSize };
            hr = factory.GetImage(size, SIIGBF.SIIGBF_BIGGERSIZEOK | SIIGBF.SIIGBF_THUMBNAILONLY, out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                return null;
            }

            var bitmap = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
            {
                DeleteObject(hBitmap);
            }
            if (factory != null)
            {
                Marshal.ReleaseComObject(factory);
            }
        }
    }
}
