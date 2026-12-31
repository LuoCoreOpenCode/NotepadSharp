using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NotepadSharp.Controls;
using ScintillaNET;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using GroupBox = System.Windows.Controls.GroupBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace NotepadSharp.Views;

/// <summary>
/// 视图内查找小窗：逐控件、逐分支移植自 ND2 的 <c>TextFind</c>
/// （textfind.h / textfind.cpp / textfind.ui）。
/// 它是一个独立的小窗口，只有三样东西：一行「查找文本」输入框 + 查找前一个 / 查找下一个 / 关闭三个按钮。
/// 点击按钮时把输入框文本 trim 后连同方向（0=前一个 1=下一个）抛给宿主，由宿主在目标视图里做搜索——
/// 对应 ND2 <c>TextFind::signFindFile(int prevOrNext, QString text)</c>（textfind.h:15）。
/// 注意：参考实现的 TextFind 构造里 <c>int dire</c> 只是收下、并未使用（textfind.cpp:3-6），这里同样保留该形参。
/// </summary>
public sealed class TextFindWindow : Window
{
    /// <summary>查找文本输入框（textfind.ui:37 textLineEdit）</summary>
    private readonly TextBox _textBox = new() { Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>「查找前一个」按钮（textfind.ui:47 pushPrevButton）</summary>
    private readonly Button _prevButton = new() { Content = "查找前一个", Padding = new Thickness(8, 3, 8, 3) };
    /// <summary>「查找下一个」按钮（textfind.ui:54 pushNextButton）</summary>
    private readonly Button _nextButton = new() { Content = "查找下一个", Padding = new Thickness(8, 3, 8, 3) };
    /// <summary>「关闭」按钮（textfind.ui:61 pushCloseButton）</summary>
    private readonly Button _closeButton = new() { Content = "关闭", Padding = new Thickness(8, 3, 8, 3) };

    /// <summary>
    /// 查找请求：参数为 (prevOrNext, text)。prevOrNext=0 表示「查找前一个」，1 表示「查找下一个」，
    /// 文本已按 ND2 的口径 trim 过（textfind.cpp:17/26 <c>text = text.trimmed()</c>）。
    /// </summary>
    public Action<int, string>? FindRequested { get; set; }

    /// <summary>
    /// 构造查找文本小窗。
    /// </summary>
    /// <param name="dire">方向（ND2 TextFind 构造的 dire 形参，参考实现未使用，仅保留签名）</param>
    public TextFindWindow(int dire = 0)
    {
        _ = dire;   // ND2 textfind.cpp:3-6 收下 dire 但不使用

        Title = "查找文本";
        Width = 400;
        Height = 161;
        MinWidth = 320;
        MinHeight = 140;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Application.Current.Resources["PanelBackground"] as Brush;

        var foreground = Application.Current.Resources["TextBrush"] as Brush;
        var secondary = Application.Current.Resources["TextSecondaryBrush"] as Brush;

        // 上部：Find Options 分组（textfind.ui:22 groupBox），里面一行「Find Text」+ 输入框
        var label = new TextBlock
        {
            Text = "查找文本",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Foreground = secondary,
        };
        _textBox.Foreground = foreground;
        var row = new DockPanel();
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(_textBox);
        var group = new GroupBox
        {
            Header = "查找选项",
            Content = new StackPanel { Margin = new Thickness(6) }.Also(p => p.Children.Add(row)),
            Margin = new Thickness(0, 0, 0, 6),
        };

        // 下部：三个按钮一行（textfind.ui:47-61）
        _prevButton.Click += (_, _) => SlotFindPrev();
        _nextButton.Click += (_, _) => SlotFindNext();
        _closeButton.Click += (_, _) => Hide();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _prevButton, _nextButton, _closeButton })
        {
            b.Margin = new Thickness(0, 0, 6, 0);
            buttons.Children.Add(b);
        }

        var root = new StackPanel { Margin = new Thickness(11) };
        root.Children.Add(group);
        root.Children.Add(buttons);
        Content = root;

        // 回车 = 查找下一个（与查找窗的 eventFilter 口径一致，方便键盘连续查找）
        _textBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { SlotFindNext(); e.Handled = true; }
        };
        // Esc 关闭（与主查找窗一致）
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
        };
    }

    /// <summary>ND2 TextFind::slot_findPrev（textfind.cpp:14-21）：trim 后发方向 0</summary>
    private void SlotFindPrev()
    {
        string text = _textBox.Text.Trim();
        FindRequested?.Invoke(0, text);
    }

    /// <summary>ND2 TextFind::slot_findNext（textfind.cpp:23-29）：trim 后发方向 1</summary>
    private void SlotFindNext()
    {
        string text = _textBox.Text.Trim();
        FindRequested?.Invoke(1, text);
    }

    /// <summary>把查找文本预填进输入框（宿主用当前选中词或上次的词调用）</summary>
    /// <param name="text">要预填的文本</param>
    public void SetFindText(string text)
    {
        _textBox.Text = text;
        _textBox.Focus();
        _textBox.SelectAll();
    }
}

/// <summary>
/// 小工具：把任意 <see cref="Scintilla"/> 视图的「视图内查找」逻辑集中在一处，
/// 逐行移植自 ND2 <c>QsciDisplayWindow::slot_FindTextWithPara</c>（qscidisplaywindow.cpp:471-520）。
/// 语义要点（与参考实现一致）：
/// 1) 游标 m_findCurPos 由宿主持有，打开查找窗时归 0（qscidisplaywindow.cpp:462）；
/// 2) 查找下一个：从 m_findCurPos 搜到文末，命中则 m_findCurPos = 命中尾、光标落到命中头并选中；
/// 3) 查找前一个：从 m_findCurPos 反向搜到文首，命中则 m_findCurPos = 命中头 - 1；
/// 4) 没找到时弹「Not Find」提示框（参考实现是 QMessageBox::information）。
/// </summary>
public static class TextViewSearch
{
    /// <summary>
    /// 在视图里找下一个（ND2 slot_FindTextWithPara 的 prevOrNext == 1 分支）。
    /// </summary>
    /// <param name="view">目标只读视图</param>
    /// <param name="curPos">查找游标（按引用传入，命中后被改写）</param>
    /// <param name="text">已 trim 的查找文本</param>
    /// <returns>是否命中</returns>
    public static bool FindNext(Scintilla view, ref int curPos, string text)
    {
        int length = view.TextLength;
        if (length <= 0 || text.Length == 0) return false;

        view.SearchFlags = SearchFlags.None;
        view.TargetStart = curPos;
        view.TargetEnd = length;
        int ret = view.SearchInTarget(text);
        if (ret < 0) return false;

        curPos = ret + text.Length;
        view.GotoPosition(ret);
        view.SetSelection(ret + text.Length, ret);
        return true;
    }

    /// <summary>
    /// 在视图里找上一个（ND2 slot_FindTextWithPara 的 prevOrNext == 0 分支）。
    /// 参考实现把 TargetStart 设在 m_findCurPos、TargetEnd 设 0，靠 Scintilla 的反向搜索取上一处。
    /// </summary>
    /// <param name="view">目标只读视图</param>
    /// <param name="curPos">查找游标（按引用传入，命中后被改写为命中头 - 1）</param>
    /// <param name="text">已 trim 的查找文本</param>
    /// <returns>是否命中</returns>
    public static bool FindPrev(Scintilla view, ref int curPos, string text)
    {
        int length = view.TextLength;
        if (length <= 0 || text.Length == 0) return false;

        view.SearchFlags = SearchFlags.None;
        view.TargetStart = curPos;
        view.TargetEnd = 0;
        int ret = view.SearchInTarget(text);
        if (ret < 0) return false;

        curPos = ret - 1;
        view.GotoPosition(ret);
        view.SetSelection(ret + text.Length, ret);
        return true;
    }
}

/// <summary>
/// 极简的链式扩展：让上面构造分组时能把子控件顺手加进去，少写两行局部变量。
/// </summary>
internal static class PanelChain
{
    /// <summary>执行一个动作并返回原对象（用于对象初始化器里挂子项）</summary>
    /// <typeparam name="T">链式对象类型</typeparam>
    /// <param name="self">原对象</param>
    /// <param name="action">要执行的动作</param>
    /// <returns>原对象本身</returns>
    public static T Also<T>(this T self, Action<T> action)
    {
        action(self);
        return self;
    }
}
