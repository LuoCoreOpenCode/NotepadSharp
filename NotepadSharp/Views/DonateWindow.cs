using System.Windows;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Application = System.Windows.Application;

namespace NotepadSharp.Views;

/// <summary>
/// 捐赠窗口（ND2 <c>Donate</c>，donate.cpp / donate.ui）：
/// 左侧捐赠说明文案、右侧收款码图片（donate.ui 用的就是仓库里的 6688.png）。
/// 窗口形态照 ND2 slot_donate（ccnotepad.cpp:8569-8578）：非模态独立窗口（Qt::Window）、
/// WA_DeleteOnClose、每次点菜单新建、Esc 关闭（registerEscKeyShort）。
/// </summary>
public sealed class DonateWindow : Window
{
    /// <summary>
    /// 构造捐赠窗口（donate.ui:38-120 的布局：说明文案 + 收款码图）。
    /// </summary>
    public DonateWindow()
    {
        Title = "捐赠";
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        Foreground = Application.Current.Resources["TextBrush"] as Brush;

        // 说明文案（donate.ui:112 msg 标签的中文口径）
        var msg = new TextBlock
        {
            Text = "微信捐赠软件开发\n\n您的每一份支持都是软件持续改进的动力\n（本工具为开源复刻版，捐赠页保留了原作的信息）",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 220,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
            Foreground = Application.Current.Resources["TextSecondaryBrush"] as Brush,
        };

        // 收款码图片（donate.ui:89-96 pixmap :/Resources/img/6688.png；打包进资源后按 pack URI 读）
        var qr = new Image
        {
            Width = 260,
            Stretch = System.Windows.Media.Stretch.Uniform,
            Margin = new Thickness(8),
        };
        try
        {
            qr.Source = new System.Windows.Media.Imaging.BitmapImage(
                new Uri("pack://application:,,,/Resources/Icons/6688.png"));
        }
        catch
        {
            // 资源缺失时只显示文案
        }

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Orientation = Orientation.Horizontal,
            Children = { msg, qr },
        };

        // Esc 关闭（ND2 对工具窗统一 registerEscKeyShort）
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; }
        };
    }
}
