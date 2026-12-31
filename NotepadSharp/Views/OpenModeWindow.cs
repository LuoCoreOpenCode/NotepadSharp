using System.IO;
using System.Windows;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace NotepadSharp.Views;

/// <summary>大文件打开方式四选一的结果（对应 ND2 NddDocType 的四个打开分支）。</summary>
public enum BigFileOpenMode
{
    /// <summary>用户取消：不打开</summary>
    Cancel,
    /// <summary>普通文本模式：直接整篇读入，可能较慢</summary>
    Text,
    /// <summary>大文本只读模式（&lt; 8G）：只读打开，分块/手动翻页（本实现以只读整篇呈现）</summary>
    BigTextReadOnly,
    /// <summary>超大文本只读模式（&gt; 8G）</summary>
    SuperBigTextReadOnly,
    /// <summary>十六进制二进制模式：分页只读</summary>
    Hex,
}

/// <summary>
/// 大文件打开方式对话框（ND2 <c>BigFileMessage</c>，bigfilemessage.cpp:13-66）：
/// 打开超过阈值的文件时弹出，四选一：文本模式 / 大文本(&lt;8G 只读) / 超大文本(&gt;8G 只读) / 十六进制。
/// 8G 分界与 ND2 的 <c>BIG_TEXT_RO_TYPE</c> / <c>SUPER_BIG_TEXT_RO_TYPE</c> 文案一致；
/// 与文件大小不匹配的那一项置灰，减少误选。
/// </summary>
public sealed class OpenModeWindow : Window
{
    /// <summary>8GB 分界（ND2 文案里的「&lt; 8G / &gt; 8G bits」）</summary>
    private const long EightGb = 8L * 1024 * 1024 * 1024;

    /// <summary>用户选择的打开方式；默认取消</summary>
    private BigFileOpenMode _result = BigFileOpenMode.Cancel;

    /// <summary>
    /// 构造对话框：文件信息提示 + 四个单选项 + 确定/取消。
    /// </summary>
    /// <param name="filePath">文件路径（只用于显示文件名）</param>
    /// <param name="size">文件字节数（决定 8G 档位可用性与默认选项）</param>
    private OpenModeWindow(string filePath, long size)
    {
        Title = "大文件打开方式";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        var foreground = Application.Current.Resources["TextBrush"] as Brush;

        double mb = size / 1024.0 / 1024.0;
        var title = new TextBlock
        {
            Text = $"文件 \"{Path.GetFileName(filePath)}\" 体积较大（{mb:F1} MB），请选择打开方式：",
            TextWrapping = TextWrapping.Wrap,
            Foreground = foreground,
            Margin = new Thickness(0, 0, 0, 10),
        };

        var textMode = new RadioButton { Content = "文本模式（直接以文本打开，可能较慢，需要等待）", GroupName = "openmode", Margin = new Thickness(0, 0, 0, 6) };
        var bigText = new RadioButton { Content = "大文本 &lt; 8G（只读打开，分块加载，手动翻页）", GroupName = "openmode", Margin = new Thickness(0, 0, 0, 6) };
        var superBig = new RadioButton { Content = "超大文本 &gt; 8G（只读打开，分块加载，手动翻页）", GroupName = "openmode", Margin = new Thickness(0, 0, 0, 6) };
        var hexMode = new RadioButton { Content = "十六进制（二进制打开，分块加载，手动翻页）", GroupName = "openmode" };
        // 转义字符放进 Content 不会自动还原成「<」「>」，这里直接写中文半角符号
        bigText.Content = "大文本（< 8G）：只读打开，分块加载，手动翻页";
        superBig.Content = "超大文本（> 8G）：只读打开，分块加载，手动翻页";
        foreach (var radio in new[] { textMode, bigText, superBig, hexMode }) radio.Foreground = foreground;

        // 按 8G 分界决定哪一档可选；大文件默认落在对应的大文本档位
        bool isSuper = size > EightGb;
        bigText.IsEnabled = !isSuper;
        superBig.IsEnabled = isSuper;
        if (isSuper) superBig.IsChecked = true; else bigText.IsChecked = true;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        var ok = new Button { Content = "确定", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Width = 80, IsCancel = true };
        ok.Click += (_, _) =>
        {
            _result = textMode.IsChecked == true ? BigFileOpenMode.Text
                : bigText.IsChecked == true ? BigFileOpenMode.BigTextReadOnly
                : superBig.IsChecked == true ? BigFileOpenMode.SuperBigTextReadOnly
                : BigFileOpenMode.Hex;
            Close();
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(title);
        root.Children.Add(new TextBlock { Text = "打开方式（Open Mode）", Foreground = foreground, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });
        root.Children.Add(textMode);
        root.Children.Add(bigText);
        root.Children.Add(superBig);
        root.Children.Add(hexMode);
        root.Children.Add(buttons);
        Content = root;
    }

    /// <summary>
    /// 模态弹出四选一；直接关窗/取消返回 <see cref="BigFileOpenMode.Cancel"/>。
    /// </summary>
    /// <param name="owner">主窗口</param>
    /// <param name="filePath">文件路径</param>
    /// <param name="size">文件字节数</param>
    /// <returns>用户选的打开方式</returns>
    public static BigFileOpenMode Ask(Window owner, string filePath, long size)
    {
        var dlg = new OpenModeWindow(filePath, size);
        if (owner.IsVisible) dlg.Owner = owner;
        dlg.ShowDialog();
        return dlg._result;
    }
}
