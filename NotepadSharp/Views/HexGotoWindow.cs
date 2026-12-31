using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using MessageBox = System.Windows.MessageBox;

namespace NotepadSharp.Views;

/// <summary>
/// 十六进制地址跳转对话框（ND2 <c>HexFileGoto</c>，hexfilegoto.cpp:16-75）：
/// 十进制 / 十六进制两个输入框，任一变化都实时在下方显示「Dec : N / Hex : 0x...」，
/// 点确定时以被勾选那一侧的输入为准换算成字节偏移，非数字或越界给出提示并留在对话框。
/// </summary>
public sealed class HexGotoWindow : Window
{
    /// <summary>十进制地址输入框</summary>
    private readonly TextBox _decBox = new() { Width = 180 };
    /// <summary>十六进制地址输入框</summary>
    private readonly TextBox _hexBox = new() { Width = 180 };
    /// <summary>「以十六进制为准」单选钮</summary>
    private readonly RadioButton _hexRadio = new() { Content = "十六进制地址", IsChecked = true };
    /// <summary>「以十进制为准」单选钮</summary>
    private readonly RadioButton _decRadio = new() { Content = "十进制地址" };
    /// <summary>下方实时预览「Dec : / Hex :」的文本</summary>
    private readonly TextBlock _preview = new() { Margin = new Thickness(0, 8, 0, 0) };
    /// <summary>文件总长度（校验跳转范围用）</summary>
    private readonly long _fileSize;
    /// <summary>用户确认后的目标地址；取消为 null</summary>
    private long? _result;

    /// <summary>
    /// 构建对话框。不读磁盘，只按传入文件长度做范围校验。
    /// </summary>
    /// <param name="fileSize">文件总字节数</param>
    /// <param name="currentOffset">当前页首偏移，预填到两个输入框</param>
    private HexGotoWindow(long fileSize, long currentOffset)
    {
        _fileSize = fileSize;
        Title = "跳转到十六进制地址";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        var foreground = Application.Current.Resources["TextBrush"] as Brush;

        _decBox.Text = currentOffset.ToString(CultureInfo.InvariantCulture);
        _hexBox.Text = currentOffset.ToString("X", CultureInfo.InvariantCulture);

        var decRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        _decRadio.Foreground = foreground;
        _decRadio.Margin = new Thickness(0, 0, 8, 0);
        decRow.Children.Add(_decRadio);
        decRow.Children.Add(new TextBlock { Text = "Dec：", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center });
        _decBox.Foreground = foreground;
        decRow.Children.Add(_decBox);

        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        _hexRadio.Foreground = foreground;
        _hexRadio.Margin = new Thickness(0, 0, 8, 0);
        hexRow.Children.Add(_hexRadio);
        hexRow.Children.Add(new TextBlock { Text = "Hex：0x", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center });
        _hexBox.Foreground = foreground;
        hexRow.Children.Add(_hexBox);

        _preview.Foreground = foreground;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var ok = new Button { Content = "确定", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Width = 80, IsCancel = true };
        ok.Click += (_, _) => OnOk();
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new TextBlock
        {
            Text = $"文件共 {fileSize} 字节（0x{fileSize:X}），输入 0 ~ {Math.Max(0, fileSize - 1)} 之间的地址。",
            Foreground = foreground,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });
        root.Children.Add(decRow);
        root.Children.Add(hexRow);
        root.Children.Add(_preview);
        root.Children.Add(buttons);
        Content = root;

        // ND2：两个输入框的 textChanged 各自刷新预览；这里额外支持「勾选哪侧就以哪侧为准」
        _decBox.TextChanged += (_, _) => { UpdatePreview(_decBox.Text, 10); _hexRadio.IsChecked = false; _decRadio.IsChecked = true; };
        _hexBox.TextChanged += (_, _) => { UpdatePreview(_hexBox.Text, 16); _decRadio.IsChecked = false; _hexRadio.IsChecked = true; };
        UpdatePreview(_hexBox.Text, 16);
    }

    /// <summary>
    /// 按当前输入的进制刷新预览；解析失败显示 ND2 原文的「Dec : error / Hex : error」。
    /// </summary>
    /// <param name="text">输入框文本</param>
    /// <param name="radix">进制（10 或 16）</param>
    private void UpdatePreview(string text, int radix)
    {
        if (TryParseAddr(text, radix, out long value))
            _preview.Text = $"Dec : {value}\nHex : 0x{value:X}";
        else
            _preview.Text = "Dec : error \nHex : error";
    }

    /// <summary>
    /// 解析地址文本：十六进制允许带 0x 前缀；空串/非法字符/溢出返回 false。
    /// </summary>
    /// <param name="text">输入文本</param>
    /// <param name="radix">10 或 16</param>
    /// <param name="value">解析出的无符号数值</param>
    private static bool TryParseAddr(string text, int radix, out long value)
    {
        text = text.Trim();
        if (radix == 16 && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(2);
        if (text.Length == 0) { value = 0; return false; }
        return long.TryParse(text, radix == 16 ? NumberStyles.HexNumber : NumberStyles.None,
            CultureInfo.InvariantCulture, out value);
    }

    /// <summary>确定：取被选中的一侧换算地址；越界或非法弹提示不关窗</summary>
    private void OnOk()
    {
        bool hexMode = _hexRadio.IsChecked == true;
        if (!TryParseAddr(hexMode ? _hexBox.Text : _decBox.Text, hexMode ? 16 : 10, out long addr))
        {
            MessageBox.Show(this, "地址格式不正确，请输入数字。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (addr < 0 || addr >= _fileSize)
        {
            MessageBox.Show(this, $"地址超出范围（文件共 {_fileSize} 字节）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _result = addr;
        Close();
    }

    /// <summary>
    /// 模态弹出地址跳转框，返回用户确认的偏移；取消（或直接关窗）返回 null。
    /// </summary>
    /// <param name="owner">主窗口，用作居中基准</param>
    /// <param name="fileSize">文件总字节数</param>
    /// <param name="currentOffset">当前页偏移</param>
    /// <returns>目标字节偏移；取消为 null</returns>
    public static long? Ask(Window owner, long fileSize, long currentOffset)
    {
        var dlg = new HexGotoWindow(fileSize, currentOffset) { Owner = owner };
        dlg.ShowDialog();
        return dlg._result;
    }
}
