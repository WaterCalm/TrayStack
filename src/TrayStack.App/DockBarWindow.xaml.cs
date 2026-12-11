using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using TrayStack.Core.Models;
using TrayStack.Core.Services;
using TrayStack.Native;

namespace TrayStack.App;

public partial class DockBarWindow : Window
{
    private const double HorizontalOverflowMargin = 24.0;

    private readonly ConfigService _configService;
    private readonly FolderStackService _folderStackService;
    private readonly AppConfig _config;
    private readonly Action _openSettingsAction;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _topmostTimer;
    private readonly DispatcherTimer _hoverSwitchTimer;

    private IntPtr _hwnd;
    private IDisposable? _foregroundHook;
    private bool _isDraggingDock;
    private Point _dragStartScreenDip;
    private double _dragStartOffset;
    private double _dragStartFloatingX;
    private double _dragStartFloatingY;

    private bool? _lastRecycleBinEmpty;
    private StackFlyout? _flyout;
    private string? _openFlyoutFolderId;
    private DateTime _flyoutClosedUtc = DateTime.MinValue;
    private (FolderStackConfig Config, Border Slot)? _pendingSwitchTarget;
    private bool _isContextMenuOpen;
    private bool _isExternalDragOver;

    public event Action<double>? HorizontalOffsetChanged;

    private bool ShouldPauseTopmost => _isContextMenuOpen || StackFlyout.IsAnyShellMenuOpen || (_flyout != null && _flyout.IsVisible);

    public DockBarWindow(
        ConfigService configService,
        FolderStackService folderStackService,
        AppConfig config,
        Action openSettingsAction)
    {
        InitializeComponent();

        _configService = configService;
        _folderStackService = folderStackService;
        _config = config;
        _openSettingsAction = openSettingsAction;

        ApplyDockBarAppearance();
        RebuildDockIcons();
        RefreshRecycleBinIcon(force: true);
        UpdateFloatingOpacity(immediate: true);

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _statusTimer.Tick += (_, _) => RefreshState();

        _topmostTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _topmostTimer.Tick += (_, _) => TryEnsureTopmost();

        _hoverSwitchTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(70)
        };
        _hoverSwitchTimer.Tick += HoverSwitchTimer_Tick;

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        StateChanged += OnWindowStateChanged;
        Closed += OnWindowClosed;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowHelper.ConfigureDockWindowStyles(_hwnd, noActivate: true);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        UpdateAnchorPosition();
        _foregroundHook = WindowHelper.RegisterForegroundHook(() =>
        {
            TryEnsureTopmost();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, TryEnsureTopmost);
        });
        _statusTimer.Start();
        _topmostTimer.Start();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_MINIMIZE = 0xF020;

        if (msg == WM_SYSCOMMAND && (wParam.ToInt32() & 0xFFF0) == SC_MINIMIZE)
        {
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Normal)
        {
            WindowState = WindowState.Normal;
        }
    }

    private void TryEnsureTopmost()
    {
        if (WindowState != WindowState.Normal)
        {
            WindowState = WindowState.Normal;
        }

        if (ShouldPauseTopmost || WindowHelper.ShouldYieldToForegroundWindow(_hwnd))
        {
            return;
        }
        WindowHelper.EnsureTopmost(_hwnd);
    }

    /// <summary>
    /// Rebuilds folder/recycle-bin icons, applies colors, width, size/spacing, and updates position.
    /// </summary>
    public void ApplyConfigChanges()
    {
        HideHoverLabel();
        ApplyDockBarAppearance();
        RebuildDockIcons();
        RefreshRecycleBinIcon(force: true);
        UpdateLayout();
        UpdateAnchorPosition();
        UpdateFloatingOpacity(immediate: false);
    }

    private static Brush CreateColorBrush(string hexColor, double opacity, byte minAlpha = 0)
    {
        Color baseColor;
        try
        {
            baseColor = (Color)ColorConverter.ConvertFromString(hexColor);
        }
        catch
        {
            baseColor = Color.FromRgb(0x1E, 0x20, 0x25);
        }

        byte alpha = (byte)Math.Clamp(Math.Round(opacity * 255.0), minAlpha, 255);
        return new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
    }

    private Brush GetHoverHighlightBrush() =>
        CreateColorBrush(_config.HoverHighlightColor, _config.HoverHighlightOpacity, minAlpha: 1);

    private void ApplyDockBarAppearance()
    {
        if (_config.AutoDockWidth)
        {
            DockBarPillBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
            DockBarPillBorder.Width = double.NaN;
        }
        else
        {
            DockBarPillBorder.HorizontalAlignment = HorizontalAlignment.Center;
            DockBarPillBorder.Width = _config.ManualDockWidth;
        }

        if (_config.DockBackgroundOpacity <= 0.005)
        {
            DockBarPillBorder.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
            DockBarPillBorder.BorderThickness = new Thickness(0);
            DockBarPillBorder.BorderBrush = Brushes.Transparent;
        }
        else
        {
            DockBarPillBorder.Background = CreateColorBrush(_config.DockBackgroundColor, _config.DockBackgroundOpacity, minAlpha: 1);
            DockBarPillBorder.BorderThickness = new Thickness(1);
            DockBarPillBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        }
    }

    private void RebuildDockIcons()
    {
        DockItemsPanel.Children.Clear();

        double iconSize = _config.IconSize;
        double slotSize = Math.Min(40.0, iconSize + 10.0);
        double spacing = _config.IconSpacing;

        var visibleItems = _config.Folders
            .Where(item => item.Kind != DockItemKind.RecycleBin || _config.RecycleBin.IsVisible)
            .ToList();

        for (int i = 0; i < visibleItems.Count; i++)
        {
            FolderStackConfig item = visibleItems[i];
            Thickness margin = i < visibleItems.Count - 1
                ? new Thickness(0, 0, spacing, 0)
                : new Thickness(0);

            switch (item.Kind)
            {
                case DockItemKind.RecycleBin:
                    RecycleBinSlot.Width = slotSize;
                    RecycleBinSlot.Height = slotSize;
                    RecycleBinSlot.Margin = margin;
                    RecycleBinSlot.ToolTip = _config.ShowHoverLabel ? null : "回收站 (拖拽文件至此删除)";
                    RecycleBinIcon.Width = iconSize;
                    RecycleBinIcon.Height = iconSize;
                    DockItemsPanel.Children.Add(RecycleBinSlot);
                    break;

                case DockItemKind.AppGroup:
                    DockItemsPanel.Children.Add(CreateAppGroupSlot(item, iconSize, slotSize, margin));
                    break;

                case DockItemKind.QuickAction:
                    DockItemsPanel.Children.Add(CreateQuickActionSlot(item, iconSize, slotSize, margin));
                    break;

                default:
                    DockItemsPanel.Children.Add(CreateFolderSlot(item, iconSize, slotSize, margin));
                    break;
            }
        }
    }

    private Border CreateFolderSlot(FolderStackConfig folder, double iconSize, double slotSize, Thickness margin)
    {
        var scale = new ScaleTransform(1, 1);
        var image = new Image
        {
            Width = iconSize,
            Height = iconSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Source = ResolveFolderIcon(folder)
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        string displayName = string.IsNullOrWhiteSpace(folder.DisplayName)
            ? folder.FolderPath
            : folder.DisplayName;

        var slot = new Border
        {
            Width = slotSize,
            Height = slotSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00)),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            ClipToBounds = false,
            ToolTip = _config.ShowHoverLabel ? null : $"{displayName} (点击展开)",
            RenderTransformOrigin = new Point(0.5, 1.0),
            RenderTransform = scale,
            Child = image
        };

        slot.MouseEnter += (_, _) =>
        {
            slot.Background = GetHoverHighlightBrush();
            if (_config.HoverZoomEnabled)
            {
                AnimateScale(scale, _config.HoverZoomScale, 130);
            }
            ShowHoverLabel(slot, displayName);
            ScheduleHoverSwitch(folder, slot);
        };

        slot.MouseLeave += (_, _) =>
        {
            CancelHoverSwitch(slot);
            slot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
            if (_config.HoverZoomEnabled)
            {
                AnimateScale(scale, 1.0, 150);
            }
            HideHoverLabel();
        };

        bool suppressNextMouseUp = false;
        slot.MouseLeftButtonDown += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) return;
            if (e.ClickCount == 2)
            {
                suppressNextMouseUp = true;
                HideHoverLabel();
                _flyout?.CloseCascadeChain("DoubleClickTaskbarFolder");
                try
                {
                    if (Directory.Exists(folder.FolderPath))
                    {
                        Process.Start(new ProcessStartInfo(folder.FolderPath) { UseShellExecute = true });
                    }
                }
                catch
                {
                    // Ignore shell launch errors.
                }
                e.Handled = true;
            }
        };

        slot.MouseLeftButtonUp += (_, _) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) return;
            if (suppressNextMouseUp)
            {
                suppressNextMouseUp = false;
                return;
            }
            HideHoverLabel();
            ToggleFolderFlyout(folder, slot);
        };

        bool isSpringDragActive = false;
        var springLoadedTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        springLoadedTimer.Tick += (_, _) =>
        {
            springLoadedTimer.Stop();
            if (!isSpringDragActive) return;
            if (_flyout != null && _flyout.IsVisible && _openFlyoutFolderId == folder.Id) return;

            var blinkAnim = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(240)
            };
            blinkAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            blinkAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.25, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(60))));
            blinkAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
            blinkAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.25, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
            blinkAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240))));

            blinkAnim.Completed += (_, _) =>
            {
                image.BeginAnimation(UIElement.OpacityProperty, null);
                image.Opacity = 1.0;
                if (isSpringDragActive && (_flyout == null || !_flyout.IsVisible || _openFlyoutFolderId != folder.Id))
                {
                    OpenFolderFlyout(folder, slot, showActivated: false);
                }
            };

            image.BeginAnimation(UIElement.OpacityProperty, blinkAnim);
        };

        void CancelSpringLoaded()
        {
            isSpringDragActive = false;
            springLoadedTimer.Stop();
            image.BeginAnimation(UIElement.OpacityProperty, null);
            image.Opacity = 1.0;
        }

        slot.DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Move;
                AnimateScale(scale, _config.HoverZoomScale, 130);
                slot.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x60, 0xCD, 0xFF));
                isSpringDragActive = true;
                springLoadedTimer.Stop();
                springLoadedTimer.Start();
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        };

        slot.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Move
                : DragDropEffects.None;
            e.Handled = true;
        };

        slot.DragLeave += (_, e) =>
        {
            CancelSpringLoaded();
            AnimateScale(scale, 1.0, 150);
            slot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
            e.Handled = true;
        };

        slot.Drop += (_, e) =>
        {
            CancelSpringLoaded();
            AnimateScale(scale, 1.0, 150);
            slot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));

            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0)
            {
                FolderStackService.MoveItemsIntoFolder(files, folder.FolderPath);
            }

            e.Handled = true;
        };

        return slot;
    }

    private Border CreateAppGroupSlot(FolderStackConfig group, double iconSize, double slotSize, Thickness margin)
    {
        string displayName = string.IsNullOrWhiteSpace(group.DisplayName) ? "软件分组" : group.DisplayName;
        ImageSource? icon = !string.IsNullOrWhiteSpace(group.CustomIconPath)
            ? ShellHelper.LoadCustomIcon(group.CustomIconPath) ?? BuiltInIconHelper.GetAppGroupIcon()
            : BuiltInIconHelper.GetAppGroupIcon();

        var scale = new ScaleTransform(1, 1);
        var image = new Image
        {
            Width = iconSize,
            Height = iconSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Source = icon
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var slot = new Border
        {
            Width = slotSize,
            Height = slotSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00)),
            Cursor = Cursors.Hand,
            ClipToBounds = false,
            ToolTip = _config.ShowHoverLabel ? null : $"{displayName} (点击展开)",
            RenderTransformOrigin = new Point(0.5, 1.0),
            RenderTransform = scale,
            Child = image
        };

        slot.MouseEnter += (_, _) =>
        {
            slot.Background = GetHoverHighlightBrush();
            if (_config.HoverZoomEnabled) AnimateScale(scale, _config.HoverZoomScale, 130);
            ShowHoverLabel(slot, displayName);
            ScheduleHoverSwitch(group, slot);
        };

        slot.MouseLeave += (_, _) =>
        {
            CancelHoverSwitch(slot);
            slot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
            if (_config.HoverZoomEnabled) AnimateScale(scale, 1.0, 150);
            HideHoverLabel();
        };

        slot.MouseLeftButtonUp += (_, _) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) return;
            HideHoverLabel();
            ToggleFolderFlyout(group, slot);
        };

        return slot;
    }

    private Border CreateQuickActionSlot(FolderStackConfig actionItem, double iconSize, double slotSize, Thickness margin)
    {
        string displayName = string.IsNullOrWhiteSpace(actionItem.DisplayName)
            ? BuiltInIconHelper.GetDefaultActionName(actionItem.ActionType)
            : actionItem.DisplayName;

        ImageSource? icon = !string.IsNullOrWhiteSpace(actionItem.CustomIconPath)
            ? ShellHelper.LoadCustomIcon(actionItem.CustomIconPath) ?? BuiltInIconHelper.GetQuickActionIcon(actionItem.ActionType)
            : BuiltInIconHelper.GetQuickActionIcon(actionItem.ActionType);

        var scale = new ScaleTransform(1, 1);
        var image = new Image
        {
            Width = iconSize,
            Height = iconSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Source = icon
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var slot = new Border
        {
            Width = slotSize,
            Height = slotSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00)),
            Cursor = Cursors.Hand,
            ClipToBounds = false,
            ToolTip = _config.ShowHoverLabel ? null : displayName,
            RenderTransformOrigin = new Point(0.5, 1.0),
            RenderTransform = scale,
            Child = image
        };

        slot.MouseEnter += (_, _) =>
        {
            slot.Background = GetHoverHighlightBrush();
            if (_config.HoverZoomEnabled) AnimateScale(scale, _config.HoverZoomScale, 130);
            ShowHoverLabel(slot, displayName);
        };

        slot.MouseLeave += (_, _) =>
        {
            slot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
            if (_config.HoverZoomEnabled) AnimateScale(scale, 1.0, 150);
            HideHoverLabel();
        };

        slot.MouseLeftButtonUp += (_, _) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) return;
            HideHoverLabel();
            BuiltInIconHelper.ExecuteQuickAction(actionItem.ActionType, actionItem.CommandText, actionItem.RunSilent);
        };

        return slot;
    }

    private void ShowHoverLabel(FrameworkElement anchorSlot, string text)
    {
        if (!_config.ShowHoverLabel || string.IsNullOrWhiteSpace(text)) return;

        HoverLabelText.Text = text;
        HoverLabelBorder.Visibility = Visibility.Visible;
        HoverLabelBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        Point centerInRoot = anchorSlot.TranslatePoint(new Point(anchorSlot.ActualWidth / 2.0, 0), RootGrid);
        double labelWidth = HoverLabelBorder.DesiredSize.Width;
        double left = Math.Clamp(centerInRoot.X - (labelWidth / 2.0), 2.0, Math.Max(2.0, RootGrid.ActualWidth - labelWidth - 2.0));

        double effectiveScale = _config.HoverZoomEnabled ? _config.HoverZoomScale : 1.0;
        double bottom = 48.0 + (anchorSlot.ActualHeight * (effectiveScale - 1.0)) + _config.HoverLabelSpacing;

        Canvas.SetLeft(HoverLabelBorder, left);
        Canvas.SetBottom(HoverLabelBorder, bottom);
    }

    private void HideHoverLabel()
    {
        HoverLabelBorder.Visibility = Visibility.Collapsed;
    }

    private static ImageSource? ResolveFolderIcon(FolderStackConfig folder)
    {
        if (!string.IsNullOrWhiteSpace(folder.CustomIconPath))
        {
            ImageSource? custom = ShellHelper.LoadCustomIcon(folder.CustomIconPath);
            if (custom != null) return custom;
        }

        return ShellHelper.GetIcon(folder.FolderPath, isDirectory: true, largeIcon: true);
    }

    private void RefreshState()
    {
        RefreshRecycleBinIcon(force: false);

        if (!_isDraggingDock)
        {
            UpdateAnchorPosition();
        }

        TryEnsureTopmost();
    }

    private void RefreshRecycleBinIcon(bool force)
    {
        bool isEmpty = _config.RecycleBin.DisplayMode switch
        {
            RecycleBinDisplayMode.AlwaysEmpty => true,
            RecycleBinDisplayMode.AlwaysFull => false,
            _ => RecycleBinHelper.IsEmpty()
        };

        if (!force && _lastRecycleBinEmpty == isEmpty) return;

        _lastRecycleBinEmpty = isEmpty;

        string? customPath = isEmpty
            ? _config.RecycleBin.CustomEmptyIconPath
            : _config.RecycleBin.CustomFullIconPath;

        ImageSource? icon = !string.IsNullOrWhiteSpace(customPath)
            ? ShellHelper.LoadCustomIcon(customPath)
            : null;

        RecycleBinIcon.Source = icon ?? RecycleBinHelper.GetRecycleBinIcon(isEmpty);
    }

    private void UpdateAnchorPosition()
    {
        double width = ActualWidth > 0 ? ActualWidth : 150;
        double height = Height;

        if (_config.LockToTaskbar)
        {
            var (left, top) = TaskbarHelper.GetDockAnchorPosition(
                _hwnd,
                width,
                height,
                _config.HorizontalOffset,
                SystemParameters.WorkArea.Width,
                SystemParameters.PrimaryScreenHeight);

            // Compensate right overflow margin so the visual pill edge aligns cleanly next to the tray.
            Left = left + HorizontalOverflowMargin;
            Top = top;
        }
        else
        {
            if (_config.FloatingX < 0 || _config.FloatingY < 0)
            {
                var (left, top) = TaskbarHelper.GetDockAnchorPosition(
                    _hwnd,
                    width,
                    height,
                    _config.HorizontalOffset,
                    SystemParameters.WorkArea.Width,
                    SystemParameters.PrimaryScreenHeight);

                _config.FloatingX = Math.Round(left + HorizontalOverflowMargin, 1);
                _config.FloatingY = Math.Round(top - 60.0, 1);
                _configService.Save(_config);
            }

            Left = Math.Clamp(_config.FloatingX, -HorizontalOverflowMargin, Math.Max(0, SystemParameters.PrimaryScreenWidth - width + HorizontalOverflowMargin));
            Top = Math.Clamp(_config.FloatingY, 0, Math.Max(0, SystemParameters.PrimaryScreenHeight - height));
        }
    }

    private void UpdateFloatingOpacity(bool immediate)
    {
        bool flyoutHovered = _flyout != null && _flyout.IsVisible && _flyout.IsMouseOverChain();
        double targetOpacity = _config.LockToTaskbar
            ? 1.0
            : (IsMouseOver || _isExternalDragOver || _isDraggingDock || _isContextMenuOpen || flyoutHovered)
                ? _config.FloatingHoverOpacity
                : _config.FloatingIdleOpacity;

        if (immediate)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = targetOpacity;
            _flyout?.SyncOpacityChain(targetOpacity, immediate: true);
            return;
        }

        var anim = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, anim);
        _flyout?.SyncOpacityChain(targetOpacity, immediate: false);
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        UpdateFloatingOpacity(immediate: false);
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        UpdateFloatingOpacity(immediate: false);
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        _isExternalDragOver = true;
        UpdateFloatingOpacity(immediate: false);
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        _isExternalDragOver = false;
        UpdateFloatingOpacity(immediate: false);
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        _isExternalDragOver = false;
        UpdateFloatingOpacity(immediate: false);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _flyout?.CloseCascadeChain("DisplaySettingsChanged");
            UpdateAnchorPosition();
        });
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _topmostTimer.Stop();
        _statusTimer.Stop();
        _foregroundHook?.Dispose();
        _foregroundHook = null;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }

    #region Alt + Left-Mouse / Free Floating Drag Positioning

    private Point GetCursorPositionDip()
    {
        var screenPt = PointToScreen(Mouse.GetPosition(this));
        double dpi = WindowHelper.GetDpiScale(_hwnd);
        return new Point(screenPt.X / dpi, screenPt.Y / dpi);
    }

    private static bool IsBlankDockArea(object? originalSource) =>
        originalSource is Border b && b.Name == nameof(DockBarPillBorder)
        || originalSource is StackPanel
        || originalSource is Grid;

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        bool altHeld = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
        bool canFreeDrag = !_config.LockToTaskbar && (altHeld || IsBlankDockArea(e.OriginalSource));

        if (!altHeld && !canFreeDrag) return;

        HideHoverLabel();
        _isDraggingDock = true;
        _dragStartScreenDip = GetCursorPositionDip();
        _dragStartOffset = _config.HorizontalOffset;
        _dragStartFloatingX = Left;
        _dragStartFloatingY = Top;
        CaptureMouse();
        e.Handled = true;
    }

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingDock) return;

        Point currentDip = GetCursorPositionDip();
        double deltaX = currentDip.X - _dragStartScreenDip.X;
        double deltaY = currentDip.Y - _dragStartScreenDip.Y;

        if (_config.LockToTaskbar)
        {
            _config.HorizontalOffset = Math.Round(_dragStartOffset + deltaX, 1);
            UpdateAnchorPosition();
            HorizontalOffsetChanged?.Invoke(_config.HorizontalOffset);
        }
        else
        {
            double width = ActualWidth > 0 ? ActualWidth : 150;
            _config.FloatingX = Math.Round(Math.Clamp(_dragStartFloatingX + deltaX, -HorizontalOverflowMargin, Math.Max(0, SystemParameters.PrimaryScreenWidth - width + HorizontalOverflowMargin)), 1);
            _config.FloatingY = Math.Round(Math.Clamp(_dragStartFloatingY + deltaY, 0, Math.Max(0, SystemParameters.PrimaryScreenHeight - Height)), 1);
            Left = _config.FloatingX;
            Top = _config.FloatingY;
        }

        e.Handled = true;
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingDock) return;

        EndDockDrag();
        e.Handled = true;
    }

    private void Window_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDraggingDock)
        {
            EndDockDrag();
        }
    }

    private void EndDockDrag()
    {
        _isDraggingDock = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        _configService.Save(_config);
        UpdateFloatingOpacity(immediate: false);
    }

    #endregion

    #region Hover & Scale Animations

    private static void AnimateScale(ScaleTransform transform, double targetScale, int durationMs = 140)
    {
        var anim = new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    #endregion

    #region Smart Recycle Bin

    private void RecycleBinSlot_MouseEnter(object sender, MouseEventArgs e)
    {
        RecycleBinSlot.Background = GetHoverHighlightBrush();
        if (_config.HoverZoomEnabled)
        {
            AnimateScale(RecycleBinScale, _config.HoverZoomScale, 130);
        }
        ShowHoverLabel(RecycleBinSlot, "回收站");
    }

    private void RecycleBinSlot_MouseLeave(object sender, MouseEventArgs e)
    {
        RecycleBinSlot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
        if (_config.HoverZoomEnabled)
        {
            AnimateScale(RecycleBinScale, 1.0, 150);
        }
        HideHoverLabel();
    }

    private void RecycleBinSlot_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Move;
            AnimateScale(RecycleBinScale, Math.Max(1.35, _config.HoverZoomScale), 130);
            RecycleBinSlot.Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x6B, 0x6B));
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void RecycleBinSlot_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void RecycleBinSlot_DragLeave(object sender, DragEventArgs e)
    {
        AnimateScale(RecycleBinScale, 1.0, 150);
        RecycleBinSlot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
        e.Handled = true;
    }

    private void RecycleBinSlot_Drop(object sender, DragEventArgs e)
    {
        AnimateScale(RecycleBinScale, 1.0, 150);
        RecycleBinSlot.Background = new SolidColorBrush(Color.FromArgb(0x01, 0x00, 0x00, 0x00));

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            RecycleBinHelper.MoveToRecycleBin(files, _hwnd);
            RefreshRecycleBinIcon(force: true);
        }

        e.Handled = true;
    }

    private void RecycleBinSlot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt) return;
        if (e.ClickCount == 2)
        {
            RecycleBinHelper.OpenRecycleBin();
            e.Handled = true;
        }
    }

    private void DockBar_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        HideHoverLabel();
        _isContextMenuOpen = true;
        UpdateFloatingOpacity(immediate: true);

        bool hitRecycleBin = e.OriginalSource is DependencyObject dep &&
                             (ReferenceEquals(dep, RecycleBinSlot) || RecycleBinSlot.IsAncestorOf(dep));

        EmptyRecycleBinMenuItem.Visibility = hitRecycleBin ? Visibility.Visible : Visibility.Collapsed;

        Visibility regularVisibility = hitRecycleBin ? Visibility.Collapsed : Visibility.Visible;
        SettingsMenuItem.Visibility = regularVisibility;
        OpenConfigDirMenuItem.Visibility = regularVisibility;
        AboutMenuItem.Visibility = regularVisibility;
        GeneralMenuSeparator.Visibility = Visibility.Visible;
        ExitMenuItem.Visibility = Visibility.Visible;

        WindowHelper.SetForegroundWindow(_hwnd);
    }

    private void DockContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        _isContextMenuOpen = true;
        UpdateFloatingOpacity(immediate: true);
    }

    private void DockContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        _isContextMenuOpen = false;
        UpdateFloatingOpacity(immediate: false);
    }

    private void EmptyRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        RecycleBinHelper.EmptyRecycleBin(_hwnd);
        RefreshRecycleBinIcon(force: true);
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        _openSettingsAction();
    }

    private void OpenConfigDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", AppContext.BaseDirectory)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore explorer launch errors.
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        string versionText = version != null ? $"{version.Major}.{version.Minor}.{version.Build}" : "1.0.0";
        MessageBox.Show(
            $"TrayStack v{versionText}\n轻量级 Windows 11 任务栏堆栈与智能回收站工具。",
            "关于 TrayStack",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        Application.Current.Shutdown();
    }

    #endregion

    #region Folder Stack Flyouts

    private void ScheduleHoverSwitch(FolderStackConfig item, Border slot)
    {
        if (_flyout == null || !_flyout.IsVisible || _isExternalDragOver || _openFlyoutFolderId == item.Id)
        {
            return;
        }

        _pendingSwitchTarget = (item, slot);
        _hoverSwitchTimer.Stop();
        _hoverSwitchTimer.Start();
    }

    private void CancelHoverSwitch(Border slot)
    {
        if (_pendingSwitchTarget is { } target && ReferenceEquals(target.Slot, slot))
        {
            _hoverSwitchTimer.Stop();
            _pendingSwitchTarget = null;
        }
    }

    private void HoverSwitchTimer_Tick(object? sender, EventArgs e)
    {
        _hoverSwitchTimer.Stop();
        if (_pendingSwitchTarget is not { } target) return;
        _pendingSwitchTarget = null;

        if (_flyout == null || !_flyout.IsVisible || _isExternalDragOver) return;
        if (!target.Slot.IsMouseOver || _openFlyoutFolderId == target.Config.Id) return;

        HideHoverLabel();
        OpenFolderFlyout(target.Config, target.Slot, showActivated: true);
    }

    private void ToggleFolderFlyout(FolderStackConfig folder, Border anchorSlot)
    {
        if (_flyout != null && _flyout.IsVisible)
        {
            bool sameFolder = _openFlyoutFolderId == folder.Id;
            _flyout.CloseCascadeChain("ToggleFolderFlyout");
            if (sameFolder) return;
        }

        if ((DateTime.UtcNow - _flyoutClosedUtc).TotalMilliseconds < 220 && _openFlyoutFolderId == folder.Id)
        {
            return;
        }

        OpenFolderFlyout(folder, anchorSlot, showActivated: true);
    }

    private void OpenFolderFlyout(FolderStackConfig folder, Border anchorSlot, bool showActivated)
    {
        _flyout?.CloseCascadeChain("OpenFolderFlyout");

        _openFlyoutFolderId = folder.Id;
        _flyout = new StackFlyout(
            folder,
            _config,
            _configService,
            _folderStackService,
            dockBarHwnd: _hwnd,
            onHoverChanged: () => UpdateFloatingOpacity(immediate: false),
            onRecycleBinChanged: () => RefreshRecycleBinIcon(force: true));
        _flyout.Closed += (_, _) =>
        {
            _flyoutClosedUtc = DateTime.UtcNow;
            _flyout = null;
            UpdateFloatingOpacity(immediate: false);
        };

        Point iconTopLeftScreen = anchorSlot.PointToScreen(new Point(0, 0));
        double dpi = WindowHelper.GetDpiScale(_hwnd);
        double iconLeftDip = iconTopLeftScreen.X / dpi;
        double iconTopDip = iconTopLeftScreen.Y / dpi;
        double iconCenterXDip = iconLeftDip + (anchorSlot.ActualWidth / 2.0);
        double iconBottomDip = iconTopDip + anchorSlot.ActualHeight;
        double iconCenterYDip = iconTopDip + (anchorSlot.ActualHeight / 2.0);

        double gap = _config.FlyoutSpacing;
        double screenMidY = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height / 2.0);
        if (!_config.LockToTaskbar && iconCenterYDip < screenMidY)
        {
            _flyout.ShowAnchoredBelow(iconCenterXDip, iconBottomDip + gap, showActivated);
        }
        else
        {
            double anchorBottomDip = _config.LockToTaskbar ? (Top + 68.0 - gap) : (iconTopDip - gap);
            _flyout.ShowAnchoredAbove(iconCenterXDip, anchorBottomDip, showActivated);
        }

        UpdateFloatingOpacity(immediate: false);
    }

    #endregion
}
