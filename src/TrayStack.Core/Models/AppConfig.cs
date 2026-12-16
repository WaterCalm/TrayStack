namespace TrayStack.Core.Models;

public enum StackSortField
{
    ModifiedTime,
    CreationTime,
    Name,
    FileType,
    FileSize
}

public enum StackViewMode
{
    List,
    Grid
}

public enum RecycleBinDisplayMode
{
    Auto,
    AlwaysEmpty,
    AlwaysFull
}

public enum DockItemKind
{
    Folder,
    RecycleBin,
    AppGroup,
    QuickAction
}

public enum QuickActionType
{
    LockScreen,
    ToggleMute,
    ClipboardHistory,
    ToggleDesktop,
    CustomCommand
}

public sealed class AppDrawerItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool IsQuickAction { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string? CustomIconPath { get; set; }
    public QuickActionType ActionType { get; set; } = QuickActionType.LockScreen;
    public string CommandText { get; set; } = string.Empty;
    public bool RunSilent { get; set; } = true;
}

public sealed class RecycleBinConfig
{
    public bool IsVisible { get; set; } = true;
    public RecycleBinDisplayMode DisplayMode { get; set; } = RecycleBinDisplayMode.Auto;
    public string? CustomEmptyIconPath { get; set; }
    public string? CustomFullIconPath { get; set; }
}

/// <summary>
/// Configuration for an individual pinned item (folder stack, Recycle Bin, app group, or quick action) on the taskbar.
/// </summary>
public sealed class FolderStackConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DockItemKind Kind { get; set; } = DockItemKind.Folder;
    public bool IsRecycleBin { get; set; }
    public string FolderPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? CustomIconPath { get; set; }

    // App Group members
    public List<AppDrawerItem> Apps { get; set; } = new();

    // Standalone Quick Action settings
    public QuickActionType ActionType { get; set; } = QuickActionType.LockScreen;
    public string CommandText { get; set; } = string.Empty;
    public bool RunSilent { get; set; } = true;

    /// <summary>
    /// Null means follow global MaxStackItems; 0 means unlimited.
    /// </summary>
    public int? MaxItemsOverride { get; set; }

    /// <summary>
    /// Null means follow global DefaultSortField.
    /// </summary>
    public StackSortField? SortFieldOverride { get; set; }

    /// <summary>
    /// Null means follow global DefaultSortDescending.
    /// </summary>
    public bool? SortDescendingOverride { get; set; }

    /// <summary>
    /// Null means follow global FoldersFirst.
    /// </summary>
    public bool? FoldersFirstOverride { get; set; }
}

/// <summary>
/// Portable application configuration persisted to config.json.
/// </summary>
public sealed class AppConfig
{
    public double HorizontalOffset { get; set; }

    /// <summary>
    /// Initial viewport visible item count (0 = max screen height).
    /// </summary>
    public int MaxStackItems { get; set; } = 50;

    public StackSortField DefaultSortField { get; set; } = StackSortField.ModifiedTime;
    public bool DefaultSortDescending { get; set; } = true;
    public bool FoldersFirst { get; set; } = true;
    public StackViewMode ViewMode { get; set; } = StackViewMode.List;
    public bool ShowFileThumbnails { get; set; } = true;

    public bool HoverZoomEnabled { get; set; } = true;
    public double HoverZoomScale { get; set; } = 1.35;
    public bool ShowHoverLabel { get; set; } = true;

    public bool ShowCollapseButton { get; set; } = true;
    public bool EnableMiddleClickCollapse { get; set; } = true;
    public string CollapsedStyle { get; set; } = "Arrow";
    public bool AutoCollapseOnTaskbarOverlap { get; set; } = false;

    public string DockBackgroundColor { get; set; } = "#1E2025";
    public double DockBackgroundOpacity { get; set; } = 0.0;
    public string HoverHighlightColor { get; set; } = "#FFFFFF";
    public double HoverHighlightOpacity { get; set; } = 0.14;

    public bool EnableSubfolderHoverExpand { get; set; } = true;
    public int MaxSubfolderExpandDepth { get; set; } = 3;

    public double IconSize { get; set; } = 28.0;
    public double IconSpacing { get; set; } = 6.0;
    public double HoverLabelSpacing { get; set; } = 6.0;
    public double FlyoutSpacing { get; set; } = 8.0;

    public bool AutoDockWidth { get; set; } = true;
    public double ManualDockWidth { get; set; } = 160.0;

    public bool LockToTaskbar { get; set; } = true;
    public double FloatingX { get; set; } = -1;
    public double FloatingY { get; set; } = -1;
    public double FloatingIdleOpacity { get; set; } = 0.35;
    public double FloatingHoverOpacity { get; set; } = 1.0;

    public RecycleBinConfig RecycleBin { get; set; } = new();
    public List<FolderStackConfig> Folders { get; set; } = new();

    /// <summary>
    /// Legacy Phase 1 field kept for seamless migration.
    /// </summary>
    public string? DownloadsPath { get; set; }
}
