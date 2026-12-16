using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using TrayStack.Core.Models;
using TrayStack.Core.Services;
using TrayStack.Native;

namespace TrayStack.App;

public partial class SettingsWindow : Window
{
    private sealed class DockListItem
    {
        public required FolderStackConfig Config { get; init; }
        public string DisplayName => Config.Kind switch
        {
            DockItemKind.RecycleBin => "回收站",
            DockItemKind.AppGroup => string.IsNullOrWhiteSpace(Config.DisplayName) ? "软件分组" : Config.DisplayName,
            DockItemKind.QuickAction => string.IsNullOrWhiteSpace(Config.DisplayName)
                ? BuiltInIconHelper.GetDefaultActionName(Config.ActionType)
                : Config.DisplayName,
            _ => string.IsNullOrWhiteSpace(Config.DisplayName) ? Config.FolderPath : Config.DisplayName
        };
        public string Subtitle => Config.Kind switch
        {
            DockItemKind.RecycleBin => "系统特殊项 · 拖拽文件至此删除",
            DockItemKind.AppGroup => $"软件分组 · {Config.Apps.Count} 项",
            DockItemKind.QuickAction => $"快捷小工具 · {BuiltInIconHelper.GetDefaultActionName(Config.ActionType)}",
            _ => Config.FolderPath
        };
        public ImageSource? Icon { get; init; }
    }

    private sealed class GroupAppListItem
    {
        public required AppDrawerItem Item { get; init; }
        public string DisplayName => string.IsNullOrWhiteSpace(Item.DisplayName)
            ? (Item.IsQuickAction ? BuiltInIconHelper.GetDefaultActionName(Item.ActionType) : Path.GetFileNameWithoutExtension(Item.TargetPath))
            : Item.DisplayName;
        public string Subtitle => Item.IsQuickAction
            ? $"[{BuiltInIconHelper.GetDefaultActionName(Item.ActionType)}]"
            : Item.TargetPath;
        public ImageSource? Icon { get; init; }
    }

    private sealed record ChoiceItem<T>(string Label, T Value)
    {
        public override string ToString() => Label;
    }

    private static readonly AppConfig DefaultConfig = new();

    private readonly AppConfig _config;
    private readonly ConfigService _configService;
    private readonly DockBarWindow _dockBarWindow;

    private int _loadingDepth = 1;
    private bool _isLoading => _loadingDepth > 0;

    private void WithLoadingGuard(Action action)
    {
        _loadingDepth++;
        try
        {
            action();
        }
        finally
        {
            _loadingDepth--;
        }
    }

    public SettingsWindow(AppConfig config, ConfigService configService, DockBarWindow dockBarWindow)
    {
        _loadingDepth = 1;
        try
        {
            InitializeComponent();

            _config = config;
            _configService = configService;
            _dockBarWindow = dockBarWindow;

            InitializeComboOptions();
            LoadSettingsToUI();

            Version? ver = Assembly.GetExecutingAssembly().GetName().Version;
            AppVersionText.Text = ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.0.0";
        }
        finally
        {
            _loadingDepth = 0;
        }

        _dockBarWindow.HorizontalOffsetChanged += OnDockOffsetChanged;
        Closed += (_, _) =>
        {
            _dockBarWindow.HorizontalOffsetChanged -= OnDockOffsetChanged;
            FoldersListBox.ItemsSource = null;
            GroupAppsListBox.ItemsSource = null;
            MemoryHelper.ScheduleTrim();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        WindowHelper.DisableMaximizeButton(hwnd);
    }

    private void InitializeComboOptions()
    {
        GlobalSortFieldCombo.ItemsSource = new[]
        {
            new ChoiceItem<StackSortField>("修改时间", StackSortField.ModifiedTime),
            new ChoiceItem<StackSortField>("创建时间", StackSortField.CreationTime),
            new ChoiceItem<StackSortField>("文件名 (自然排序)", StackSortField.Name),
            new ChoiceItem<StackSortField>("文件类型", StackSortField.FileType),
            new ChoiceItem<StackSortField>("文件大小", StackSortField.FileSize)
        };

        GlobalMaxItemsCombo.ItemsSource = new[]
        {
            new ChoiceItem<int>("20 项", 20),
            new ChoiceItem<int>("50 项", 50),
            new ChoiceItem<int>("100 项", 100),
            new ChoiceItem<int>("200 项", 200),
            new ChoiceItem<int>("不限制", 0)
        };

        FolderSortFieldCombo.ItemsSource = new[]
        {
            new ChoiceItem<StackSortField?>("跟随全局", null),
            new ChoiceItem<StackSortField?>("修改时间", StackSortField.ModifiedTime),
            new ChoiceItem<StackSortField?>("创建时间", StackSortField.CreationTime),
            new ChoiceItem<StackSortField?>("文件名 (自然排序)", StackSortField.Name),
            new ChoiceItem<StackSortField?>("文件类型", StackSortField.FileType),
            new ChoiceItem<StackSortField?>("文件大小", StackSortField.FileSize)
        };

        FolderSortDirCombo.ItemsSource = new[]
        {
            new ChoiceItem<bool?>("跟随全局", null),
            new ChoiceItem<bool?>("倒序 (降序)", true),
            new ChoiceItem<bool?>("正序 (升序)", false)
        };

        FolderMaxItemsCombo.ItemsSource = new[]
        {
            new ChoiceItem<int?>("跟随全局", null),
            new ChoiceItem<int?>("20 项", 20),
            new ChoiceItem<int?>("50 项", 50),
            new ChoiceItem<int?>("100 项", 100),
            new ChoiceItem<int?>("200 项", 200),
            new ChoiceItem<int?>("不限制", 0)
        };

        MaxExpandDepthCombo.ItemsSource = new[]
        {
            new ChoiceItem<int>("1 级", 1),
            new ChoiceItem<int>("2 级", 2),
            new ChoiceItem<int>("3 级 (默认)", 3),
            new ChoiceItem<int>("4 级", 4),
            new ChoiceItem<int>("5 级", 5)
        };

        RecycleBinDisplayModeCombo.ItemsSource = new[]
        {
            new ChoiceItem<RecycleBinDisplayMode>("自动识别空/满 (默认)", RecycleBinDisplayMode.Auto),
            new ChoiceItem<RecycleBinDisplayMode>("永远显示空", RecycleBinDisplayMode.AlwaysEmpty),
            new ChoiceItem<RecycleBinDisplayMode>("永远显示满", RecycleBinDisplayMode.AlwaysFull)
        };

        QuickActionTypeCombo.ItemsSource = new[]
        {
            new ChoiceItem<QuickActionType>("一键锁屏", QuickActionType.LockScreen),
            new ChoiceItem<QuickActionType>("切换静音", QuickActionType.ToggleMute),
            new ChoiceItem<QuickActionType>("剪贴板历史 (Win+V)", QuickActionType.ClipboardHistory),
            new ChoiceItem<QuickActionType>("显示/恢复桌面 (Win+D)", QuickActionType.ToggleDesktop),
            new ChoiceItem<QuickActionType>("自定义命令/脚本", QuickActionType.CustomCommand)
        };

        CollapsedStyleCombo.ItemsSource = new[]
        {
            new ChoiceItem<string>("左箭头小图标", "Arrow"),
            new ChoiceItem<string>("极细呼吸竖条", "Bar")
        };
    }

    private void LoadSettingsToUI()
    {
        RefreshFolderList(0);

        SelectComboValue(GlobalSortFieldCombo, _config.DefaultSortField);
        SortDescRadio.IsChecked = _config.DefaultSortDescending;
        SortAscRadio.IsChecked = !_config.DefaultSortDescending;
        FoldersFirstCheck.IsChecked = _config.FoldersFirst;

        SelectComboValue(GlobalMaxItemsCombo, _config.MaxStackItems);
        GlobalMaxItemsBox.Text = _config.MaxStackItems.ToString();

        ViewListRadio.IsChecked = _config.ViewMode == StackViewMode.List;
        ViewGridRadio.IsChecked = _config.ViewMode == StackViewMode.Grid;
        SubfolderHoverExpandCheck.IsChecked = _config.EnableSubfolderHoverExpand;
        ShowFileThumbnailsCheck.IsChecked = _config.ShowFileThumbnails;
        SelectComboValue(MaxExpandDepthCombo, _config.MaxSubfolderExpandDepth);

        OffsetSlider.Value = _config.HorizontalOffset;
        OffsetValueText.Text = $"{_config.HorizontalOffset:0}";

        LockToTaskbarCheck.IsChecked = _config.LockToTaskbar;
        FloatingIdleOpacitySlider.Value = Math.Round(_config.FloatingIdleOpacity * 100.0);
        FloatingIdleOpacityText.Text = $"{FloatingIdleOpacitySlider.Value:0}%";
        FloatingHoverOpacitySlider.Value = Math.Round(_config.FloatingHoverOpacity * 100.0);
        FloatingHoverOpacityText.Text = $"{FloatingHoverOpacitySlider.Value:0}%";
        UpdateFloatingControlsVisibility();

        AutoDockWidthCheck.IsChecked = _config.AutoDockWidth;
        SyncManualDockWidthMinimum();
        ManualDockWidthSlider.IsEnabled = !_config.AutoDockWidth;

        IconSizeSlider.Value = _config.IconSize;
        IconSizeValueText.Text = $"{_config.IconSize:0}";

        IconSpacingSlider.Value = _config.IconSpacing;
        IconSpacingValueText.Text = $"{_config.IconSpacing:0}";

        HoverLabelSpacingSlider.Value = _config.HoverLabelSpacing;
        HoverLabelSpacingText.Text = $"{_config.HoverLabelSpacing:0}px";

        FlyoutSpacingSlider.Value = _config.FlyoutSpacing;
        FlyoutSpacingText.Text = $"{_config.FlyoutSpacing:0}px";

        HoverZoomCheck.IsChecked = _config.HoverZoomEnabled;
        HoverZoomScaleSlider.Value = _config.HoverZoomScale;
        HoverZoomScaleValueText.Text = $"{_config.HoverZoomScale:0.00}x";
        ShowHoverLabelCheck.IsChecked = _config.ShowHoverLabel;

        UpdateColorControlsFromConfig();

        ShowCollapseButtonCheck.IsChecked = _config.ShowCollapseButton;
        MiddleClickCollapseCheck.IsChecked = _config.EnableMiddleClickCollapse;
        AutoCollapseOnOverlapCheck.IsChecked = _config.AutoCollapseOnTaskbarOverlap;
        SelectComboValue(CollapsedStyleCombo, _config.CollapsedStyle);

        StartupCheck.IsChecked = StartupService.IsEnabled();
    }

    private void UpdateColorControlsFromConfig()
    {
        DockBgSwatch.Background = ParseHexBrush(_config.DockBackgroundColor);
        DockBgOpacitySlider.Value = Math.Round(_config.DockBackgroundOpacity * 100.0);
        DockBgOpacityText.Text = $"{DockBgOpacitySlider.Value:0}%";

        HoverHighlightSwatch.Background = ParseHexBrush(_config.HoverHighlightColor);
        HoverHighlightOpacitySlider.Value = Math.Round(_config.HoverHighlightOpacity * 100.0);
        HoverHighlightOpacityText.Text = $"{HoverHighlightOpacitySlider.Value:0}%";
    }

    private static Brush ParseHexBrush(string hex)
    {
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
        catch
        {
            return new SolidColorBrush(Color.FromRgb(0x1E, 0x20, 0x25));
        }
    }

    private static void SelectComboValue<T>(ComboBox combo, T value)
    {
        foreach (var item in combo.Items)
        {
            if (item is ChoiceItem<T> choice && EqualityComparer<T>.Default.Equals(choice.Value, value))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = -1;
    }

    private void SyncManualDockWidthMinimum()
    {
        double minWidth = _dockBarWindow.GetMinimumContentWidth();
        WithLoadingGuard(() =>
        {
            ManualDockWidthSlider.Minimum = minWidth;
            if (_config.ManualDockWidth < minWidth)
            {
                _config.ManualDockWidth = minWidth;
            }
            ManualDockWidthSlider.Value = _config.ManualDockWidth;
            ManualDockWidthText.Text = $"{_config.ManualDockWidth:0}";
        });
    }

    private void SaveAndSyncDock()
    {
        _configService.Save(_config);
        _dockBarWindow.ApplyConfigChanges();
        SyncManualDockWidthMinimum();
    }

    private void OnDockOffsetChanged(double newOffset)
    {
        Dispatcher.BeginInvoke(() => WithLoadingGuard(() =>
        {
            OffsetSlider.Value = newOffset;
            OffsetValueText.Text = $"{newOffset:0}";
        }));
    }

    #region Navigation

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (TabFolders == null || TabSorting == null || TabAppearance == null) return;

        TabFolders.Visibility = NavFolders.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TabSorting.Visibility = NavSorting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TabAppearance.Visibility = NavAppearance.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    #endregion

    #region Tab 1: Folders & Recycle Bin

    private void RefreshFolderList(int selectIndex)
    {
        var items = _config.Folders.Select(f => new DockListItem
        {
            Config = f,
            Icon = ResolveItemIcon(f)
        }).ToList();

        FoldersListBox.ItemsSource = items;
        if (items.Count > 0)
        {
            FoldersListBox.SelectedIndex = Math.Clamp(selectIndex, 0, items.Count - 1);
        }
        else
        {
            FolderDetailCard.IsEnabled = false;
            FolderDetailCard.Visibility = Visibility.Visible;
            RecycleBinDetailCard.Visibility = Visibility.Collapsed;
        }
    }

    private ImageSource? ResolveItemIcon(FolderStackConfig item)
    {
        if (item.Kind == DockItemKind.RecycleBin)
        {
            return ResolveRecycleIcon(isEmpty: false);
        }

        if (!string.IsNullOrWhiteSpace(item.CustomIconPath))
        {
            ImageSource? custom = ShellHelper.LoadCustomIcon(item.CustomIconPath);
            if (custom != null) return custom;
        }

        return item.Kind switch
        {
            DockItemKind.AppGroup => BuiltInIconHelper.GetAppGroupIcon(),
            DockItemKind.QuickAction => BuiltInIconHelper.GetQuickActionIcon(item.ActionType),
            _ => ShellHelper.GetIcon(item.FolderPath, isDirectory: true, largeIcon: true)
        };
    }

    private ImageSource? ResolveRecycleIcon(bool isEmpty)
    {
        string? customPath = isEmpty
            ? _config.RecycleBin.CustomEmptyIconPath
            : _config.RecycleBin.CustomFullIconPath;

        if (!string.IsNullOrWhiteSpace(customPath))
        {
            ImageSource? custom = ShellHelper.LoadCustomIcon(customPath);
            if (custom != null) return custom;
        }
        return RecycleBinHelper.GetRecycleBinIcon(isEmpty);
    }

    private FolderStackConfig? GetSelectedItem() =>
        (FoldersListBox.SelectedItem as DockListItem)?.Config;

    private void FoldersListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FolderStackConfig? item = GetSelectedItem();
        if (item == null)
        {
            FolderDetailCard.IsEnabled = false;
            FolderDetailCard.Visibility = Visibility.Visible;
            RecycleBinDetailCard.Visibility = Visibility.Collapsed;
            AppGroupDetailCard.Visibility = Visibility.Collapsed;
            QuickActionDetailCard.Visibility = Visibility.Collapsed;
            RemoveFolderButton.IsEnabled = false;
            return;
        }

        WithLoadingGuard(() =>
        {
            FolderDetailCard.Visibility = Visibility.Collapsed;
            RecycleBinDetailCard.Visibility = Visibility.Collapsed;
            AppGroupDetailCard.Visibility = Visibility.Collapsed;
            QuickActionDetailCard.Visibility = Visibility.Collapsed;

            switch (item.Kind)
            {
                case DockItemKind.RecycleBin:
                    RemoveFolderButton.IsEnabled = false;
                    RecycleBinDetailCard.Visibility = Visibility.Visible;
                    RecycleBinVisibleCheck.IsChecked = _config.RecycleBin.IsVisible;
                    SelectComboValue(RecycleBinDisplayModeCombo, _config.RecycleBin.DisplayMode);
                    RecycleEmptyIconPreview.Source = ResolveRecycleIcon(isEmpty: true);
                    RecycleFullIconPreview.Source = ResolveRecycleIcon(isEmpty: false);
                    break;

                case DockItemKind.AppGroup:
                    RemoveFolderButton.IsEnabled = true;
                    AppGroupDetailCard.Visibility = Visibility.Visible;
                    AppGroupNameBox.Text = item.DisplayName;
                    AppGroupIconPreview.Source = ResolveItemIcon(item);
                    RefreshGroupAppsList(item, 0);
                    break;

                case DockItemKind.QuickAction:
                    RemoveFolderButton.IsEnabled = true;
                    QuickActionDetailCard.Visibility = Visibility.Visible;
                    QuickActionNameBox.Text = item.DisplayName;
                    SelectComboValue(QuickActionTypeCombo, item.ActionType);
                    QuickActionCommandBox.Text = item.CommandText;
                    QuickActionSilentCheck.IsChecked = item.RunSilent;
                    QuickActionCommandPanel.Visibility = item.ActionType == QuickActionType.CustomCommand
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    QuickActionIconPreview.Source = ResolveItemIcon(item);
                    break;

                default:
                    RemoveFolderButton.IsEnabled = true;
                    FolderDetailCard.Visibility = Visibility.Visible;
                    FolderDetailCard.IsEnabled = true;
                    FolderNameBox.Text = item.DisplayName;
                    SelectedFolderIconPreview.Source = ResolveItemIcon(item);
                    SelectComboValue(FolderSortFieldCombo, item.SortFieldOverride);
                    SelectComboValue(FolderSortDirCombo, item.SortDescendingOverride);
                    SelectComboValue(FolderMaxItemsCombo, item.MaxItemsOverride);
                    break;
            }
        });
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Any(Directory.Exists))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            bool added = false;
            foreach (string path in paths.Where(Directory.Exists))
            {
                AddFolderPath(path);
                added = true;
            }

            if (added)
            {
                NavFolders.IsChecked = true;
            }
        }
        e.Handled = true;
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择要添加到任务栏的文件夹"
        };

        if (dialog.ShowDialog(this) == true && Directory.Exists(dialog.FolderName))
        {
            AddFolderPath(dialog.FolderName);
        }
    }

    private void AddFolderPath(string folderPath)
    {
        string normalized = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (_config.Folders.Any(f => f.Kind == DockItemKind.Folder && string.Equals(f.FolderPath, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        string displayName = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(displayName)) displayName = normalized;

        _config.Folders.Add(new FolderStackConfig
        {
            Kind = DockItemKind.Folder,
            FolderPath = normalized,
            DisplayName = displayName
        });

        SaveAndSyncDock();
        RefreshFolderList(_config.Folders.Count - 1);
    }

    private void AddAppGroup_Click(object sender, RoutedEventArgs e)
    {
        _config.Folders.Add(new FolderStackConfig
        {
            Kind = DockItemKind.AppGroup,
            DisplayName = "常用软件"
        });

        SaveAndSyncDock();
        RefreshFolderList(_config.Folders.Count - 1);
    }

    private void AddQuickActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (AddQuickActionButton.ContextMenu != null)
        {
            AddQuickActionButton.ContextMenu.PlacementTarget = AddQuickActionButton;
            AddQuickActionButton.ContextMenu.IsOpen = true;
        }
    }

    private void AddQuickActionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is string tag && Enum.TryParse(tag, out QuickActionType actionType))
        {
            _config.Folders.Add(new FolderStackConfig
            {
                Kind = DockItemKind.QuickAction,
                ActionType = actionType,
                DisplayName = BuiltInIconHelper.GetDefaultActionName(actionType)
            });

            SaveAndSyncDock();
            RefreshFolderList(_config.Folders.Count - 1);
        }
    }

    private void MoveFolderUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = FoldersListBox.SelectedIndex;
        if (idx <= 0 || idx >= _config.Folders.Count) return;

        (_config.Folders[idx - 1], _config.Folders[idx]) = (_config.Folders[idx], _config.Folders[idx - 1]);
        SaveAndSyncDock();
        RefreshFolderList(idx - 1);
    }

    private void MoveFolderDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = FoldersListBox.SelectedIndex;
        if (idx < 0 || idx >= _config.Folders.Count - 1) return;

        (_config.Folders[idx + 1], _config.Folders[idx]) = (_config.Folders[idx], _config.Folders[idx + 1]);
        SaveAndSyncDock();
        RefreshFolderList(idx + 1);
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        int idx = FoldersListBox.SelectedIndex;
        if (idx < 0 || idx >= _config.Folders.Count) return;
        FolderStackConfig target = _config.Folders[idx];
        if (target.Kind == DockItemKind.RecycleBin) return;

        IconCacheService.DeleteCachedIcon(target.CustomIconPath);
        foreach (AppDrawerItem app in target.Apps)
        {
            IconCacheService.DeleteCachedIcon(app.CustomIconPath);
        }

        _config.Folders.RemoveAt(idx);
        SaveAndSyncDock();
        RefreshFolderList(Math.Max(0, idx - 1));
    }

    private void FolderNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        FolderStackConfig? folder = GetSelectedItem();
        if (folder == null || folder.IsRecycleBin) return;

        folder.DisplayName = FolderNameBox.Text.Trim();
        int idx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();

        WithLoadingGuard(() => RefreshFolderList(idx));
    }

    private string? PickIconFile(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "图标与图片 (*.ico;*.png;*.exe;*.jpg;*.bmp)|*.ico;*.png;*.exe;*.jpg;*.bmp|所有文件 (*.*)|*.*"
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void ChooseCustomIcon_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? folder = GetSelectedItem();
        if (folder == null || folder.IsRecycleBin) return;

        string? file = PickIconFile("选择文件夹自定义图标");
        if (file != null)
        {
            string? cached = IconCacheService.ImportIcon(file, folder.CustomIconPath);
            if (cached == null) return;

            folder.CustomIconPath = cached;
            SelectedFolderIconPreview.Source = ResolveItemIcon(folder);
            int idx = FoldersListBox.SelectedIndex;
            SaveAndSyncDock();
            RefreshFolderList(idx);
        }
    }

    private void ResetCustomIcon_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? folder = GetSelectedItem();
        if (folder == null || folder.IsRecycleBin) return;

        IconCacheService.DeleteCachedIcon(folder.CustomIconPath);
        folder.CustomIconPath = null;
        SelectedFolderIconPreview.Source = ResolveItemIcon(folder);
        int idx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();
        RefreshFolderList(idx);
    }

    private void FolderOverride_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        FolderStackConfig? folder = GetSelectedItem();
        if (folder == null || folder.IsRecycleBin) return;

        if (FolderSortFieldCombo.SelectedItem is ChoiceItem<StackSortField?> fieldChoice)
            folder.SortFieldOverride = fieldChoice.Value;

        if (FolderSortDirCombo.SelectedItem is ChoiceItem<bool?> dirChoice)
            folder.SortDescendingOverride = dirChoice.Value;

        if (FolderMaxItemsCombo.SelectedItem is ChoiceItem<int?> maxChoice)
            folder.MaxItemsOverride = maxChoice.Value;

        _configService.Save(_config);
    }

    private void RecycleBinConfig_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.RecycleBin.IsVisible = RecycleBinVisibleCheck.IsChecked == true;
        if (RecycleBinDisplayModeCombo.SelectedItem is ChoiceItem<RecycleBinDisplayMode> modeChoice)
        {
            _config.RecycleBin.DisplayMode = modeChoice.Value;
        }
        SaveAndSyncDock();
    }

    private void ChooseRecycleEmptyIcon_Click(object sender, RoutedEventArgs e)
    {
        string? file = PickIconFile("选择回收站空状态图标");
        if (file != null)
        {
            string? cached = IconCacheService.ImportIcon(file, _config.RecycleBin.CustomEmptyIconPath);
            if (cached == null) return;

            _config.RecycleBin.CustomEmptyIconPath = cached;
            RecycleEmptyIconPreview.Source = ResolveRecycleIcon(isEmpty: true);
            SaveAndSyncDock();
        }
    }

    private void ResetRecycleEmptyIcon_Click(object sender, RoutedEventArgs e)
    {
        IconCacheService.DeleteCachedIcon(_config.RecycleBin.CustomEmptyIconPath);
        _config.RecycleBin.CustomEmptyIconPath = null;
        RecycleEmptyIconPreview.Source = ResolveRecycleIcon(isEmpty: true);
        SaveAndSyncDock();
    }

    private void ChooseRecycleFullIcon_Click(object sender, RoutedEventArgs e)
    {
        string? file = PickIconFile("选择回收站满状态图标");
        if (file != null)
        {
            string? cached = IconCacheService.ImportIcon(file, _config.RecycleBin.CustomFullIconPath);
            if (cached == null) return;

            _config.RecycleBin.CustomFullIconPath = cached;
            RecycleFullIconPreview.Source = ResolveRecycleIcon(isEmpty: false);
            int idx = FoldersListBox.SelectedIndex;
            SaveAndSyncDock();
            RefreshFolderList(idx);
        }
    }

    private void ResetRecycleFullIcon_Click(object sender, RoutedEventArgs e)
    {
        IconCacheService.DeleteCachedIcon(_config.RecycleBin.CustomFullIconPath);
        _config.RecycleBin.CustomFullIconPath = null;
        RecycleFullIconPreview.Source = ResolveRecycleIcon(isEmpty: false);
        int idx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();
        RefreshFolderList(idx);
    }

    #endregion

    #region Tab 1: App Group & Quick Action Editors

    private static readonly HashSet<string> SupportedAppExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".bat", ".cmd", ".ps1"
    };

    private void RefreshGroupAppsList(FolderStackConfig group, int selectIndex)
    {
        var items = group.Apps.Select(app => new GroupAppListItem
        {
            Item = app,
            Icon = app.IsQuickAction
                ? BuiltInIconHelper.GetQuickActionIcon(app.ActionType)
                : (!string.IsNullOrWhiteSpace(app.CustomIconPath)
                    ? ShellHelper.LoadCustomIcon(app.CustomIconPath)
                    : ShellHelper.GetIcon(app.TargetPath, isDirectory: false, largeIcon: false))
        }).ToList();

        GroupAppsListBox.ItemsSource = items;
        if (items.Count > 0)
        {
            GroupAppsListBox.SelectedIndex = Math.Clamp(selectIndex, 0, items.Count - 1);
        }
        else
        {
            GroupAppEditPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void AppGroupNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        group.DisplayName = AppGroupNameBox.Text.Trim();
        int idx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();
        WithLoadingGuard(() => RefreshFolderList(idx));
    }

    private void ChooseAppGroupIcon_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        string? file = PickIconFile("选择软件分组图标");
        if (file != null)
        {
            string? cached = IconCacheService.ImportIcon(file, group.CustomIconPath);
            if (cached == null) return;

            group.CustomIconPath = cached;
            AppGroupIconPreview.Source = ResolveItemIcon(group);
            int idx = FoldersListBox.SelectedIndex;
            SaveAndSyncDock();
            RefreshFolderList(idx);
        }
    }

    private void ResetAppGroupIcon_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        IconCacheService.DeleteCachedIcon(group.CustomIconPath);
        group.CustomIconPath = null;
        AppGroupIconPreview.Source = ResolveItemIcon(group);
        int idx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();
        RefreshFolderList(idx);
    }

    private void GroupAppsListBox_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Any(f => File.Exists(f) && SupportedAppExtensions.Contains(Path.GetExtension(f))))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void GroupAppsListBox_Drop(object sender, DragEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            bool added = false;
            foreach (string file in files)
            {
                if (!File.Exists(file) || !SupportedAppExtensions.Contains(Path.GetExtension(file))) continue;

                group.Apps.Add(new AppDrawerItem
                {
                    IsQuickAction = false,
                    TargetPath = file,
                    DisplayName = Path.GetFileNameWithoutExtension(file)
                });
                added = true;
            }

            if (added)
            {
                int dockIdx = FoldersListBox.SelectedIndex;
                SaveAndSyncDock();
                WithLoadingGuard(() =>
                {
                    RefreshFolderList(dockIdx);
                    RefreshGroupAppsList(group, group.Apps.Count - 1);
                });
            }
        }
        e.Handled = true;
    }

    private void AddProgramToGroup_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        var dialog = new OpenFileDialog
        {
            Title = "选择要添加到分组的程序或脚本",
            Multiselect = true,
            DereferenceLinks = false,
            Filter = "程序与脚本 (*.exe;*.lnk;*.bat;*.cmd;*.ps1)|*.exe;*.lnk;*.bat;*.cmd;*.ps1|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            foreach (string file in dialog.FileNames)
            {
                group.Apps.Add(new AppDrawerItem
                {
                    IsQuickAction = false,
                    TargetPath = file,
                    DisplayName = Path.GetFileNameWithoutExtension(file)
                });
            }

            int dockIdx = FoldersListBox.SelectedIndex;
            SaveAndSyncDock();
            WithLoadingGuard(() =>
            {
                RefreshFolderList(dockIdx);
                RefreshGroupAppsList(group, group.Apps.Count - 1);
            });
        }
    }

    private void AddQuickActionToGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (AddQuickActionToGroupButton.ContextMenu != null)
        {
            AddQuickActionToGroupButton.ContextMenu.PlacementTarget = AddQuickActionToGroupButton;
            AddQuickActionToGroupButton.ContextMenu.IsOpen = true;
        }
    }

    private void AddQuickActionToGroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        if (sender is MenuItem mi && mi.Tag is string tag && Enum.TryParse(tag, out QuickActionType actionType))
        {
            group.Apps.Add(new AppDrawerItem
            {
                IsQuickAction = true,
                ActionType = actionType,
                DisplayName = BuiltInIconHelper.GetDefaultActionName(actionType)
            });

            int dockIdx = FoldersListBox.SelectedIndex;
            SaveAndSyncDock();
            WithLoadingGuard(() =>
            {
                RefreshFolderList(dockIdx);
                RefreshGroupAppsList(group, group.Apps.Count - 1);
            });
        }
    }

    private void MoveGroupAppUp_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        int idx = GroupAppsListBox.SelectedIndex;
        if (idx <= 0 || idx >= group.Apps.Count) return;

        (group.Apps[idx - 1], group.Apps[idx]) = (group.Apps[idx], group.Apps[idx - 1]);
        SaveAndSyncDock();
        WithLoadingGuard(() => RefreshGroupAppsList(group, idx - 1));
    }

    private void MoveGroupAppDown_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        int idx = GroupAppsListBox.SelectedIndex;
        if (idx < 0 || idx >= group.Apps.Count - 1) return;

        (group.Apps[idx + 1], group.Apps[idx]) = (group.Apps[idx], group.Apps[idx + 1]);
        SaveAndSyncDock();
        WithLoadingGuard(() => RefreshGroupAppsList(group, idx + 1));
    }

    private void RemoveGroupApp_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? group = GetSelectedItem();
        if (group == null || group.Kind != DockItemKind.AppGroup) return;

        int idx = GroupAppsListBox.SelectedIndex;
        if (idx < 0 || idx >= group.Apps.Count) return;

        group.Apps.RemoveAt(idx);
        int dockIdx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();
        WithLoadingGuard(() =>
        {
            RefreshFolderList(dockIdx);
            RefreshGroupAppsList(group, Math.Max(0, idx - 1));
        });
    }

    private AppDrawerItem? GetSelectedGroupApp() =>
        (GroupAppsListBox.SelectedItem as GroupAppListItem)?.Item;

    private void GroupAppsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AppDrawerItem? app = GetSelectedGroupApp();
        if (app == null)
        {
            GroupAppEditPanel.Visibility = Visibility.Collapsed;
            return;
        }

        WithLoadingGuard(() =>
        {
            GroupAppEditPanel.Visibility = Visibility.Visible;
            GroupAppNameBox.Text = app.DisplayName;
            bool isCustomCmd = app.IsQuickAction && app.ActionType == QuickActionType.CustomCommand;
            GroupAppCommandPanel.Visibility = isCustomCmd ? Visibility.Visible : Visibility.Collapsed;
            if (isCustomCmd)
            {
                GroupAppCommandBox.Text = app.CommandText;
                GroupAppSilentCheck.IsChecked = app.RunSilent;
            }
        });
    }

    private void GroupAppNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        FolderStackConfig? group = GetSelectedItem();
        AppDrawerItem? app = GetSelectedGroupApp();
        if (group == null || app == null) return;

        app.DisplayName = GroupAppNameBox.Text.Trim();
        int idx = GroupAppsListBox.SelectedIndex;
        _configService.Save(_config);
        WithLoadingGuard(() => RefreshGroupAppsList(group, idx));
    }

    private void GroupAppCommand_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        AppDrawerItem? app = GetSelectedGroupApp();
        if (app == null) return;

        app.CommandText = GroupAppCommandBox.Text.Trim();
        app.RunSilent = GroupAppSilentCheck.IsChecked == true;
        _configService.Save(_config);
    }

    private void QuickActionNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        FolderStackConfig? item = GetSelectedItem();
        if (item == null || item.Kind != DockItemKind.QuickAction) return;

        item.DisplayName = QuickActionNameBox.Text.Trim();
        int idx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();
        WithLoadingGuard(() => RefreshFolderList(idx));
    }

    private void QuickActionTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        FolderStackConfig? item = GetSelectedItem();
        if (item == null || item.Kind != DockItemKind.QuickAction) return;

        if (QuickActionTypeCombo.SelectedItem is ChoiceItem<QuickActionType> choice)
        {
            item.ActionType = choice.Value;
            QuickActionCommandPanel.Visibility = choice.Value == QuickActionType.CustomCommand
                ? Visibility.Visible
                : Visibility.Collapsed;
            QuickActionIconPreview.Source = ResolveItemIcon(item);
            int idx = FoldersListBox.SelectedIndex;
            SaveAndSyncDock();
            WithLoadingGuard(() => RefreshFolderList(idx));
        }
    }

    private void QuickActionCommand_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        FolderStackConfig? item = GetSelectedItem();
        if (item == null || item.Kind != DockItemKind.QuickAction) return;

        item.CommandText = QuickActionCommandBox.Text.Trim();
        item.RunSilent = QuickActionSilentCheck.IsChecked == true;
        _configService.Save(_config);
    }

    private void ChooseQuickActionIcon_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? item = GetSelectedItem();
        if (item == null || item.Kind != DockItemKind.QuickAction) return;

        string? file = PickIconFile("选择快捷小工具图标");
        if (file != null)
        {
            string? cached = IconCacheService.ImportIcon(file, item.CustomIconPath);
            if (cached == null) return;

            item.CustomIconPath = cached;
            QuickActionIconPreview.Source = ResolveItemIcon(item);
            int idx = FoldersListBox.SelectedIndex;
            SaveAndSyncDock();
            RefreshFolderList(idx);
        }
    }

    private void ResetQuickActionIcon_Click(object sender, RoutedEventArgs e)
    {
        FolderStackConfig? item = GetSelectedItem();
        if (item == null || item.Kind != DockItemKind.QuickAction) return;

        IconCacheService.DeleteCachedIcon(item.CustomIconPath);
        item.CustomIconPath = null;
        QuickActionIconPreview.Source = ResolveItemIcon(item);
        int idx = FoldersListBox.SelectedIndex;
        SaveAndSyncDock();
        RefreshFolderList(idx);
    }

    #endregion

    #region Tab 2: Sorting & Display

    private void GlobalSort_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        if (GlobalSortFieldCombo.SelectedItem is ChoiceItem<StackSortField> fieldChoice)
            _config.DefaultSortField = fieldChoice.Value;

        _config.DefaultSortDescending = SortDescRadio.IsChecked == true;
        _config.FoldersFirst = FoldersFirstCheck.IsChecked == true;
        _configService.Save(_config);
    }

    private void GlobalMaxItemsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (GlobalMaxItemsCombo.SelectedItem is ChoiceItem<int> maxChoice)
        {
            _config.MaxStackItems = maxChoice.Value;
            WithLoadingGuard(() => GlobalMaxItemsBox.Text = maxChoice.Value.ToString());
            _configService.Save(_config);
        }
    }

    private void GlobalMaxItemsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        if (int.TryParse(GlobalMaxItemsBox.Text.Trim(), out int val) && val >= 0)
        {
            _config.MaxStackItems = val;
            WithLoadingGuard(() => SelectComboValue(GlobalMaxItemsCombo, val));
            _configService.Save(_config);
        }
    }

    private void ViewMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.ViewMode = ViewGridRadio.IsChecked == true ? StackViewMode.Grid : StackViewMode.List;
        _configService.Save(_config);
    }

    private void SubfolderCascade_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.EnableSubfolderHoverExpand = SubfolderHoverExpandCheck.IsChecked == true;
        if (MaxExpandDepthCombo.SelectedItem is ChoiceItem<int> depthChoice)
        {
            _config.MaxSubfolderExpandDepth = depthChoice.Value;
        }
        _configService.Save(_config);
    }

    private void ShowFileThumbnails_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        bool enabled = ShowFileThumbnailsCheck.IsChecked == true;
        _config.ShowFileThumbnails = enabled;
        _configService.Save(_config);

        if (!enabled)
        {
            ShellHelper.ClearThumbnailCache();
            MemoryHelper.TrimNow();
        }
    }

    #endregion

    #region Tab 3: Appearance & Colors

    private void UpdateFloatingControlsVisibility()
    {
        bool locked = _config.LockToTaskbar;
        TaskbarOffsetRow.IsEnabled = locked;
        FloatingOpacityPanel.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LockToTaskbar_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.LockToTaskbar = LockToTaskbarCheck.IsChecked == true;
        UpdateFloatingControlsVisibility();
        SaveAndSyncDock();
    }

    private void FloatingIdleOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.FloatingIdleOpacity = Math.Round(FloatingIdleOpacitySlider.Value) / 100.0;
        FloatingIdleOpacityText.Text = $"{FloatingIdleOpacitySlider.Value:0}%";
        SaveAndSyncDock();
    }

    private void FloatingHoverOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.FloatingHoverOpacity = Math.Round(FloatingHoverOpacitySlider.Value) / 100.0;
        FloatingHoverOpacityText.Text = $"{FloatingHoverOpacitySlider.Value:0}%";
        SaveAndSyncDock();
    }

    private void AutoDockWidth_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.AutoDockWidth = AutoDockWidthCheck.IsChecked == true;
        ManualDockWidthSlider.IsEnabled = !_config.AutoDockWidth;
        SyncManualDockWidthMinimum();
        SaveAndSyncDock();
    }

    private void ManualDockWidthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.ManualDockWidth = Math.Round(ManualDockWidthSlider.Value);
        ManualDockWidthText.Text = $"{_config.ManualDockWidth:0}";
        SaveAndSyncDock();
    }

    private void OffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;

        double val = Math.Round(OffsetSlider.Value, 1);
        _config.HorizontalOffset = val;
        OffsetValueText.Text = $"{val:0}";
        SaveAndSyncDock();
    }

    private void IconSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.IconSize = Math.Round(IconSizeSlider.Value);
        IconSizeValueText.Text = $"{_config.IconSize:0}";
        SaveAndSyncDock();
    }

    private void IconSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.IconSpacing = Math.Round(IconSpacingSlider.Value);
        IconSpacingValueText.Text = $"{_config.IconSpacing:0}";
        SaveAndSyncDock();
    }

    private void HoverLabelSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.HoverLabelSpacing = Math.Round(HoverLabelSpacingSlider.Value);
        HoverLabelSpacingText.Text = $"{_config.HoverLabelSpacing:0}px";
        SaveAndSyncDock();
    }

    private void FlyoutSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.FlyoutSpacing = Math.Round(FlyoutSpacingSlider.Value);
        FlyoutSpacingText.Text = $"{_config.FlyoutSpacing:0}px";
        SaveAndSyncDock();
    }

    private void ApplyColorPreset(string dockHex, double dockOpacity, string hoverHex, double hoverOpacity)
    {
        _config.DockBackgroundColor = dockHex;
        _config.DockBackgroundOpacity = dockOpacity;
        _config.HoverHighlightColor = hoverHex;
        _config.HoverHighlightOpacity = hoverOpacity;

        WithLoadingGuard(UpdateColorControlsFromConfig);
        SaveAndSyncDock();
    }

    private void PresetTransparent_Click(object sender, RoutedEventArgs e) =>
        ApplyColorPreset("#1E2025", 0.0, "#FFFFFF", 0.14);

    private void PresetLightFrosted_Click(object sender, RoutedEventArgs e) =>
        ApplyColorPreset("#F3F4F6", 0.82, "#000000", 0.10);

    private void PresetDarkCharcoal_Click(object sender, RoutedEventArgs e) =>
        ApplyColorPreset("#18191D", 0.88, "#FFFFFF", 0.16);

    private void PresetWin11Minimal_Click(object sender, RoutedEventArgs e) =>
        ApplyColorPreset("#2B2D35", 0.72, "#38BDF8", 0.22);

    private void PresetOceanBlue_Click(object sender, RoutedEventArgs e) =>
        ApplyColorPreset("#0F172A", 0.85, "#38BDF8", 0.24);

    private static string? ShowColorPicker(string currentHex)
    {
        System.Drawing.Color initial = System.Drawing.Color.FromArgb(0x1E, 0x20, 0x25);
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(currentHex);
            initial = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
        }
        catch
        {
            // Use fallback color.
        }

        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = initial
        };

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            return $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        }
        return null;
    }

    private void PickDockBgColor_Click(object sender, RoutedEventArgs e)
    {
        string? hex = ShowColorPicker(_config.DockBackgroundColor);
        if (hex == null) return;

        _config.DockBackgroundColor = hex;
        if (_config.DockBackgroundOpacity <= 0.01)
        {
            _config.DockBackgroundOpacity = 0.75;
        }

        WithLoadingGuard(UpdateColorControlsFromConfig);
        SaveAndSyncDock();
    }

    private void PickHoverHighlightColor_Click(object sender, RoutedEventArgs e)
    {
        string? hex = ShowColorPicker(_config.HoverHighlightColor);
        if (hex == null) return;

        _config.HoverHighlightColor = hex;
        if (_config.HoverHighlightOpacity <= 0.01)
        {
            _config.HoverHighlightOpacity = 0.20;
        }

        WithLoadingGuard(UpdateColorControlsFromConfig);
        SaveAndSyncDock();
    }

    private void DockBgOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.DockBackgroundOpacity = Math.Round(DockBgOpacitySlider.Value) / 100.0;
        DockBgOpacityText.Text = $"{DockBgOpacitySlider.Value:0}%";
        SaveAndSyncDock();
    }

    private void HoverHighlightOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        _config.HoverHighlightOpacity = Math.Round(HoverHighlightOpacitySlider.Value) / 100.0;
        HoverHighlightOpacityText.Text = $"{HoverHighlightOpacitySlider.Value:0}%";
        SaveAndSyncDock();
    }

    private void HoverZoomCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.HoverZoomEnabled = HoverZoomCheck.IsChecked == true;
        SaveAndSyncDock();
    }

    private void ShowHoverLabelCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.ShowHoverLabel = ShowHoverLabelCheck.IsChecked == true;
        SaveAndSyncDock();
    }

    private void HoverZoomScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        double val = Math.Round(HoverZoomScaleSlider.Value, 2);
        _config.HoverZoomScale = val;
        HoverZoomScaleValueText.Text = $"{val:0.00}x";
        SaveAndSyncDock();
    }

    private void StartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        StartupService.SetEnabled(StartupCheck.IsChecked == true);
    }

    private void CollapseSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.ShowCollapseButton = ShowCollapseButtonCheck.IsChecked == true;
        _config.EnableMiddleClickCollapse = MiddleClickCollapseCheck.IsChecked == true;
        _config.AutoCollapseOnTaskbarOverlap = AutoCollapseOnOverlapCheck.IsChecked == true;
        if (CollapsedStyleCombo.SelectedItem is ChoiceItem<string> styleChoice)
        {
            _config.CollapsedStyle = styleChoice.Value;
        }
        SaveAndSyncDock();
    }

    #endregion

    #region Reset Handlers

    private void ResetWithGuard(Action applyReset)
    {
        WithLoadingGuard(applyReset);
        SaveAndSyncDock();
    }

    private void ResetOffset_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.HorizontalOffset = DefaultConfig.HorizontalOffset;
        OffsetSlider.Value = _config.HorizontalOffset;
        OffsetValueText.Text = $"{_config.HorizontalOffset:0}";
    });

    private void ResetFloatingIdleOpacity_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.FloatingIdleOpacity = DefaultConfig.FloatingIdleOpacity;
        FloatingIdleOpacitySlider.Value = Math.Round(_config.FloatingIdleOpacity * 100.0);
        FloatingIdleOpacityText.Text = $"{FloatingIdleOpacitySlider.Value:0}%";
    });

    private void ResetFloatingHoverOpacity_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.FloatingHoverOpacity = DefaultConfig.FloatingHoverOpacity;
        FloatingHoverOpacitySlider.Value = Math.Round(_config.FloatingHoverOpacity * 100.0);
        FloatingHoverOpacityText.Text = $"{FloatingHoverOpacitySlider.Value:0}%";
    });

    private void ResetDockWidth_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.AutoDockWidth = DefaultConfig.AutoDockWidth;
        _config.ManualDockWidth = DefaultConfig.ManualDockWidth;
        AutoDockWidthCheck.IsChecked = _config.AutoDockWidth;
        SyncManualDockWidthMinimum();
        ManualDockWidthSlider.IsEnabled = !_config.AutoDockWidth;
    });

    private void ResetIconSize_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.IconSize = DefaultConfig.IconSize;
        IconSizeSlider.Value = _config.IconSize;
        IconSizeValueText.Text = $"{_config.IconSize:0}";
    });

    private void ResetIconSpacing_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.IconSpacing = DefaultConfig.IconSpacing;
        IconSpacingSlider.Value = _config.IconSpacing;
        IconSpacingValueText.Text = $"{_config.IconSpacing:0}";
    });

    private void ResetHoverLabelSpacing_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.HoverLabelSpacing = DefaultConfig.HoverLabelSpacing;
        HoverLabelSpacingSlider.Value = _config.HoverLabelSpacing;
        HoverLabelSpacingText.Text = $"{_config.HoverLabelSpacing:0}px";
    });

    private void ResetFlyoutSpacing_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.FlyoutSpacing = DefaultConfig.FlyoutSpacing;
        FlyoutSpacingSlider.Value = _config.FlyoutSpacing;
        FlyoutSpacingText.Text = $"{_config.FlyoutSpacing:0}px";
    });

    private void ResetDockBgOpacity_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.DockBackgroundOpacity = DefaultConfig.DockBackgroundOpacity;
        UpdateColorControlsFromConfig();
    });

    private void ResetHoverHighlightOpacity_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.HoverHighlightOpacity = DefaultConfig.HoverHighlightOpacity;
        UpdateColorControlsFromConfig();
    });

    private void ResetHoverZoomScale_Click(object sender, RoutedEventArgs e) => ResetWithGuard(() =>
    {
        _config.HoverZoomScale = DefaultConfig.HoverZoomScale;
        HoverZoomScaleSlider.Value = _config.HoverZoomScale;
        HoverZoomScaleValueText.Text = $"{_config.HoverZoomScale:0.00}x";
    });

    #endregion
}
