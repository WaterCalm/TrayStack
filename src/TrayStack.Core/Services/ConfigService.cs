using System.IO;
using System.Text.Json;
using TrayStack.Core.Models;
using TrayStack.Native;

namespace TrayStack.Core.Services;

/// <summary>
/// Loads and persists <see cref="AppConfig"/> to a portable local config.json file.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _configPath;

    public ConfigService(string? configPath = null)
    {
        _configPath = configPath ?? Path.Combine(AppContext.BaseDirectory, "config.json");
    }

    public AppConfig Load()
    {
        AppConfig config;
        try
        {
            if (File.Exists(_configPath))
            {
                string json = File.ReadAllText(_configPath);
                config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
            }
            else
            {
                config = new AppConfig();
            }
        }
        catch
        {
            config = new AppConfig();
        }

        EnsureDefaults(config);
        return config;
    }

    private static void EnsureDefaults(AppConfig config)
    {
        config.Folders ??= new List<FolderStackConfig>();
        config.RecycleBin ??= new RecycleBinConfig();

        if (config.IconSize is < 16 or > 40) config.IconSize = 28.0;
        if (config.IconSpacing is < 0 or > 24) config.IconSpacing = 6.0;
        config.HoverLabelSpacing = Math.Clamp(config.HoverLabelSpacing, 0.0, 24.0);
        config.FlyoutSpacing = Math.Clamp(config.FlyoutSpacing, 0.0, 24.0);
        if (config.MaxStackItems < 0) config.MaxStackItems = 50;
        if (config.HoverZoomScale is < 1.05 or > 2.0) config.HoverZoomScale = 1.35;
        if (config.MaxSubfolderExpandDepth is < 1 or > 5) config.MaxSubfolderExpandDepth = 3;
        config.DockBackgroundOpacity = Math.Clamp(config.DockBackgroundOpacity, 0.0, 1.0);
        config.HoverHighlightOpacity = Math.Clamp(config.HoverHighlightOpacity, 0.0, 1.0);
        if (config.ManualDockWidth is < 60 or > 800) config.ManualDockWidth = 160.0;
        config.FloatingIdleOpacity = Math.Clamp(config.FloatingIdleOpacity, 0.1, 1.0);
        config.FloatingHoverOpacity = Math.Clamp(config.FloatingHoverOpacity, 0.2, 1.0);
        if (string.IsNullOrWhiteSpace(config.DockBackgroundColor)) config.DockBackgroundColor = "#1E2025";
        if (string.IsNullOrWhiteSpace(config.HoverHighlightColor)) config.HoverHighlightColor = "#FFFFFF";
        if (config.CollapsedStyle is not ("Arrow" or "Bar")) config.CollapsedStyle = "Arrow";

        if (config.Folders.Count == 0)
        {
            string downloads = !string.IsNullOrWhiteSpace(config.DownloadsPath)
                ? config.DownloadsPath
                : ShellHelper.GetDownloadsPath();

            config.Folders.Add(new FolderStackConfig
            {
                FolderPath = downloads,
                DisplayName = "下载"
            });
        }

        if (!config.Folders.Any(f => f.IsRecycleBin || f.Kind == DockItemKind.RecycleBin))
        {
            config.Folders.Add(new FolderStackConfig
            {
                Kind = DockItemKind.RecycleBin,
                IsRecycleBin = true,
                DisplayName = "回收站"
            });
        }

        foreach (FolderStackConfig item in config.Folders)
        {
            item.Apps ??= new List<AppDrawerItem>();
            if (item.IsRecycleBin)
            {
                item.Kind = DockItemKind.RecycleBin;
            }
            else if (item.Kind == DockItemKind.RecycleBin)
            {
                item.IsRecycleBin = true;
            }
        }
    }

    public void Save(AppConfig config)
    {
        string? dir = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(_configPath, json);
    }
}
