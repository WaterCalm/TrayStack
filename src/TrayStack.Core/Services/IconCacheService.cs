using System.IO;
using TrayStack.Native;

namespace TrayStack.Core.Services;

/// <summary>
/// Manages portable local PNG icon caching under {AppContext.BaseDirectory}/icons/.
/// </summary>
public static class IconCacheService
{
    private const string IconsFolderName = "icons";

    private static string IconsDirectory => Path.Combine(AppContext.BaseDirectory, IconsFolderName);

    /// <summary>
    /// Converts the selected icon/image/exe to a <=128px PNG in icons/, deletes any previous cached icon,
    /// and returns the portable relative path (e.g., "icons/{guid}.png").
    /// </summary>
    public static string? ImportIcon(string sourcePath, string? previousIconPath = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return null;
        }

        Directory.CreateDirectory(IconsDirectory);

        string fileName = $"{Guid.NewGuid():N}.png";
        string relativePath = $"{IconsFolderName}/{fileName}";
        string destPath = Path.Combine(IconsDirectory, fileName);

        if (!ShellHelper.SaveIconAsPng(sourcePath, destPath, maxSize: 128))
        {
            return null;
        }

        DeleteCachedIcon(previousIconPath);
        return relativePath;
    }

    /// <summary>
    /// Deletes a cached icon file only if it resides inside the managed icons/ directory.
    /// </summary>
    public static void DeleteCachedIcon(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return;

        try
        {
            string resolved = ShellHelper.ResolveIconPath(iconPath);
            string iconsDirFull = Path.GetFullPath(IconsDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (resolved.StartsWith(iconsDirFull, StringComparison.OrdinalIgnoreCase) && File.Exists(resolved))
            {
                File.Delete(resolved);
            }
        }
        catch
        {
            // Ignore file deletion errors (e.g., file in use).
        }
    }
}
