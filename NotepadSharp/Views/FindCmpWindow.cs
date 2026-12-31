using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NotepadSharp.Controls;
using ScintillaNET;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using GroupBox = System.Windows.Controls.GroupBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace NotepadSharp.Views;

/// <summary>
/// 对比窗内查找：逐控件、逐分支移植自 ND2 的 <c>FindCmpWin</c>
/// （findcmpwin.h / findcmpwin.cpp / findcmpwin.ui）。
/// 它只做「查找下一个」，界面是：查找目标 + 选项（反向 / 全词 / 大小写 / 循环）+ 模式（普通 / 正则）
/// + 查找下一个 / 关闭 + 方向（在左侧查找 / 在右侧查找）。
/// 参数判定（updateParameterFromUI，findcmpwin.cpp:74-145）与「首次查找」状态机
/// （m_isFindFirst）按参考实现逐行移植；真正的搜索交给 <see cref="EditorControl"/> 的
/// FindFirst/FindNext 状态机（参考实现走 QsciDisplayWindow 继承的 QsciScintilla）。
/// 注意：参考实现的 FindCmpWin 没有「扩展模式」单选（findcmpwin.ui:126-148 只有 Normal / Regular）。
/// </summary>
public sealed class FindCmpWindow : Window
{
    // ==================== 控件（findcmpwin.ui 逐个对应） ====================
    /// <summary>查找目标下拉框 findComboBox（可编辑）</summary>
    private readonly ComboBox _findCombo = new()
    {
        IsEditable = true,
        StaysOpenOnEdit = true,
        Height = 24,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    /// <summary>反向查找 findBackwardBox</summary>
    private readonly CheckBox _findBackwardBox = new() { Content = "反向查找" };
    /// <summary>全词匹配 findMatchWholeBox</summary>
    private readonly CheckBox _findMatchWholeBox = new() { Content = "全词匹配" };
    /// <summary>匹配大小写 findMatchCaseBox</summary>
    private readonly CheckBox _findMatchCaseBox = new() { Content = "匹配大小写" };
    /// <summary>循环查找 findWrapBox（默认勾选，findcmpwin.ui:115-118）</summary>
    private readonly CheckBox _findWrapBox = new() { Content = "循环查找", IsChecked = true };
    /// <summary>模式-普通 findModeNormalBt（默认勾选，findcmpwin.ui:145-148）</summary>
    private readonly RadioButton _findModeNormalBt = new() { Content = "普通", IsChecked = true };
    /// <summary>模式-正则 findModeRegularBt</summary>
    private readonly RadioButton _findModeRegularBt = new() { Content = "正则表达式" };
    /// <summary>方向-在左侧查找 leftSearch（默认勾选，findcmpwin.ui:186-191）</summary>
    private readonly RadioButton _leftSearch = new() { Content = "在左侧查找", IsChecked = true };
    /// <summary>方向-在右侧查找 rightSearch</summary>
    private readonly RadioButton _rightSearch = new() { Content = "在右侧查找" };
    /// <summary>窗口状态栏（findcmpwin.ui statusbar）</summary>
    private readonly TextBlock _status = new()
    {
        Foreground = Application.Current.Resources["TextSecondaryBrush"] as Brush,
        Margin = new Thickness(8, 2, 8, 2),
    };

    // ==================== 状态（findcmpwin.h:65-88 逐个对应） ====================
    /// <summary>是否「第一次查找」：参数变化后置真（m_isFindFirst）</summary>
    private bool _isFindFirst = true;
    /// <summary>反向查找态（m_BackwardDir）</summary>
    private bool _backwardDir;
    /// <summary>全词匹配态（m_matchWhole）</summary>
    private bool _matchWhole;
    /// <summary>匹配大小写态（m_matchCase）</summary>
    private bool _matchCase;
    /// <summary>循环查找态（m_matchWrap，默认 true）</summary>
    private bool _matchWrap = true;
    /// <summary>搜索模式：1=普通 2=正则（m_searchMode，默认 1）</summary>
    private int _searchMode = 1;
    /// <summary>当前查找表达式（m_expr）</summary>
    private string _expr = string.Empty;
    /// <summary>是否正则（m_re）</summary>
    private bool _re;
    /// <summary>区分大小写（m_cs）</summary>
    private bool _cs;
    /// <summary>全词（m_wo）</summary>
    private bool _wo;
    /// <summary>循环（m_wrap）</summary>
    private bool _wrap = true;
    /// <summary>方向（m_forward）</summary>
    private bool _forward = true;

    /// <summary>左侧视图（只读编辑器）</summary>
    private readonly EditorControl _left;
    /// <summary>右侧视图（只读编辑器）</summary>
    private readonly EditorControl _right;

    /// <summary>
    /// 方向变更通知（对应 ND2 <c>sgin_searchDirectionChange(RC_DIRECTION)</c>，findcmpwin.h:55）：
    /// 参数为 true 表示改查左侧，false 表示改查右侧。
    /// </summary>
    public Action<bool>? SearchDirectionChanged { get; set; }

    /// <summary>
    /// 构造对比窗内查找窗口。
    /// </summary>
    /// <param name="left">左侧编辑器（RC_LEFT）</param>
    /// <param name="right">右侧编辑器（RC_RIGHT）</param>
    /// <param name="initialLeft">初始是否查左侧（RC_LEFT 传 true）</param>
    public FindCmpWindow(EditorControl left, EditorControl right, bool initialLeft = true)
    {
        _left = left;
        _right = right;

        Title = "查找文本窗口";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Application.Current.Resources["PanelBackground"] as Brush;

        var foreground = Application.Current.Resources["TextBrush"] as Brush;
        var secondary = Application.Current.Resources["TextSecondaryBrush"] as Brush;

        // ===== 查找区（findcmpwin.ui tab_find）：一行查找目标 + 选项组 + 模式组 =====
        var label = new TextBlock
        {
            Text = "查找目标：",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Foreground = secondary,
        };
        _findCombo.Foreground = foreground;
        var findRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(label, Dock.Left);
        findRow.Children.Add(label);
        findRow.Children.Add(_findCombo);

        // Options 组（findcmpwin.ui:86-118）：四个复选框一行
        var options = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var box in new[] { _findBackwardBox, _findMatchWholeBox, _findMatchCaseBox, _findWrapBox })
        {
            box.Margin = new Thickness(0, 0, 12, 0);
            box.Foreground = foreground;
            options.Children.Add(box);
        }
        var optionsGroup = new GroupBox { Header = "选项", Content = options, Margin = new Thickness(0, 0, 0, 6) };

        // Search Mode 组（findcmpwin.ui:126-148）：普通 / 正则
        _findModeNormalBt.GroupName = "cmpMode";
        _findModeRegularBt.GroupName = "cmpMode";
        foreach (var r in new[] { _findModeNormalBt, _findModeRegularBt })
        {
            r.Margin = new Thickness(0, 0, 12, 0);
            r.Foreground = foreground;
        }
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
        modeRow.Children.Add(_findModeNormalBt);
        modeRow.Children.Add(_findModeRegularBt);
        var modeGroup = new GroupBox { Header = "查找模式", Content = modeRow, Margin = new Thickness(0, 0, 0, 6) };

        // ===== 按钮区：查找下一个 / 关闭 + 方向组（findcmpwin.ui:160-220） =====
        var nextButton = new Button { Content = "查找下一个", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6) };
        var closeButton = new Button { Content = "关闭", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6) };
        nextButton.Click += (_, _) => SlotFindNext();
        closeButton.Click += (_, _) => Hide();

        _leftSearch.GroupName = "cmpDir";
        _rightSearch.GroupName = "cmpDir";
        _leftSearch.Foreground = foreground;
        _rightSearch.Foreground = foreground;
        _leftSearch.Margin = new Thickness(0, 0, 0, 4);
        var dirStack = new StackPanel();
        dirStack.Children.Add(_leftSearch);
        dirStack.Children.Add(_rightSearch);
        var dirGroup = new GroupBox { Header = "方向", Content = dirStack, Margin = new Thickness(0, 0, 0, 6) };

        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal };
        buttonRow.Children.Add(nextButton);
        buttonRow.Children.Add(closeButton);

        var panel = new StackPanel { Margin = new Thickness(10) };
        panel.Children.Add(findRow);
        panel.Children.Add(optionsGroup);
        panel.Children.Add(modeGroup);
        panel.Children.Add(buttonRow);
        panel.Children.Add(dirGroup);

        var root = new DockPanel();
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(panel);
        Content = root;

        // ===== 事件连线（findcmpwin.cpp:21-27） =====
        _leftSearch.Checked += (_, _) => SlotIsSearchLeft(true);
        _leftSearch.Unchecked += (_, _) => { if (_rightSearch.IsChecked == true) SlotIsSearchLeft(false); };
        _findModeRegularBt.Checked += (_, _) => SlotFindModeRegularBtChange(true);
        _findModeRegularBt.Unchecked += (_, _) => SlotFindModeRegularBtChange(false);
        _findCombo.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { SlotFindNext(); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
        };

        // 初始方向（findcmpwin.cpp:19-28）
        if (initialLeft) _leftSearch.IsChecked = true;
        else _rightSearch.IsChecked = true;
    }

    /// <summary>切页签（ND2 FindCmpWin::setCurrentTab，findcmpwin.cpp:39-47；本窗只有一页，仅做聚焦）</summary>
    public void SetCurrentTab()
    {
        _findCombo.Focus();
    }

    /// <summary>设置工作编辑器（ND2 setWorkEdit，findcmpwin.cpp:49-54）：换编辑器就认定首次查找</summary>
    public void SetWorkEdit()
    {
        _isFindFirst = true;
    }

    /// <summary>预填查找文本（ND2 setFindText，findcmpwin.cpp:56-60）</summary>
    /// <param name="text">要预填的查找词</param>
    public void SetFindText(string text) => _findCombo.Text = text;

    /// <summary>方向单选切换（ND2 slot_isSearchLeft，findcmpwin.cpp:34-37）</summary>
    private void SlotIsSearchLeft(bool checkedLeft)
    {
        SearchDirectionChanged?.Invoke(checkedLeft);
        _isFindFirst = true;
    }

    /// <summary>正则单选切换（ND2 slot_findModeRegularBtChange，findcmpwin.cpp:229-244）</summary>
    private void SlotFindModeRegularBtChange(bool isChecked)
    {
        if (isChecked)
        {
            _findBackwardBox.IsEnabled = false;
            _findBackwardBox.IsChecked = false;
            _findMatchWholeBox.IsEnabled = false;
            _findMatchWholeBox.IsChecked = false;
        }
        else
        {
            _findBackwardBox.IsEnabled = true;
            _findMatchWholeBox.IsEnabled = true;
        }
        _isFindFirst = true;
    }

    /// <summary>
    /// 从界面读取参数到成员变量（ND2 updateParameterFromUI，findcmpwin.cpp:74-145）：
    /// 任一参数变化都把 m_isFindFirst 置真；末尾同步 m_re/m_cs/m_wo/m_wrap 与方向 m_forward。
    /// </summary>
    private void UpdateParameterFromUI()
    {
        int searchMode = 0;
        if (_findModeNormalBt.IsChecked == true) searchMode = 1;
        else if (_findModeRegularBt.IsChecked == true) searchMode = 2;

        if (_searchMode != searchMode) { _searchMode = searchMode; _isFindFirst = true; }
        if (_expr != _findCombo.Text) { _expr = _findCombo.Text; _isFindFirst = true; }
        if (_backwardDir != (_findBackwardBox.IsChecked == true)) { _backwardDir = _findBackwardBox.IsChecked == true; _isFindFirst = true; }
        if (_matchWhole != (_findMatchWholeBox.IsChecked == true)) { _matchWhole = _findMatchWholeBox.IsChecked == true; _isFindFirst = true; }
        if (_matchCase != (_findMatchCaseBox.IsChecked == true)) { _matchCase = _findMatchCaseBox.IsChecked == true; _isFindFirst = true; }
        if (_matchWrap != (_findWrapBox.IsChecked == true)) { _matchWrap = _findWrapBox.IsChecked == true; _isFindFirst = true; }

        _re = _searchMode == 2;
        if (_cs != _matchCase) _cs = _matchCase;
        if (_wo != _matchWhole) _wo = _matchWhole;
        if (_wrap != _matchWrap) _wrap = _matchWrap;

        _forward = !_backwardDir;
    }

    /// <summary>记一条查找历史（ND2 addFindHistory，findcmpwin.cpp:147-156：未出现过就插到最前）</summary>
    private void AddFindHistory(string text)
    {
        if (text.Length == 0) return;
        var s = Services.SettingsService.Current;
        if (s.FindHistory.Contains(text)) return;
        s.FindHistory.Insert(0, text);
        while (s.FindHistory.Count > 15) s.FindHistory.RemoveAt(s.FindHistory.Count - 1);
        Services.SettingsService.Save();
    }

    /// <summary>
    /// 查找下一个（ND2 slot_findNext，findcmpwin.cpp:164-207）：
    /// 空查找词报状态 → 读参数 → 首次查找调 findFirst 并记历史 → 否则调 findNext。
    /// </summary>
    private void SlotFindNext()
    {
        if (_findCombo.Text.Length == 0)
        {
            Status("查找字段为空");
            return;
        }

        UpdateParameterFromUI();

        var editor = _leftSearch.IsChecked == true ? _left : _right;
        if (editor == null) return;

        if (_isFindFirst)
        {
            string whatFind = _findCombo.Text;
            if (!editor.FindFirst(whatFind, _re, _cs, _wo, _wrap, _forward))
            {
                Status($"找不到字段 '{_expr}'");
            }
            _isFindFirst = false;
            AddFindHistory(whatFind);
        }
        else
        {
            if (!editor.FindNext())
            {
                Status($"没有更多的字段 '{_expr}'");
            }
        }
    }

    /// <summary>状态栏提示（ND2 ui.statusbar->showMessage）</summary>
    /// <param name="message">提示文本</param>
    private void Status(string message) => _status.Text = message;
}
