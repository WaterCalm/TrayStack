using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TrayStack.Core.Models;
using TrayStack.Core.Services;
using TrayStack.Native;

namespace TrayStack.App;

public partial class StackFlyout : Window
{
    private sealed class StackItemViewModel : INotifyPropertyChanged
    {
        private ImageSource? _smallIcon;
        private ImageSource? _largeIcon;

        public required string Name { get; init; }
        public required string FullPath { get; init; }
        public required bool IsDirectory { get; init; }
        public required string ModifiedText { get; init; }
        public required Visibility SubfolderArrowVisibility { get; init; }
        public AppDrawerItem? DrawerItem { get; init; }

        public ImageSource? SmallIcon
        {
            get => _smallIcon;
            set
            {
                if (!ReferenceEquals(_smallIcon, value))
                {
                    _smallIcon = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SmallIcon)));
                }
            }
        }

        public ImageSource? LargeIcon
        {
            get => _largeIcon;
            set
            {
                if (!ReferenceEquals(_largeIcon, value))
                {
                    _largeIcon = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LargeIcon)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static readonly (StackSortField Field, bool Descending, string Label)[] QuickSortPresets =
    [
        (StackSortField.ModifiedTime, true, "修改时间 ↓"),
        (StackSortField.Name, false, "名称 ↑"),
        (StackSortField.FileSize, true, "大小 ↓"),
        (StackSortField.FileType, false, "类型 ↑"),
        (StackSortField.CreationTime, true, "创建时间 ↓")
    ];

    private readonly FolderStackConfig _folderConfig;
    private readonly AppConfig _appConfig;
    private readonly ConfigService _configService;
    private readonly FolderStackService _folderStackService;
    private readonly int _depth;
    private readonly StackFlyout? _parentFlyout;
    private readonly IntPtr _dockBarHwnd;
    private readonly Action? _onHoverChanged;
    private readonly Action? _onRecycleBinChanged;
    private readonly Rect _parentTriggerScreenRectPx;
    private readonly DispatcherTimer _hoverExpandTimer;
    private readonly DispatcherTimer? _autoCloseTimer;
    private readonly DispatcherTimer? _cascadeMonitorTimer;

    private IDisposable? _globalMouseHook;
    private DateTime? _outsideSinceUtc;
    private IntPtr _hwnd;
    private StackFlyout? _childFlyout;
    private StackItemViewModel? _pendingHoverItem;
    private ListBoxItem? _pendingHoverContainer;
    private ListBoxItem? _dragHighlightedContainer;
    private bool _isOpeningChild;

    private Point _dragStartPoint;
    private StackItemViewModel? _pressedItem;
    private bool _isDraggingOut;
    private bool _isRenaming;
    private bool _isClosing;
    private double _anchorBottomY;
    private bool _anchorToBottom;

    public static bool IsAnyShellMenuOpen { get; private set; }

    public StackFlyout(
        FolderStackConfig folderConfig,
        AppConfig appConfig,
        ConfigService configService,
        FolderStackService folderStackService,
        int depth = 0,
        StackFlyout? parentFlyout = null,
        IntPtr dockBarHwnd = default,
        Action? onHoverChanged = null,
        Rect parentTriggerScreenRectPx = default,
        Action? onRecycleBinChanged = null)
    {
        InitializeComponent();

        _folderConfig = folderConfig;
        _appConfig = appConfig;
        _configService = configService;
        _folderStackService = folderStackService;
        _depth = depth;
        _parentFlyout = parentFlyout;
        _dockBarHwnd = dockBarHwnd;
        _onHoverChanged = onHoverChanged;
        _onRecycleBinChanged = onRecycleBinChanged;
        _parentTriggerScreenRectPx = parentTriggerScreenRectPx;

        TitleText.Text = !string.IsNullOrWhiteSpace(folderConfig.DisplayName)
            ? folderConfig.DisplayName
            : Path.GetFileName(folderConfig.FolderPath.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name
                ? name
                : folderConfig.FolderPath;

        _hoverExpandTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _hoverExpandTimer.Tick += HoverExpandTimer_Tick;

        if (_depth >= 1)
        {
            _autoCloseTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _autoCloseTimer.Tick += AutoCloseTimer_Tick;
        }
        else
        {
            _cascadeMonitorTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _cascadeMonitorTimer.Tick += CascadeMonitorTimer_Tick;
        }

        ApplyViewModeAndViewportHeight();
        UpdateQuickSortLabel();

        SizeChanged += Window_SizeChanged;
        Activated += (_, _) => EnforceBelowDockBar();
        MouseEnter += (_, _) =>
        {
            CancelAutoCloseChain();
            _onHoverChanged?.Invoke();
            if (_folderConfig.Kind == DockItemKind.Folder &&
                !_isDraggingOut &&
                !IsAnyShellMenuOpen &&
                !IsAnyRenamingInChain() &&
                ShowActivated)
            {
                Activate();
                Keyboard.Focus(ItemsList);
            }
        };
        MouseLeave += (_, _) =>
        {
            ScheduleAutoClose();
            _onHoverChanged?.Invoke();
        };
        Closed += (_, _) =>
        {
            _hoverExpandTimer.Stop();
            _autoCloseTimer?.Stop();
            _cascadeMonitorTimer?.Stop();
            _globalMouseHook?.Dispose();
            _globalMouseHook = null;
            ItemsList.ItemsSource = null;
            _pressedItem = null;
            _pendingHoverItem = null;
            _pendingHoverContainer = null;
            _dragHighlightedContainer = null;
            if (_depth == 0)
            {
                MemoryHelper.ScheduleTrim();
            }
        };
        LoadItems();
    }

    private void EnsureGlobalMouseHook()
    {
        if (_depth != 0 || _globalMouseHook != null) return;
        _globalMouseHook = WindowHelper.RegisterGlobalMouseDownHook((hookX, hookY, curX, curY, hitRootHwnd) =>
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => HandleGlobalMouseDown(hookX, hookY, curX, curY, hitRootHwnd));
        });
    }

    private bool IsAnyFlyoutHwnd(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero) return false;
        StackFlyout? cur = GetRootFlyout();
        while (cur != null)
        {
            if (!cur._isClosing && cur.IsVisible)
            {
                IntPtr h = cur._hwnd != IntPtr.Zero ? cur._hwnd : new WindowInteropHelper(cur).Handle;
                if (h == targetHwnd) return true;
            }
            cur = cur._childFlyout;
        }
        return false;
    }

    private bool IsAnyRenamingInChain()
    {
        StackFlyout? cur = GetRootFlyout();
        while (cur != null)
        {
            if (cur._isRenaming) return true;
            cur = cur._childFlyout;
        }
        return false;
    }

    private void HandleGlobalMouseDown(int hookX, int hookY, int curX, int curY, IntPtr hitRootHwnd)
    {
        if (_isClosing || _isDraggingOut || IsAnyShellMenuOpen || IsAnyRenamingInChain()) return;

        // Primary check: top-level HWND match via WindowFromPoint + GetAncestor(GA_ROOT)
        if (hitRootHwnd != IntPtr.Zero && (hitRootHwnd == _dockBarHwnd || IsAnyFlyoutHwnd(hitRootHwnd)))
        {
            return;
        }

        // Fallback check: manual GetWindowRect bounds check using physical GetCursorPos
        if (WindowHelper.IsPointInWindow(_dockBarHwnd, curX, curY) || IsCursorInSelfOrDescendant(curX, curY))
        {
            return;
        }

        CloseCascadeChain();
    }

    private void CascadeMonitorTimer_Tick(object? sender, EventArgs e)
    {
        if (_depth != 0 || _isClosing || _childFlyout == null)
        {
            _cascadeMonitorTimer?.Stop();
            return;
        }
        if (IsAnyShellMenuOpen || IsAnyRenamingInChain()) return;

        var (px, py) = WindowHelper.GetCursorPositionPx();

        var chain = new List<StackFlyout>();
        StackFlyout? cur = _childFlyout;
        while (cur != null)
        {
            chain.Add(cur);
            cur = cur._childFlyout;
        }

        DateTime now = DateTime.UtcNow;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            StackFlyout child = chain[i];
            if (child._isClosing) continue;

            bool inSafeZone = child.IsCursorInSelfOrDescendant(px, py) ||
                              (!child._parentTriggerScreenRectPx.IsEmpty && child._parentTriggerScreenRectPx.Contains(px, py));

            if (inSafeZone)
            {
                child._outsideSinceUtc = null;
            }
            else
            {
                child._outsideSinceUtc ??= now;
                if ((now - child._outsideSinceUtc.Value).TotalMilliseconds >= 350)
                {
                    child.SafeClose();
                }
            }
        }

        if (_childFlyout == null)
        {
            _cascadeMonitorTimer?.Stop();
        }
    }

    public void ScheduleAutoClose()
    {
        if (_depth >= 1 && !_isClosing && _autoCloseTimer != null)
        {
            _outsideSinceUtc ??= DateTime.UtcNow;
            _autoCloseTimer.Stop();
            _autoCloseTimer.Start();
        }
    }

    public void CancelAutoCloseChain()
    {
        _outsideSinceUtc = null;
        _autoCloseTimer?.Stop();
        _parentFlyout?.CancelAutoCloseChain();
    }

    private bool IsCursorInSelfOrDescendant(int px, int py)
    {
        if (_isClosing || !IsVisible) return false;
        IntPtr hwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
        if (WindowHelper.IsPointInWindow(hwnd, px, py)) return true;
        return _childFlyout != null && _childFlyout.IsCursorInSelfOrDescendant(px, py);
    }

    private void AutoCloseTimer_Tick(object? sender, EventArgs e)
    {
        _autoCloseTimer?.Stop();
        if (_depth < 1 || _isClosing || IsAnyShellMenuOpen || IsAnyRenamingInChain()) return;

        var (px, py) = WindowHelper.GetCursorPositionPx();

        if (IsCursorInSelfOrDescendant(px, py) ||
            (!_parentTriggerScreenRectPx.IsEmpty && _parentTriggerScreenRectPx.Contains(px, py)))
        {
            return;
        }

        SafeClose();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowHelper.ConfigureDockWindowStyles(_hwnd, noActivate: !ShowActivated);
        EnforceBelowDockBar();
    }

    private void EnforceBelowDockBar()
    {
        if (_dockBarHwnd == IntPtr.Zero || _hwnd == IntPtr.Zero || _isClosing) return;
        WindowHelper.PlaceWindowBelow(_hwnd, _dockBarHwnd);
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (!_isClosing && _hwnd != IntPtr.Zero && _dockBarHwnd != IntPtr.Zero)
            {
                WindowHelper.PlaceWindowBelow(_hwnd, _dockBarHwnd);
            }
        });
    }

    public bool IsMouseOverChain()
    {
        if (IsMouseOver) return true;
        return _childFlyout != null && _childFlyout.IsVisible && _childFlyout.IsMouseOverChain();
    }

    public void SyncOpacityChain(double targetOpacity, bool immediate)
    {
        if (_isClosing) return;

        if (immediate)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = targetOpacity;
        }
        else
        {
            var anim = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, anim);
        }

        _childFlyout?.SyncOpacityChain(targetOpacity, immediate);
    }

    public void ShowAnchoredAbove(double anchorCenterXDip, double anchorBottomDip, bool showActivated = true)
    {
        _anchorBottomY = anchorBottomDip;
        _anchorToBottom = true;
        ShowActivated = showActivated;

        Opacity = 0;
        Show();
        UpdateLayout();

        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight;

        double targetLeft = anchorCenterXDip - (width / 2.0);
        double maxLeft = SystemParameters.WorkArea.Right - width - 4.0;
        if (targetLeft > maxLeft) targetLeft = maxLeft;
        if (targetLeft < 4.0) targetLeft = 4.0;

        Left = targetLeft;
        Top = Math.Max(4.0, _anchorBottomY - height);
        Opacity = _appConfig.LockToTaskbar ? 1.0 : _appConfig.FloatingHoverOpacity;

        if (showActivated)
        {
            Activate();
            Keyboard.Focus(ItemsList);
        }
        EnforceBelowDockBar();
        EnsureGlobalMouseHook();
    }

    /// <summary>
    /// Opens the flyout expanding downward below the dock icon when floating in the top half of the screen.
    /// </summary>
    public void ShowAnchoredBelow(double anchorCenterXDip, double anchorTopDip, bool showActivated = true)
    {
        _anchorToBottom = false;
        ShowActivated = showActivated;

        Opacity = 0;
        Show();
        UpdateLayout();

        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight;
        Rect workArea = SystemParameters.WorkArea;

        double targetLeft = anchorCenterXDip - (width / 2.0);
        targetLeft = Math.Clamp(targetLeft, workArea.Left + 4.0, Math.Max(workArea.Left + 4.0, workArea.Right - width - 4.0));

        double maxTop = Math.Max(workArea.Top + 4.0, workArea.Bottom - height - 4.0);
        Left = targetLeft;
        Top = Math.Clamp(anchorTopDip, workArea.Top + 4.0, maxTop);
        Opacity = _appConfig.LockToTaskbar ? 1.0 : _appConfig.FloatingHoverOpacity;

        if (showActivated)
        {
            Activate();
            Keyboard.Focus(ItemsList);
        }
        EnforceBelowDockBar();
        EnsureGlobalMouseHook();
    }

    /// <summary>
    /// Positions a cascaded child flyout beside the parent folder item while keeping it inside WorkingArea.
    /// </summary>
    public void ShowCascadedBeside(Rect anchorItemScreenDip, bool showActivated = true)
    {
        _anchorToBottom = false;
        ShowActivated = showActivated;

        Opacity = 0;
        Show();
        UpdateLayout();

        double childW = ActualWidth > 0 ? ActualWidth : Width;
        double childH = ActualHeight;
        Rect workArea = SystemParameters.WorkArea;

        double rightSpace = workArea.Right - anchorItemScreenDip.Right;
        double leftSpace = anchorItemScreenDip.Left - workArea.Left;

        double targetLeft;
        if (rightSpace >= childW - 6.0)
        {
            targetLeft = anchorItemScreenDip.Right - 6.0;
        }
        else if (leftSpace >= childW - 6.0)
        {
            targetLeft = anchorItemScreenDip.Left - childW + 6.0;
        }
        else if (rightSpace >= leftSpace)
        {
            targetLeft = workArea.Right - childW - 4.0;
        }
        else
        {
            targetLeft = workArea.Left + 4.0;
        }

        targetLeft = Math.Clamp(targetLeft, workArea.Left + 4.0, Math.Max(workArea.Left + 4.0, workArea.Right - childW - 4.0));

        double targetTop = anchorItemScreenDip.Top - 8.0;
        double maxTop = Math.Max(workArea.Top + 4.0, workArea.Bottom - childH - 4.0);
        targetTop = Math.Clamp(targetTop, workArea.Top + 4.0, maxTop);

        Left = targetLeft;
        Top = targetTop;
        Opacity = _appConfig.LockToTaskbar ? 1.0 : _appConfig.FloatingHoverOpacity;

        if (showActivated)
        {
            Activate();
            Keyboard.Focus(ItemsList);
        }
        EnforceBelowDockBar();
        EnsureGlobalMouseHook();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_anchorToBottom && _anchorBottomY > 0 && e.HeightChanged)
        {
            Top = Math.Max(4.0, _anchorBottomY - ActualHeight);
        }
    }

    private void SafeClose(string reason = "SafeClose")
    {
        if (_isClosing) return;
        _isClosing = true;
        _hoverExpandTimer.Stop();
        CloseChildChain();
        Close();
    }

    private void CloseChildChain()
    {
        if (_childFlyout != null)
        {
            _childFlyout.SafeClose();
            _childFlyout = null;
        }
    }

    public void CloseCascadeChain(string reason = "CloseCascadeChain")
    {
        StackFlyout root = GetRootFlyout();
        root.SafeClose();
    }

    private StackFlyout GetRootFlyout()
    {
        StackFlyout current = this;
        while (current._parentFlyout != null)
        {
            current = current._parentFlyout;
        }
        return current;
    }

    private bool IsAnyFlyoutActive()
    {
        StackFlyout? current = GetRootFlyout();
        while (current != null)
        {
            if (current.IsActive || current._isDraggingOut || current._isOpeningChild)
            {
                return true;
            }
            current = current._childFlyout;
        }
        return false;
    }

    private void ApplyViewModeAndViewportHeight()
    {
        bool isGrid = _appConfig.ViewMode == StackViewMode.Grid;
        Width = isGrid ? 380 : 360;
        ItemsList.ItemsPanel = (ItemsPanelTemplate)FindResource(isGrid ? "GridItemsPanel" : "ListItemsPanel");
        ItemsList.ItemTemplate = (DataTemplate)FindResource(isGrid ? "GridItemTemplate" : "ListItemTemplate");

        var (_, _, _, maxVisibleItems) = GetEffectiveSettings();
        double maxAllowedHeight = Math.Max(200.0, SystemParameters.WorkArea.Height - 130.0);

        if (maxVisibleItems <= 0)
        {
            ItemsList.MaxHeight = maxAllowedHeight;
        }
        else if (isGrid)
        {
            double rows = Math.Ceiling(maxVisibleItems / 4.0);
            ItemsList.MaxHeight = Math.Clamp(rows * 92.0, 120.0, maxAllowedHeight);
        }
        else
        {
            ItemsList.MaxHeight = Math.Clamp(maxVisibleItems * 32.0, 96.0, maxAllowedHeight);
        }
    }

    private (StackSortField Field, bool Descending, bool FoldersFirst, int MaxItems) GetEffectiveSettings()
    {
        StackSortField sortField = _folderConfig.SortFieldOverride ?? _appConfig.DefaultSortField;
        bool descending = _folderConfig.SortDescendingOverride ?? _appConfig.DefaultSortDescending;
        bool foldersFirst = _folderConfig.FoldersFirstOverride ?? _appConfig.FoldersFirst;
        int maxItems = _folderConfig.MaxItemsOverride ?? _appConfig.MaxStackItems;
        return (sortField, descending, foldersFirst, maxItems);
    }

    private void UpdateQuickSortLabel()
    {
        var (field, desc, _, _) = GetEffectiveSettings();
        string fieldName = field switch
        {
            StackSortField.CreationTime => "创建时间",
            StackSortField.Name => "名称",
            StackSortField.FileType => "类型",
            StackSortField.FileSize => "大小",
            _ => "修改时间"
        };
        QuickSortButton.Content = $"{fieldName} {(desc ? "↓" : "↑")}";
    }

    private void LoadItems()
    {
        bool isGrid = _appConfig.ViewMode == StackViewMode.Grid;

        if (_folderConfig.Kind == DockItemKind.AppGroup)
        {
            QuickSortButton.Visibility = Visibility.Collapsed;
            OpenFolderButton.Visibility = Visibility.Collapsed;

            var appViewModels = new List<StackItemViewModel>(_folderConfig.Apps.Count);
            foreach (AppDrawerItem app in _folderConfig.Apps)
            {
                ImageSource? icon;
                if (!string.IsNullOrWhiteSpace(app.CustomIconPath))
                {
                    icon = ShellHelper.LoadCustomIcon(app.CustomIconPath);
                }
                else if (app.IsQuickAction)
                {
                    icon = BuiltInIconHelper.GetQuickActionIcon(app.ActionType);
                }
                else
                {
                    icon = ShellHelper.GetIcon(app.TargetPath, isDirectory: false, largeIcon: isGrid);
                }

                string name = !string.IsNullOrWhiteSpace(app.DisplayName)
                    ? app.DisplayName
                    : app.IsQuickAction
                        ? BuiltInIconHelper.GetDefaultActionName(app.ActionType)
                        : Path.GetFileNameWithoutExtension(app.TargetPath);

                appViewModels.Add(new StackItemViewModel
                {
                    Name = name,
                    FullPath = app.TargetPath,
                    IsDirectory = false,
                    ModifiedText = app.IsQuickAction ? "快捷动作" : string.Empty,
                    SubfolderArrowVisibility = Visibility.Collapsed,
                    SmallIcon = isGrid ? null : icon,
                    LargeIcon = isGrid ? icon : null,
                    DrawerItem = app
                });
            }

            ItemsList.ItemsSource = appViewModels;
            CountText.Text = $"{appViewModels.Count} 项";
            EmptyText.Text = "分组为空，请在设置中拖入程序";
            EmptyText.Visibility = appViewModels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        QuickSortButton.Visibility = Visibility.Visible;
        OpenFolderButton.Visibility = Visibility.Visible;
        EmptyText.Text = "文件夹为空";

        var (sortField, descending, foldersFirst, _) = GetEffectiveSettings();
        bool canCascade = !isGrid && _appConfig.EnableSubfolderHoverExpand && _depth < _appConfig.MaxSubfolderExpandDepth;

        // Load all items (maxItems: 0); viewport height controls how many are visible at once.
        IReadOnlyList<StackItem> items = _folderStackService.GetItems(
            _folderConfig.FolderPath,
            maxItems: 0,
            sortField,
            descending,
            foldersFirst);

        var viewModels = new List<StackItemViewModel>(items.Count);
        foreach (StackItem item in items)
        {
            ImageSource? fallbackIcon = ShellHelper.GetIcon(item.FullPath, item.IsDirectory, largeIcon: isGrid);
            var vm = new StackItemViewModel
            {
                Name = item.Name,
                FullPath = item.FullPath,
                IsDirectory = item.IsDirectory,
                ModifiedText = item.LastWriteTime.ToString("MM-dd HH:mm"),
                SubfolderArrowVisibility = canCascade && item.IsDirectory ? Visibility.Visible : Visibility.Collapsed,
                SmallIcon = isGrid ? null : fallbackIcon,
                LargeIcon = isGrid ? fallbackIcon : null
            };
            viewModels.Add(vm);

            if (_appConfig.ShowFileThumbnails && ShellHelper.IsPreviewableFile(item.FullPath, item.IsDirectory))
            {
                int thumbSize = isGrid ? 96 : 36;
                long versionKey = item.LastWriteTime.Ticks;
                _ = LoadThumbnailForItemAsync(vm, thumbSize, versionKey, isGrid);
            }
        }

        ItemsList.ItemsSource = viewModels;
        CountText.Text = $"{viewModels.Count} 项";
        EmptyText.Visibility = viewModels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadThumbnailForItemAsync(StackItemViewModel vm, int pixelSize, long versionKey, bool isGrid)
    {
        ImageSource? thumb = await ShellHelper.GetThumbnailAsync(vm.FullPath, pixelSize, vm.IsDirectory, versionKey);
        if (thumb == null || _isClosing) return;

        await Dispatcher.InvokeAsync(() =>
        {
            if (_isClosing) return;
            if (isGrid)
            {
                vm.LargeIcon = thumb;
            }
            else
            {
                vm.SmallIcon = thumb;
            }
        }, DispatcherPriority.Background);
    }

    private void QuickSort_Click(object sender, RoutedEventArgs e)
    {
        var (currentField, currentDesc, _, _) = GetEffectiveSettings();
        int idx = Array.FindIndex(
            QuickSortPresets,
            p => p.Field == currentField && p.Descending == currentDesc);

        var next = QuickSortPresets[(idx + 1) % QuickSortPresets.Length];
        _folderConfig.SortFieldOverride = next.Field;
        _folderConfig.SortDescendingOverride = next.Descending;
        _configService.Save(_appConfig);

        UpdateQuickSortLabel();
        LoadItems();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Directory.Exists(_folderConfig.FolderPath))
            {
                Process.Start(new ProcessStartInfo(_folderConfig.FolderPath) { UseShellExecute = true });
            }
        }
        catch
        {
            // Ignore shell launch errors.
        }
        CloseCascadeChain("OpenFolderButton");
    }

    private static (StackItemViewModel? Item, ListBoxItem? Container) GetItemAndContainer(object? originalSource)
    {
        DependencyObject? current = originalSource as DependencyObject;
        while (current != null && current is not ListBoxItem)
        {
            current = VisualTreeHelper.GetParent(current);
        }

        var container = current as ListBoxItem;
        return (container?.DataContext as StackItemViewModel, container);
    }

    private void HoverExpandTimer_Tick(object? sender, EventArgs e)
    {
        _hoverExpandTimer.Stop();

        if (_isClosing || _isDraggingOut || _pendingHoverItem == null || _pendingHoverContainer == null)
        {
            return;
        }

        if (!_pendingHoverItem.IsDirectory || !_pendingHoverContainer.IsMouseOver)
        {
            return;
        }

        if (_childFlyout != null &&
            string.Equals(_childFlyout._folderConfig.FolderPath, _pendingHoverItem.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        OpenChildFlyout(_pendingHoverItem, _pendingHoverContainer);
    }

    private void OpenChildFlyout(StackItemViewModel folderItem, ListBoxItem container, bool showActivated = true)
    {
        _isOpeningChild = true;
        try
        {
            CloseChildChain();

            var childConfig = new FolderStackConfig
            {
                FolderPath = folderItem.FullPath,
                DisplayName = folderItem.Name,
                SortFieldOverride = _folderConfig.SortFieldOverride,
                SortDescendingOverride = _folderConfig.SortDescendingOverride,
                FoldersFirstOverride = _folderConfig.FoldersFirstOverride,
                MaxItemsOverride = _folderConfig.MaxItemsOverride
            };

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            double dpi = WindowHelper.GetDpiScale(hwnd);
            Point topLeftPx = container.PointToScreen(new Point(0, 0));
            Point bottomRightPx = container.PointToScreen(new Point(container.ActualWidth, container.ActualHeight));
            var triggerRectPx = new Rect(topLeftPx, bottomRightPx);
            var itemRectDip = new Rect(
                topLeftPx.X / dpi,
                topLeftPx.Y / dpi,
                container.ActualWidth,
                container.ActualHeight);

            _childFlyout = new StackFlyout(
                childConfig,
                _appConfig,
                _configService,
                _folderStackService,
                _depth + 1,
                this,
                _dockBarHwnd,
                _onHoverChanged,
                triggerRectPx,
                _onRecycleBinChanged);

            _childFlyout.Closed += (_, _) => _childFlyout = null;

            _childFlyout.ShowCascadedBeside(itemRectDip, showActivated);
            GetRootFlyout()._cascadeMonitorTimer?.Start();
        }
        finally
        {
            _isOpeningChild = false;
        }
    }

    #region Spring-Loaded Drag & Drop Inside Flyout

    private void ClearDragHighlight()
    {
        if (_dragHighlightedContainer != null)
        {
            _dragHighlightedContainer.Background = Brushes.Transparent;
            _dragHighlightedContainer = null;
        }
    }

    private void SetDragHighlight(ListBoxItem? container)
    {
        if (ReferenceEquals(_dragHighlightedContainer, container)) return;
        ClearDragHighlight();
        if (container != null)
        {
            container.Background = new SolidColorBrush(Color.FromArgb(0x38, 0x38, 0xBD, 0xF8));
            _dragHighlightedContainer = container;
        }
    }

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            DependencyObject? cur = dep;
            while (cur != null && !ReferenceEquals(cur, ItemsList))
            {
                cur = VisualTreeHelper.GetParent(cur);
            }
            if (cur == null)
            {
                CloseChildChain();
            }
        }
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        CancelAutoCloseChain();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        CancelAutoCloseChain();
        if (_folderConfig.Kind == DockItemKind.Folder && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        ClearDragHighlight();
        ScheduleAutoClose();
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        ClearDragHighlight();
        if (_folderConfig.Kind == DockItemKind.Folder &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            FolderStackService.MoveItemsIntoFolder(files, _folderConfig.FolderPath);
            CloseCascadeChain("WindowDrop");
        }
        e.Handled = true;
    }

    private void ItemsList_DragOver(object sender, DragEventArgs e)
    {
        if (_folderConfig.Kind != DockItemKind.Folder || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        Point pos = e.GetPosition(ItemsList);
        IInputElement? hit = ItemsList.InputHitTest(pos);
        var (item, container) = GetItemAndContainer(hit);

        if (item != null && item.IsDirectory && container != null)
        {
            SetDragHighlight(container);
            if (_depth < _appConfig.MaxSubfolderExpandDepth)
            {
                if (_childFlyout == null ||
                    !string.Equals(_childFlyout._folderConfig.FolderPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    OpenChildFlyout(item, container, showActivated: false);
                }
                else
                {
                    _childFlyout.CancelAutoCloseChain();
                }
            }
        }
        else
        {
            ClearDragHighlight();
            _childFlyout?.ScheduleAutoClose();
        }

        e.Handled = true;
    }

    private void ItemsList_DragLeave(object sender, DragEventArgs e)
    {
        ClearDragHighlight();
    }

    private void ItemsList_Drop(object sender, DragEventArgs e)
    {
        ClearDragHighlight();

        if (_folderConfig.Kind == DockItemKind.Folder &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            Point pos = e.GetPosition(ItemsList);
            IInputElement? hit = ItemsList.InputHitTest(pos);
            var (item, _) = GetItemAndContainer(hit);

            string targetDir = (item != null && item.IsDirectory && Directory.Exists(item.FullPath))
                ? item.FullPath
                : _folderConfig.FolderPath;

            FolderStackService.MoveItemsIntoFolder(files, targetDir);
            CloseCascadeChain("ItemsListDrop");
        }

        e.Handled = true;
    }

    #endregion

    private void ItemsList_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverExpandTimer.Stop();
        _pendingHoverItem = null;
        _pendingHoverContainer = null;
        _childFlyout?.ScheduleAutoClose();
    }

    private void ItemsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
        (_pressedItem, _) = GetItemAndContainer(e.OriginalSource);

        if (e.ClickCount == 2 && _pressedItem is { IsDirectory: true } dirItem)
        {
            string dirPath = dirItem.FullPath;
            _pressedItem = null;
            e.Handled = true;

            try
            {
                if (Directory.Exists(dirPath))
                {
                    Process.Start(new ProcessStartInfo(dirPath) { UseShellExecute = true });
                }
            }
            catch
            {
                // Ignore shell launch errors.
            }

            CloseCascadeChain("DoubleClickDirectory");
        }
    }

    private void ItemsList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        var (hoveredItem, hoveredContainer) = GetItemAndContainer(e.OriginalSource);

        // Handle subfolder hover cascade in List view
        if (e.LeftButton == MouseButtonState.Released &&
            _appConfig.ViewMode == StackViewMode.List &&
            _appConfig.EnableSubfolderHoverExpand &&
            _depth < _appConfig.MaxSubfolderExpandDepth)
        {
            if (!ReferenceEquals(hoveredItem, _pendingHoverItem))
            {
                _hoverExpandTimer.Stop();
                _pendingHoverItem = hoveredItem;
                _pendingHoverContainer = hoveredContainer;

                if (hoveredItem != null && hoveredItem.IsDirectory && hoveredContainer != null)
                {
                    if (_childFlyout != null &&
                        string.Equals(_childFlyout._folderConfig.FolderPath, hoveredItem.FullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _childFlyout.CancelAutoCloseChain();
                    }
                    else
                    {
                        _hoverExpandTimer.Start();
                    }
                }
                else
                {
                    _childFlyout?.ScheduleAutoClose();
                }
            }
        }

        if (e.LeftButton != MouseButtonState.Pressed || _pressedItem == null || _isDraggingOut)
        {
            return;
        }

        Point current = e.GetPosition(this);
        Vector diff = current - _dragStartPoint;

        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        string filePath = _pressedItem.FullPath;
        _pressedItem = null;
        _hoverExpandTimer.Stop();
        _isDraggingOut = true;

        try
        {
            var data = new DataObject(DataFormats.FileDrop, new[] { filePath });
            DragDrop.DoDragDrop(ItemsList, data, DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link);
        }
        finally
        {
            _isDraggingOut = false;
        }

        if (!IsAnyFlyoutActive())
        {
            CloseCascadeChain("DragOutComplete");
        }
        else
        {
            LoadItems();
        }
    }

    private void ItemsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedItem == null || _isDraggingOut) return;

        var (clickedItem, clickedContainer) = GetItemAndContainer(e.OriginalSource);
        if (clickedItem != null && ReferenceEquals(clickedItem, _pressedItem))
        {
            _pressedItem = null;
            e.Handled = true;

            if (clickedItem.IsDirectory)
            {
                if (_appConfig.ViewMode == StackViewMode.List &&
                    _appConfig.EnableSubfolderHoverExpand &&
                    _depth < _appConfig.MaxSubfolderExpandDepth &&
                    clickedContainer != null)
                {
                    _hoverExpandTimer.Stop();
                    OpenChildFlyout(clickedItem, clickedContainer);
                }
                return;
            }

            if (clickedItem.DrawerItem is { IsQuickAction: true } qa)
            {
                CloseCascadeChain("ExecuteQuickAction");
                BuiltInIconHelper.ExecuteQuickAction(qa.ActionType, qa.CommandText, qa.RunSilent);
                return;
            }

            string filePath = clickedItem.FullPath;
            try
            {
                if (!string.IsNullOrWhiteSpace(filePath))
                {
                    Process.Start(new ProcessStartInfo(filePath)
                    {
                        UseShellExecute = true
                    });
                }
            }
            catch
            {
                // Prevent crash when file is locked, missing, or has no associated program.
            }

            CloseCascadeChain("OpenFile");
        }
    }

    private void ContentArea_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_folderConfig.Kind != DockItemKind.Folder || _isClosing || IsAnyShellMenuOpen) return;

        e.Handled = true;
        var (item, container) = GetItemAndContainer(e.OriginalSource);
        if (container != null)
        {
            container.IsSelected = true;
        }

        var (px, py) = WindowHelper.GetCursorPositionPx();
        IntPtr ownerHwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;

        WindowHelper.IsShellMenuOpen = true;
        IsAnyShellMenuOpen = true;
        _hoverExpandTimer.Stop();
        _autoCloseTimer?.Stop();

        // Defer TrackPopupMenuEx until WPF finishes releasing mouse capture.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            bool invoked = false;
            try
            {
                if (_isClosing) return;
                WindowHelper.SetForegroundWindow(ownerHwnd);
                invoked = item != null
                    ? ShellContextMenuHelper.ShowItemContextMenu(ownerHwnd, item.FullPath, px, py, PromptRenameDialog)
                    : ShellContextMenuHelper.ShowBackgroundContextMenu(ownerHwnd, _folderConfig.FolderPath, px, py);
            }
            finally
            {
                await Task.Delay(100);
                WindowHelper.IsShellMenuOpen = false;
                IsAnyShellMenuOpen = false;
            }

            if (invoked && !_isClosing)
            {
                LoadItems();
                _parentFlyout?.LoadItems();
                _onRecycleBinChanged?.Invoke();
            }
        });
    }

    #region Explorer Keyboard Shortcuts (Ctrl+C, Ctrl+V, Delete, F2)

    private (StackItemViewModel? Item, ListBoxItem? Container) GetShortcutTarget()
    {
        Point mousePos = Mouse.GetPosition(ItemsList);
        if (mousePos.X >= 0 && mousePos.Y >= 0 &&
            mousePos.X <= ItemsList.ActualWidth && mousePos.Y <= ItemsList.ActualHeight)
        {
            IInputElement? hit = ItemsList.InputHitTest(mousePos);
            var (hoveredItem, hoveredContainer) = GetItemAndContainer(hit);
            if (hoveredItem != null)
            {
                return (hoveredItem, hoveredContainer);
            }
        }

        if (ItemsList.SelectedItem is StackItemViewModel selected)
        {
            var container = ItemsList.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem;
            return (selected, container);
        }

        return (null, null);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_folderConfig.Kind != DockItemKind.Folder || _isClosing || IsAnyShellMenuOpen || _isRenaming)
        {
            return;
        }

        if (Keyboard.FocusedElement is TextBox || e.OriginalSource is TextBox)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;

        if (e.Key == Key.C && mods == ModifierKeys.Control)
        {
            var (target, _) = GetShortcutTarget();
            if (target != null && !string.IsNullOrWhiteSpace(target.FullPath))
            {
                e.Handled = true;
                CopyPathToClipboard(target.FullPath);
            }
        }
        else if (e.Key == Key.V && mods == ModifierKeys.Control)
        {
            e.Handled = true;
            await PasteFromClipboardAsync();
        }
        else if (e.Key == Key.Delete && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
        {
            var (target, _) = GetShortcutTarget();
            if (target != null && !string.IsNullOrWhiteSpace(target.FullPath))
            {
                e.Handled = true;
                bool permanent = mods == ModifierKeys.Shift;
                await DeleteTargetAsync(target.FullPath, permanent);
            }
        }
        else if (e.Key == Key.F2 && mods == ModifierKeys.None)
        {
            var (target, container) = GetShortcutTarget();
            if (target != null && !string.IsNullOrWhiteSpace(target.FullPath))
            {
                e.Handled = true;
                StartInlineRename(target, container);
            }
        }
    }

    private static void CopyPathToClipboard(string fullPath)
    {
        try
        {
            var data = new DataObject();
            data.SetFileDropList(new StringCollection { fullPath });
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1))); // DROPEFFECT_COPY
            Clipboard.SetDataObject(data, copy: true);
        }
        catch
        {
            // Ignore clipboard lock errors.
        }
    }

    private async Task PasteFromClipboardAsync()
    {
        IntPtr ownerHwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
        WindowHelper.IsShellMenuOpen = true;
        IsAnyShellMenuOpen = true;
        _hoverExpandTimer.Stop();
        _autoCloseTimer?.Stop();

        bool changed = false;
        try
        {
            changed = ShellContextMenuHelper.ExecuteClipboardPaste(ownerHwnd, _folderConfig.FolderPath);
        }
        finally
        {
            await Task.Delay(100);
            WindowHelper.IsShellMenuOpen = false;
            IsAnyShellMenuOpen = false;
        }

        if (changed && !_isClosing)
        {
            LoadItems();
            _parentFlyout?.LoadItems();
        }
    }

    private async Task DeleteTargetAsync(string fullPath, bool permanent)
    {
        IntPtr ownerHwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
        WindowHelper.IsShellMenuOpen = true;
        IsAnyShellMenuOpen = true;
        _hoverExpandTimer.Stop();
        _autoCloseTimer?.Stop();

        bool deleted = false;
        try
        {
            deleted = RecycleBinHelper.DeleteItems([fullPath], ownerHwnd, permanent);
        }
        finally
        {
            await Task.Delay(100);
            WindowHelper.IsShellMenuOpen = false;
            IsAnyShellMenuOpen = false;
        }

        if (deleted && !_isClosing)
        {
            LoadItems();
            _parentFlyout?.LoadItems();
            _onRecycleBinChanged?.Invoke();
        }
    }

    private void StartInlineRename(StackItemViewModel target, ListBoxItem? container)
    {
        _isRenaming = true;
        _hoverExpandTimer.Stop();
        _autoCloseTimer?.Stop();

        string currentName = target.Name;
        string ext = target.IsDirectory ? string.Empty : Path.GetExtension(currentName);
        int selectLen = !target.IsDirectory && ext.Length > 0 && currentName.Length > ext.Length
            ? currentName.Length - ext.Length
            : currentName.Length;

        double targetLeft = Left + 20.0;
        double targetTop = Top + 50.0;
        double targetWidth = Math.Max(220.0, Width - 40.0);

        if (container != null)
        {
            IntPtr hwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
            double dpi = WindowHelper.GetDpiScale(hwnd);
            Point ptPx = container.PointToScreen(new Point(0, 0));
            targetLeft = (ptPx.X / dpi) + 28.0;
            targetTop = (ptPx.Y / dpi) - 2.0;
            targetWidth = Math.Max(180.0, container.ActualWidth - 32.0);
        }

        var renameWin = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = targetWidth,
            Left = targetLeft,
            Top = targetTop,
            Owner = this
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x2E)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(4)
        };

        var box = new TextBox
        {
            Text = currentName,
            FontSize = 12.5,
            Padding = new Thickness(6, 4, 6, 4),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x20)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)),
            CaretBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            BorderThickness = new Thickness(0)
        };

        border.Child = box;
        renameWin.Content = border;

        bool committed = false;
        box.Loaded += (_, _) =>
        {
            box.Focus();
            box.Select(0, selectLen);
        };

        box.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape)
            {
                ke.Handled = true;
                renameWin.Close();
            }
            else if (ke.Key == Key.Enter)
            {
                ke.Handled = true;
                string newName = box.Text.Trim();
                if (string.IsNullOrEmpty(newName) || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    border.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                    return;
                }

                string? parentDir = Path.GetDirectoryName(target.FullPath);
                if (string.IsNullOrEmpty(parentDir))
                {
                    renameWin.Close();
                    return;
                }

                string destPath = Path.Combine(parentDir, newName);
                if (string.Equals(target.FullPath, destPath, StringComparison.Ordinal))
                {
                    renameWin.Close();
                    return;
                }

                bool isCaseOnly = string.Equals(target.FullPath, destPath, StringComparison.OrdinalIgnoreCase);
                if (!isCaseOnly && (File.Exists(destPath) || Directory.Exists(destPath)))
                {
                    border.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                    box.ToolTip = "目标名称已存在";
                    return;
                }

                try
                {
                    if (target.IsDirectory)
                    {
                        Directory.Move(target.FullPath, destPath);
                    }
                    else
                    {
                        File.Move(target.FullPath, destPath);
                    }
                    committed = true;
                    renameWin.Close();
                }
                catch
                {
                    border.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                }
            }
        };

        renameWin.Deactivated += (_, _) =>
        {
            if (renameWin.IsVisible)
            {
                renameWin.Close();
            }
        };

        renameWin.Closed += (_, _) =>
        {
            _isRenaming = false;
            if (!_isClosing)
            {
                if (committed)
                {
                    LoadItems();
                    _parentFlyout?.LoadItems();
                }
                Activate();
                Keyboard.Focus(ItemsList);
            }
        };

        renameWin.Show();
        renameWin.Activate();
    }

    #endregion

    private string? PromptRenameDialog(string itemPath)
    {
        string currentName = Path.GetFileName(itemPath);
        string? result = null;

        var dialog = new Window
        {
            Title = "重命名",
            Width = 360,
            Height = 148,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x20, 0x25)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)),
            Owner = this
        };

        var panel = new StackPanel { Margin = new Thickness(16) };
        var box = new TextBox
        {
            Text = currentName,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x1D)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3F, 0x4B)),
            Margin = new Thickness(0, 0, 0, 14)
        };

        string ext = Path.GetExtension(currentName);
        int selectLen = !Directory.Exists(itemPath) && ext.Length > 0 && currentName.Length > ext.Length
            ? currentName.Length - ext.Length
            : currentName.Length;
        box.Loaded += (_, _) =>
        {
            box.Focus();
            box.Select(0, selectLen);
        };

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var okBtn = new Button
        {
            Content = "确定",
            Width = 76,
            Height = 28,
            IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0)
        };
        okBtn.Click += (_, _) =>
        {
            result = box.Text;
            dialog.DialogResult = true;
        };

        var cancelBtn = new Button
        {
            Content = "取消",
            Width = 76,
            Height = 28,
            IsCancel = true
        };

        btnRow.Children.Add(okBtn);
        btnRow.Children.Add(cancelBtn);
        panel.Children.Add(box);
        panel.Children.Add(btnRow);
        dialog.Content = panel;

        return dialog.ShowDialog() == true ? result : null;
    }
}
