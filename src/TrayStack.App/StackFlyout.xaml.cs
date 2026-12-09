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
    private bool _isClosing;
    private double _anchorBottomY;
    private bool _anchorToBottom;

    public StackFlyout(
        FolderStackConfig folderConfig,
        AppConfig appConfig,
        ConfigService configService,
        FolderStackService folderStackService,
        int depth = 0,
        StackFlyout? parentFlyout = null,
        IntPtr dockBarHwnd = default,
        Action? onHoverChanged = null,
        Rect parentTriggerScreenRectPx = default)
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
        _globalMouseHook = WindowHelper.RegisterGlobalMouseDownHook((px, py) =>
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => HandleGlobalMouseDown(px, py));
        });
    }

    private void HandleGlobalMouseDown(int px, int py)
    {
        if (_isClosing || _isDraggingOut) return;
        if (WindowHelper.IsPointInWindow(_dockBarHwnd, px, py) || IsCursorInSelfOrDescendant(px, py))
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
        if (WindowHelper.IsPointInWindow(_hwnd, px, py)) return true;
        return _childFlyout != null && _childFlyout.IsCursorInSelfOrDescendant(px, py);
    }

    private void AutoCloseTimer_Tick(object? sender, EventArgs e)
    {
        _autoCloseTimer?.Stop();
        if (_depth < 1 || _isClosing) return;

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

    private void SafeClose()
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

    public void CloseCascadeChain()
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

            if (ShellHelper.IsPreviewableFile(item.FullPath, item.IsDirectory))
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

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_isDraggingOut || _isOpeningChild || _isClosing) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_isClosing && !IsAnyFlyoutActive())
            {
                CloseCascadeChain();
            }
        });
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
        CloseCascadeChain();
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
                triggerRectPx);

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
            CloseCascadeChain();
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
            CloseCascadeChain();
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

            CloseCascadeChain();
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
            CloseCascadeChain();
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
                CloseCascadeChain();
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

            CloseCascadeChain();
        }
    }
}
