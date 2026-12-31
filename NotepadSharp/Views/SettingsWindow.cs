using System.Windows;
using System.Windows.Controls;
using NotepadSharp.Services;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace NotepadSharp.Views;

/// <summary>
/// 设置窗口（ND2 <c>OptionsView</c>：左侧类别列表 + 右侧内容页）。
/// 三页：
/// ①「文本和字体」——正文字体族/字号、Tab 宽度与空格替换、大文件阈值、外部变更监控、光标行高亮、自动探测行尾；
/// ②「文件类型」——已知二进制后缀（只读展示）+ 自定义追加的后缀（按这些后缀打开时直进十六进制视图）；
/// ③「通用」——工具栏图标尺寸（24/36/48 档）、显示工具栏、缩进参考线、自动换行、显示网站。
/// 点「确定」才写回 <see cref="SettingsService.Current"/> 并落盘，取消不改任何设置。
/// </summary>
public sealed class SettingsWindow : Window
{
    /// <summary>当前设置（构造时快照一份，确定时才回写，取消自然丢弃）</summary>
    private readonly AppSettings _s;

    // 文本和字体页控件
    /// <summary>正文字体族下拉（可编辑）</summary>
    private readonly ComboBox _fontFamily = new() { IsEditable = true, Width = 220 };
    /// <summary>正文字号（磅）</summary>
    private readonly ComboBox _fontSize = new() { IsEditable = true, Width = 100 };
    /// <summary>Tab 宽度输入框（0-16）</summary>
    private readonly TextBox _tabWidth = new() { Width = 80 };
    /// <summary>用空格替换 Tab</summary>
    private readonly CheckBox _replaceTab = new() { Content = "使用空格替换 Tab" };
    /// <summary>大文件阈值（MB）</summary>
    private readonly TextBox _bigFileMb = new() { Width = 80 };
    /// <summary>外部变更监控</summary>
    private readonly CheckBox _watchExternal = new() { Content = "监视外部修改并提示重新载入" };
    /// <summary>光标所在行高亮</summary>
    private readonly CheckBox _caretLine = new() { Content = "高亮当前光标所在行" };
    /// <summary>自动探测行尾</summary>
    private readonly CheckBox _autoEol = new() { Content = "自动探测行尾（CRLF/LF/CR）" };

    // 文件类型页控件
    /// <summary>内置二进制后缀列表（只读展示）</summary>
    private readonly ListBox _builtinExts = new() { Height = 180, Width = 180 };
    /// <summary>自定义二进制后缀（逗号/空格分隔）</summary>
    private readonly TextBox _customExts = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    // 通用页控件
    /// <summary>工具栏图标尺寸档位下拉（0=24、1=36、2=48）</summary>
    private readonly ComboBox _iconSize = new() { Width = 160, ItemsSource = new[] { "小（24）", "中（36）", "大（48）" } };
    /// <summary>显示工具栏</summary>
    private readonly CheckBox _showToolBar = new() { Content = "显示工具栏" };
    /// <summary>缩进参考线</summary>
    private readonly CheckBox _showIndentGuide = new() { Content = "显示缩进参考线" };
    /// <summary>自动换行</summary>
    private readonly CheckBox _wordWrap = new() { Content = "自动换行" };
    /// <summary>显示网站（不推荐开启）</summary>
    private readonly CheckBox _showWebAddr = new() { Content = "显示网站（不推荐开启）" };

    /// <summary>本次点「确定」后置 true</summary>
    public bool Accepted { get; private set; }

    /// <summary>
    /// 构造设置窗口并从 <see cref="SettingsService.Current"/> 回填各控件。
    /// </summary>
    public SettingsWindow()
    {
        _s = SettingsService.Current;
        Title = "选项";
        Width = 640;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        var foreground = Application.Current.Resources["TextBrush"] as Brush;

        // 左侧类别列表 + 右侧内容区（对应 ND2 的 optionListWidget + stackedWidget）
        var categoryList = new ListBox { Width = 150, Margin = new Thickness(0, 0, 10, 0) };
        categoryList.Items.Add("文本和字体");
        categoryList.Items.Add("文件类型");
        categoryList.Items.Add("通用");
        categoryList.Foreground = foreground;
        categoryList.Background = Application.Current.Resources["PanelBackground"] as Brush;

        var pages = new List<UIElement>
        {
            BuildTextPage(foreground),
            BuildFileTypePage(foreground),
            BuildGeneralPage(foreground),
        };
        var pageHost = new Border
        {
            BorderBrush = Application.Current.Resources["BorderBrush"] as Brush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = pages[0],
        };
        categoryList.SelectionChanged += (_, _) =>
        {
            int idx = categoryList.SelectedIndex;
            if (idx >= 0 && idx < pages.Count) pageHost.Child = pages[idx];
        };
        categoryList.SelectedIndex = 0;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "确定", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Width = 80, IsCancel = true };
        ok.Click += (_, _) => OnOk();
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var body = new DockPanel();
        DockPanel.SetDock(categoryList, Dock.Left);
        body.Children.Add(categoryList);
        body.Children.Add(pageHost);
        root.Children.Add(body);
        Content = root;

        LoadValues();
    }

    /// <summary>搭「文本和字体」页。</summary>
    private StackPanel BuildTextPage(Brush foreground)
    {
        var p = new StackPanel();
        void Row(string label, UIElement control)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = label, Width = 140, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(control);
            p.Children.Add(row);
        }

        _fontFamily.Foreground = foreground;
        Row("正文字体：", _fontFamily);
        _fontSize.Foreground = foreground;
        Row("正文字号（磅）：", _fontSize);
        _tabWidth.Foreground = foreground;
        Row("Tab 宽度（0-16）：", _tabWidth);

        foreach (var cb in new[] { _replaceTab, _watchExternal, _caretLine, _autoEol })
        {
            cb.Foreground = foreground;
            cb.Margin = new Thickness(0, 0, 0, 4);
            p.Children.Add(cb);
        }
        _bigFileMb.Foreground = foreground;
        Row("大文件提示阈值（MB）：", _bigFileMb);
        return p;
    }

    /// <summary>搭「文件类型」页。</summary>
    private StackPanel BuildFileTypePage(Brush foreground)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock
        {
            Text = "按下列后缀打开的文件直接进入十六进制视图（不弹「文本还是二进制」询问）：",
            Foreground = foreground,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });

        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var builtinBox = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        builtinBox.Children.Add(new TextBlock { Text = "内置后缀（只读）", Foreground = foreground, Margin = new Thickness(0, 0, 0, 4) });
        _builtinExts.Foreground = foreground;
        builtinBox.Children.Add(_builtinExts);
        top.Children.Add(builtinBox);

        var customBox = new StackPanel { Width = 240 };
        customBox.Children.Add(new TextBlock { Text = "自定义后缀（逗号/空格分隔）", Foreground = foreground, Margin = new Thickness(0, 0, 0, 4) });
        _customExts.Foreground = foreground;
        customBox.Children.Add(_customExts);
        top.Children.Add(customBox);
        p.Children.Add(top);
        return p;
    }

    /// <summary>搭「通用」页。</summary>
    private StackPanel BuildGeneralPage(Brush foreground)
    {
        var p = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(new TextBlock { Text = "工具栏图标尺寸：", Width = 140, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center });
        _iconSize.Foreground = foreground;
        row.Children.Add(_iconSize);
        p.Children.Add(row);

        foreach (var cb in new[] { _showToolBar, _showIndentGuide, _wordWrap, _showWebAddr })
        {
            cb.Foreground = foreground;
            cb.Margin = new Thickness(0, 0, 0, 4);
            p.Children.Add(cb);
        }
        return p;
    }

    /// <summary>把当前设置回填到控件。</summary>
    private void LoadValues()
    {
        _fontFamily.ItemsSource = new[] { "Consolas", "Cascadia Mono", "Cascadia Code", "Courier New", "Lucida Console", "DejaVu Sans Mono", "SimSun" };
        _fontFamily.Text = _s.FontFamily;
        _fontSize.ItemsSource = new[] { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24" };
        _fontSize.Text = _s.FontSize.ToString("0.#");
        _tabWidth.Text = _s.TabWidth.ToString();
        _replaceTab.IsChecked = _s.ReplaceTabWithSpace;
        _watchExternal.IsChecked = _s.WatchExternalChanges;
        _caretLine.IsChecked = _s.CaretLineHighlight;
        _autoEol.IsChecked = _s.AutoEolDetect;
        _bigFileMb.Text = _s.BigFileThresholdMb.ToString();

        foreach (var ext in BinaryFileTypes.BuiltinExtensions) _builtinExts.Items.Add("." + ext);
        _customExts.Text = string.Join(", ", BinaryFileTypes.GetCustomExtensions());

        _iconSize.SelectedIndex = Math.Clamp(_s.ToolbarIconSize, 0, 2);
        _showToolBar.IsChecked = _s.ShowToolBar;
        _showIndentGuide.IsChecked = _s.ShowIndentGuide;
        _wordWrap.IsChecked = _s.WordWrap;
        _showWebAddr.IsChecked = _s.ShowWebAddr;
    }

    /// <summary>
    /// 「确定」：校验并写回设置对象、刷新自定义二进制后缀、落盘，然后关窗。
    /// 窗口的其它页/主窗口负责把新设置应用到已开的编辑器和工具栏。
    /// </summary>
    private void OnOk()
    {
        if (!int.TryParse(_tabWidth.Text.Trim(), out int tw) || tw < 0 || tw > 16)
        {
            MessageBox.Show(this, "Tab 宽度必须是 0 到 16 之间的整数。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(_bigFileMb.Text.Trim(), out int mb) || mb < 1 || mb > 600)
        {
            MessageBox.Show(this, "大文件阈值必须是 1 到 600 之间的整数（MB）。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!double.TryParse(_fontSize.Text.Trim(), out double fs) || fs < 6 || fs > 48)
        {
            MessageBox.Show(this, "字号必须是 6 到 48 之间的数字。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _s.FontFamily = string.IsNullOrWhiteSpace(_fontFamily.Text) ? "Consolas" : _fontFamily.Text.Trim();
        _s.FontSize = fs;
        _s.TabWidth = tw;
        _s.ReplaceTabWithSpace = _replaceTab.IsChecked == true;
        _s.WatchExternalChanges = _watchExternal.IsChecked == true;
        _s.CaretLineHighlight = _caretLine.IsChecked == true;
        _s.AutoEolDetect = _autoEol.IsChecked == true;
        _s.BigFileThresholdMb = mb;
        _s.ToolbarIconSize = Math.Clamp(_iconSize.SelectedIndex, 0, 2);
        _s.ShowToolBar = _showToolBar.IsChecked == true;
        _s.ShowIndentGuide = _showIndentGuide.IsChecked == true;
        _s.WordWrap = _wordWrap.IsChecked == true;
        _s.ShowWebAddr = _showWebAddr.IsChecked == true;

        var custom = _customExts.Text.Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        BinaryFileTypes.SetCustomExtensions(custom);
        _s.CustomHexExtensions = custom.ToList();

        SettingsService.Save();
        Accepted = true;
        Close();
    }
}
