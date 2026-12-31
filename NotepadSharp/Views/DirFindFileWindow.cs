using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using GroupBox = System.Windows.Controls.GroupBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace NotepadSharp.Views;

/// <summary>
/// 目录对比「按文件名查找」小窗：逐控件、逐分支移植自 ND2 的 <c>DirFindFile</c>
/// （dirfindfile.h / dirfindfile.cpp / dirfindfile.ui）。
/// 界面：文件名输入框 + 「在左侧查找 / 在右侧查找」单选 + 「区分大小写」复选框 + 查找前一个 / 查找下一个 / 关闭。
/// 点击按钮时把输入框文本 trim 后连同 (方向, 上一个/下一个, 是否区分大小写) 抛给宿主，
/// 对应 ND2 <c>DirFindFile::signFindFile(int dire, int prevOrNext, QString fileName, bool caseSenstive)</c>
/// （dirfindfile.h:15，注意参考实现里 caseSenstive 就是拼错的，这里语义照抄）。
/// 注意：参考实现的 DirFindFile 构造里 <c>int dire</c> 用于按 0/1 预选左/右单选（dirfindfile.cpp:7-14）。
/// </summary>
public sealed class DirFindFileWindow : Window
{
    /// <summary>文件名输入框（dirfindfile.ui:49 fileNameLineEdit）</summary>
    private readonly TextBox _fileNameBox = new() { Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>在左侧查找（dirfindfile.ui:56 findLeftRadioButton，默认勾选）</summary>
    private readonly RadioButton _leftRadio = new() { Content = "在左侧查找", IsChecked = true };
    /// <summary>在右侧查找（dirfindfile.ui:66 findRightRadioButton）</summary>
    private readonly RadioButton _rightRadio = new() { Content = "在右侧查找" };
    /// <summary>区分大小写（dirfindfile.ui:73 caseSensitiveCheckBox，默认勾选）</summary>
    private readonly CheckBox _caseSensitive = new() { Content = "区分大小写", IsChecked = true };

    /// <summary>
    /// 查找请求：(dire, prevOrNext, fileName, caseSensitive)。
    /// dire：0=左侧 1=右侧（dirfindfile.cpp:26）；prevOrNext：0=前一个 1=下一个（dirfindfile.cpp:20/31）。
    /// </summary>
    public Action<int, int, string, bool>? FindRequested { get; set; }

    /// <summary>
    /// 构造按文件名查找窗。
    /// </summary>
    /// <param name="dire">初始方向：0=左侧（默认勾左），1=右侧（dirfindfile.cpp:7-14）</param>
    public DirFindFileWindow(int dire = 0)
    {
        Title = "按文件名查找";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Application.Current.Resources["PanelBackground"] as Brush;

        var foreground = Application.Current.Resources["TextBrush"] as Brush;
        var secondary = Application.Current.Resources["TextSecondaryBrush"] as Brush;

        // 方向预选（dirfindfile.cpp:7-14）
        if (dire == 0) _leftRadio.IsChecked = true;
        else if (dire == 1) _rightRadio.IsChecked = true;

        // Find Options 分组：文件名一行 + 方向/大小写一行
        var label = new TextBlock
        {
            Text = "文件名：",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Foreground = secondary,
        };
        _fileNameBox.Foreground = foreground;
        var nameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(label, Dock.Left);
        nameRow.Children.Add(label);
        nameRow.Children.Add(_fileNameBox);

        _leftRadio.GroupName = "dirFindSide";
        _rightRadio.GroupName = "dirFindSide";
        _leftRadio.Foreground = foreground;
        _rightRadio.Foreground = foreground;
        _caseSensitive.Foreground = foreground;
        _leftRadio.Margin = new Thickness(0, 0, 12, 0);
        _rightRadio.Margin = new Thickness(0, 0, 12, 0);

        var optionRow = new StackPanel { Orientation = Orientation.Horizontal };
        optionRow.Children.Add(_leftRadio);
        optionRow.Children.Add(_rightRadio);
        optionRow.Children.Add(_caseSensitive);

        var optionsContent = new StackPanel { Margin = new Thickness(6) };
        optionsContent.Children.Add(nameRow);
        optionsContent.Children.Add(optionRow);
        var optionsGroup = new GroupBox { Header = "查找选项", Content = optionsContent, Margin = new Thickness(0, 0, 0, 6) };

        // 三个按钮一行（dirfindfile.ui:90-106）
        var prevButton = new Button { Content = "查找前一个", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        var nextButton = new Button { Content = "查找下一个", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        var closeButton = new Button { Content = "关闭", Padding = new Thickness(10, 3, 10, 3) };
        prevButton.Click += (_, _) => SlotFindPrev();
        nextButton.Click += (_, _) => SlotFindNext();
        closeButton.Click += (_, _) => Hide();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(prevButton);
        buttons.Children.Add(nextButton);
        buttons.Children.Add(closeButton);

        var panel = new StackPanel { Margin = new Thickness(11) };
        panel.Children.Add(optionsGroup);
        panel.Children.Add(buttons);
        Content = panel;

        _fileNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { SlotFindNext(); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
        };
    }

    /// <summary>ND2 DirFindFile::slot_findPrev（dirfindfile.cpp:22-32）：trim 后发方向 0</summary>
    private void SlotFindPrev()
    {
        string name = _fileNameBox.Text.Trim();
        int dire = _leftRadio.IsChecked == true ? 0 : 1;
        bool sens = _caseSensitive.IsChecked == true;
        FindRequested?.Invoke(dire, 0, name, sens);
    }

    /// <summary>ND2 DirFindFile::slot_findNext（dirfindfile.cpp:34-44）：trim 后发方向 1</summary>
    private void SlotFindNext()
    {
        string name = _fileNameBox.Text.Trim();
        int dire = _leftRadio.IsChecked == true ? 0 : 1;
        bool sens = _caseSensitive.IsChecked == true;
        FindRequested?.Invoke(dire, 1, name, sens);
    }

    /// <summary>预填文件名并聚焦（宿主呼出时把上次查的词或选中项文件名填进来）</summary>
    /// <param name="name">要预填的文件名</param>
    public void SetFindText(string name)
    {
        _fileNameBox.Text = name;
        _fileNameBox.Focus();
        _fileNameBox.SelectAll();
    }
}
