using System.Windows;
using System.Windows.Media;
using TrayStack.Core.Models;
using TrayStack.Native;

namespace TrayStack.App;

/// <summary>
/// Provides crisp frozen Fluent vector icons and execution dispatch for App Groups and Quick Actions.
/// </summary>
public static class BuiltInIconHelper
{
    private static readonly ImageSource AppGroupIcon = CreateDrawingIcon(
        ("#38BDF8", "M3,3 H11 V11 H3 Z M13,3 H21 V11 H13 Z M3,13 H11 V21 H3 Z M13,13 H21 V21 H13 Z", false));

    private static readonly ImageSource LockScreenIcon = CreateDrawingIcon(
        ("#F59E0B", "M6,10 H18 A2,2 0 0 1 20,12 V20 A2,2 0 0 1 18,22 H6 A2,2 0 0 1 4,20 V12 A2,2 0 0 1 6,10 Z", false),
        ("#FDE68A", "M8,10 V7 A4,4 0 0 1 16,7 V10", true));

    private static readonly ImageSource ToggleMuteIcon = CreateDrawingIcon(
        ("#EF4444", "M4,9 H8 L14,4 V20 L8,15 H4 Z", false),
        ("#FCA5A5", "M17,8 L22,16 M22,8 L17,16", true));

    private static readonly ImageSource ClipboardIcon = CreateDrawingIcon(
        ("#38BDF8", "M6,5 H18 A2,2 0 0 1 20,7 V20 A2,2 0 0 1 18,22 H6 A2,2 0 0 1 4,20 V7 A2,2 0 0 1 6,5 Z", false),
        ("#BAE6FD", "M9,3 H15 V6 H9 Z M8,11 H16 M8,15 H14", true));

    private static readonly ImageSource DesktopIcon = CreateDrawingIcon(
        ("#10B981", "M3,4 H21 A1.5,1.5 0 0 1 22.5,5.5 V16.5 A1.5,1.5 0 0 1 21,18 H3 A1.5,1.5 0 0 1 1.5,16.5 V5.5 A1.5,1.5 0 0 1 3,4 Z", false),
        ("#A7F3D0", "M8,21 H16 M12,18 V21", true));

    private static readonly ImageSource CommandIcon = CreateDrawingIcon(
        ("#A855F7", "M3,5 H21 A2,2 0 0 1 23,7 V18 A2,2 0 0 1 21,20 H3 A2,2 0 0 1 1,18 V7 A2,2 0 0 1 3,5 Z", false),
        ("#E9D5FF", "M6,10 L10,13 L6,16 M12,16 H17", true));

    public static ImageSource GetAppGroupIcon() => AppGroupIcon;

    public static ImageSource GetQuickActionIcon(QuickActionType type) => type switch
    {
        QuickActionType.LockScreen => LockScreenIcon,
        QuickActionType.ToggleMute => ToggleMuteIcon,
        QuickActionType.ClipboardHistory => ClipboardIcon,
        QuickActionType.ToggleDesktop => DesktopIcon,
        QuickActionType.CustomCommand => CommandIcon,
        _ => CommandIcon
    };

    public static string GetDefaultActionName(QuickActionType type) => type switch
    {
        QuickActionType.LockScreen => "一键锁屏",
        QuickActionType.ToggleMute => "切换静音",
        QuickActionType.ClipboardHistory => "剪贴板历史",
        QuickActionType.ToggleDesktop => "显示/恢复桌面",
        QuickActionType.CustomCommand => "自定义命令",
        _ => "快捷动作"
    };

    public static void ExecuteQuickAction(QuickActionType type, string commandText, bool runSilent)
    {
        switch (type)
        {
            case QuickActionType.LockScreen:
                QuickActionHelper.LockScreen();
                break;
            case QuickActionType.ToggleMute:
                QuickActionHelper.ToggleMute();
                break;
            case QuickActionType.ClipboardHistory:
                QuickActionHelper.OpenClipboardHistory();
                break;
            case QuickActionType.ToggleDesktop:
                QuickActionHelper.ToggleDesktop();
                break;
            case QuickActionType.CustomCommand:
                QuickActionHelper.RunCustomCommand(commandText, runSilent);
                break;
        }
    }

    private static ImageSource CreateDrawingIcon(params (string ColorHex, string PathData, bool strokeOnly)[] layers)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));

        foreach (var (colorHex, pathData, strokeOnly) in layers)
        {
            var color = (Color)ColorConverter.ConvertFromString(colorHex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var geometry = Geometry.Parse(pathData);

            if (strokeOnly)
            {
                var pen = new Pen(brush, 2.0)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };
                pen.Freeze();
                group.Children.Add(new GeometryDrawing(null, pen, geometry));
            }
            else
            {
                group.Children.Add(new GeometryDrawing(brush, null, geometry));
            }
        }

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
