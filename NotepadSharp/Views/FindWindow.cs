using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NotepadSharp.Controls;
using NotepadSharp.Models;
using NotepadSharp.Services;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using GroupBox = System.Windows.Controls.GroupBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TabControl = System.Windows.Controls.TabControl;
using TabItem = System.Windows.Controls.TabItem;
using TextBox = System.Windows.Controls.TextBox;

namespace NotepadSharp.Views;

/// <summary>
/// 查找窗口宿主接口：FindWindow 不直接持有主窗口/文档表，所有跨模块动作都走这里
/// （对应 ND2 FindWin 对 CCNotePad / editTabWidget 的依赖）。
/// </summary>
public interface IFindWindowHost
{
    /// <summary>当前活动编辑器（ND2 m_editTabWidget->currentWidget()）</summary>
    EditorControl? CurrentFindEditor { get; }
    /// <summary>全部打开文档（按标签顺序，ND2 遍历 editTabWidget）</summary>
    IReadOnlyList<(Document Doc, EditorControl Editor)> FindDocuments { get; }
    /// <summary>当前文档在 <see cref="FindDocuments"/> 里的下标（没有则 -1）</summary>
    int CurrentFindDocumentIndex { get; }
    /// <summary>当前文档的磁盘路径（ND2 编辑器的 filePath property）</summary>
    string CurrentFindDocumentPath { get; }
    /// <summary>当前标记色槽 1..5（ND2 CCNotePad::s_curMarkColorId，indicator = 20 + slot）</summary>
    int CurrentMarkSlot { get; }
    /// <summary>显示查找结果停靠窗（ND2 sign_findAllInOpenDoc → slot_showfindAllInOpenDocResult）</summary>
    void ShowFindResult(IReadOnlyList<FindRecords> records, int hits, string whatFind);
    /// <summary>清空查找结果（ND2 sign_clearResult → slot_clearFindResult）</summary>
    void ClearFindResult();
    /// <summary>按词面清掉某词的标记（ND2 clearHighlightWord）</summary>
    void ClearHighlightWord(string word);
    /// <summary>清除全部标记色（ND2 slot_clearMark）</summary>
    void ClearAllMarks();
    /// <summary>目录替换写盘并刷新同名标签页（ND2 sign_replaceSaveFile → slot_saveFile）</summary>
    void SaveReplacedFile(string filePath, string content, int codePage, bool bom);
    /// <summary>取上次打开的目录（ND2 s_lastOpenDirPath）</summary>
    string GetLastOpenDir();
    /// <summary>记住上次打开的目录</summary>
    void SetLastOpenDir(string dir);
    /// <summary>创建一个离屏查找用编辑器（ND2 ScintillaEditView::createEditForSearch）</summary>
    EditorControl CreateSearchEditor();
    /// <summary>释放离屏查找用编辑器</summary>
    void ReleaseSearchEditor(EditorControl editor);
}

/// <summary>
/// 查找窗口：逐控件、逐分支移植自 ND2 的 <c>FindWin</c>（findwin.ui / findwin.h / findwin.cpp）。
/// 非模态单例，四个页签：查找 / 替换 / 在目录查找 / 标记；窗口自带状态栏显示结果消息，
/// 失去焦点时半透明（0.6），Esc 关闭（对应 ccnotepad.cpp:7061-7064 的 QShortcut）。
/// 查找引擎是 <see cref="EditorControl"/> 里移植的 QsciScintilla FindState 状态机
/// （findFirst/findNext/replace），参数判定、历史记录、零长匹配处理、计数/替换/标记/目录遍历
/// 全部按 findwin.cpp 的行号顺序逐段抄写，注释里保留原行号。
/// </summary>
public sealed class FindWindow : Window
{
    // ==================== 常量 ====================
    /// <summary>查找历史单条最大长度（findwin.cpp:26 MAX_RECORD_KEY_LENGTH = 120）</summary>
    private const int MaxRecordKeyLength = 120;
    /// <summary>历史最多保留条数（findwin.cpp:714/763：size &gt;= 15 时 takeLast）</summary>
    /// <summary>历史上限：ND2 旧版固定 15（findwin.cpp:714）；新版「设置」页可配 5-100，出厂仍 15</summary>
    private int MaxHistoryCount => Math.Clamp(SettingsService.Current.FindMaxHistory, 5, 100);

    // ==================== 宿主与状态 ====================
    /// <summary>宿主（主窗口实现的回调集合）</summary>
    private readonly IFindWindowHost _host;

    // findwin.h:188-234 成员变量逐个对应
    /// <summary>是否「第一次查找」：参数/文档/操作变化后置真（m_isFindFirst）</summary>
    private bool _isFindFirst = true;
    /// <summary>反向查找复选框态（m_BackwardDir）</summary>
    private bool _backwardDir;
    /// <summary>全词匹配态（m_matchWhole）</summary>
    private bool _matchWhole;
    /// <summary>区分大小写态（m_matchCase）</summary>
    private bool _matchCase;
    /// <summary>循环查找态（m_matchWrap，默认 true）</summary>
    private bool _matchWrap = true;
    /// <summary>搜索模式：1=普通/扩展，2=正则（m_searchMode）</summary>
    private int _searchMode = 1;
    /// <summary>当前查找表达式（m_expr）</summary>
    private string _expr = string.Empty;
    /// <summary>是否正则（m_re）</summary>
    private bool _re;
    /// <summary>是否区分大小写（m_cs）</summary>
    private bool _cs;
    /// <summary>是否全词（m_wo）</summary>
    private bool _wo;
    /// <summary>是否循环（m_wrap）</summary>
    private bool _wrap = true;
    /// <summary>方向（m_forward，true=向前）</summary>
    private bool _forward = true;
    /// <summary>扩展模式（m_extend）</summary>
    private bool _extend;
    /// <summary>最近一次替换查找是否命中（m_isFound）</summary>
    private bool _isFound;
    /// <summary>替换文本（m_replaceWithText）</summary>
    private string _replaceWithText = string.Empty;
    /// <summary>静默处理标志（m_isStatic：空行/空白清理等不弹确认）</summary>
    private bool _isStatic;
    /// <summary>反向查找（m_isReverseFind）：只在「查找上一个」生效，只影响查找页</summary>
    private bool _isReverseFind;
    /// <summary>上次查找/操作所在的编辑器（m_curEditWin）：切文档即认定第一次查找</summary>
    private EditorControl? _curEditWin;

    // ==================== 历史 ====================
    /// <summary>查找历史（最新在前，最多 15 条）</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<string> _findHistory = new();
    /// <summary>替换历史（最新在前，最多 15 条）</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<string> _replaceHistory = new();

    // ==================== 查找页控件（findwin.ui tab_find） ====================
    /// <summary>查找目标下拉框 findComboBox</summary>
    private readonly ComboBox _findCombo = MakeEditableCombo();
    /// <summary>反向查找 findBackwardBox</summary>
    private readonly CheckBox _findBackwardBox = new() { Content = "反向查找" };
    /// <summary>全词匹配 findMatchWholeBox</summary>
    private readonly CheckBox _findMatchWholeBox = new() { Content = "全词匹配" };
    /// <summary>匹配大小写 findMatchCaseBox</summary>
    private readonly CheckBox _findMatchCaseBox = new() { Content = "匹配大小写" };
    /// <summary>循环查找 findWrapBox（默认勾选）</summary>
    private readonly CheckBox _findWrapBox = new() { Content = "循环查找", IsChecked = true };
    /// <summary>查找模式-普通 findModeNormalBt（默认勾选）</summary>
    private readonly RadioButton _findModeNormalBt = new() { Content = "普通", IsChecked = true };
    /// <summary>查找模式-正则 findModeRegularBt</summary>
    private readonly RadioButton _findModeRegularBt = new() { Content = "正则表达式" };
    /// <summary>查找模式-扩展 findModeExtendBt</summary>
    private readonly RadioButton _findModeExtendBt = new() { Content = "扩展(\\n,\\r,\\t,\\0,\\x...)" };

    // ==================== 替换页控件（findwin.ui tab_replace） ====================
    /// <summary>替换页的查找目标 replaceTextBox</summary>
    private readonly ComboBox _replaceTextBox = MakeEditableCombo();
    /// <summary>替换为 replaceWithBox</summary>
    private readonly ComboBox _replaceWithBox = MakeEditableCombo();
    /// <summary>反向查找 replaceBackwardBox</summary>
    private readonly CheckBox _replaceBackwardBox = new() { Content = "反向查找" };
    /// <summary>全词匹配 replaceMatchWholeBox</summary>
    private readonly CheckBox _replaceMatchWholeBox = new() { Content = "全词匹配" };
    /// <summary>匹配大小写 replaceMatchCaseBox</summary>
    private readonly CheckBox _replaceMatchCaseBox = new() { Content = "匹配大小写" };
    /// <summary>循环查找 replaceWrapBox（默认勾选）</summary>
    private readonly CheckBox _replaceWrapBox = new() { Content = "循环查找", IsChecked = true };
    /// <summary>替换页查找模式-普通 replaceModeNormalBox（默认勾选）</summary>
    private readonly RadioButton _replaceModeNormalBox = new() { Content = "普通", IsChecked = true };
    /// <summary>替换页查找模式-正则 replaceModeRegularBt</summary>
    private readonly RadioButton _replaceModeRegularBt = new() { Content = "正则表达式" };
    /// <summary>替换页查找模式-扩展 replaceModeExtendBox</summary>
    private readonly RadioButton _replaceModeExtendBox = new() { Content = "扩展(\\n,\\r,\\t,\\0,\\x...)" };

    // ==================== 目录查找页控件（findwin.ui tab_dirfind） ====================
    /// <summary>目标目录 destFindDir</summary>
    private readonly TextBox _destFindDir = new() { Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>查找目标 dirFindWhat</summary>
    private readonly ComboBox _dirFindWhat = MakeEditableCombo();
    /// <summary>替换为 dirReplaceWhat</summary>
    private readonly ComboBox _dirReplaceWhat = MakeEditableCombo();
    /// <summary>跳过目录名输入框 skipDirNames（默认禁用，占位符为默认值）</summary>
    private readonly TextBox _skipDirNames = new() { IsEnabled = false, Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>跳过目录名勾选 skipDir</summary>
    private readonly CheckBox _skipDir = new() { Content = "跳过目录名：" };
    /// <summary>文件类型输入框 fileType（默认禁用）</summary>
    private readonly TextBox _fileType = new() { IsEnabled = false, Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>文件类型勾选 dealFileType</summary>
    private readonly CheckBox _dealFileType = new() { Content = "文件类型：" };
    /// <summary>目录页全词匹配 dirFindMatchWholeBox</summary>
    private readonly CheckBox _dirFindMatchWholeBox = new() { Content = "全词匹配" };
    /// <summary>目录页匹配大小写 dirFindMatchCaseBox</summary>
    private readonly CheckBox _dirFindMatchCaseBox = new() { Content = "匹配大小写" };
    /// <summary>目录页查找模式-普通 dirFindModeNormalBox（默认勾选）</summary>
    private readonly RadioButton _dirFindModeNormalBox = new() { Content = "普通", IsChecked = true };
    /// <summary>目录页查找模式-正则 dirFindModeRegularBt</summary>
    private readonly RadioButton _dirFindModeRegularBt = new() { Content = "正则表达式" };
    /// <summary>目录页查找模式-扩展 dirFindModeExtendBox</summary>
    private readonly RadioButton _dirFindModeExtendBox = new() { Content = "扩展(\\n,\\r,\\t,\\0,\\x...)" };
    /// <summary>跳过子目录 skipChildDirs</summary>
    private readonly CheckBox _skipChildDirs = new() { Content = "跳过子目录" };
    /// <summary>跳过隐藏文件 skipHideFile（默认勾选）</summary>
    private readonly CheckBox _skipHideFile = new() { Content = "跳过隐藏文件", IsChecked = true };
    /// <summary>跳过二进制文件 skipBinary（默认勾选但禁用，同 ND2 .ui）</summary>
    private readonly CheckBox _skipBinary = new() { Content = "跳过二进制文件", IsChecked = true, IsEnabled = false };
    /// <summary>跳过超过大小的文件 skipFileMaxSize（默认勾选）</summary>
    private readonly CheckBox _skipFileMaxSize = new() { Content = "跳过超过大小的文件", IsChecked = true };
    /// <summary>大小阈值 maxFileSizeSpinBox（1..30，默认 20 MB）</summary>
    private readonly TextBox _maxFileSizeSpinBox = new() { Width = 50, Text = "20", Height = 24, VerticalContentAlignment = VerticalAlignment.Center };

    // ==================== 标记页控件（findwin.ui tab_mark） ====================
    /// <summary>标记目标 markTextBox</summary>
    private readonly ComboBox _markTextBox = MakeEditableCombo();
    /// <summary>标记页全词匹配 markMatchWholeBox</summary>
    private readonly CheckBox _markMatchWholeBox = new() { Content = "全词匹配" };
    /// <summary>标记页匹配大小写 markMatchCaseBox = new() { Content = "匹配大小写" }</summary>
    private readonly CheckBox _markMatchCaseBox = new() { Content = "匹配大小写" };
    /// <summary>标记页查找模式-普通 markModeNormalBox（默认勾选）</summary>
    private readonly RadioButton _markModeNormalBox = new() { Content = "普通", IsChecked = true };
    /// <summary>标记页查找模式-正则 markModeRegularBt</summary>
    private readonly RadioButton _markModeRegularBt = new() { Content = "正则表达式" };
    /// <summary>标记页查找模式-扩展 markModeExtendBox</summary>
    private readonly RadioButton _markModeExtendBox = new() { Content = "扩展(\\n,\\r,\\t,\\0,\\x...)" };

    /// <summary>四页页签容器 findinfilesTab</summary>
    private readonly TabControl _tabs = new();
    /// <summary>窗口内状态栏（ND2 ui.statusbar）</summary>
    private readonly TextBlock _statusText = new() { Foreground = Application.Current.Resources["TextSecondaryBrush"] as Brush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    /// <summary>状态栏清空定时器</summary>
    private DispatcherTimer? _statusTimer;

    /// <summary>目录查找/替换用的离屏编辑器（ND2 pEditTemp），惰性创建</summary>
    private EditorControl? _pEditTemp;
    /// <summary>目录查找时当前文件解码用的代码页（写回时按原编码保存，对应 ND2 Edit_Text_Code 属性）</summary>
    private int _tempCodePage = EncodingService.CpUtf8;
    /// <summary>目录查找时当前文件是否带 BOM</summary>
    private bool _tempBom;
    /// <summary>目录遍历进度窗（WalkDirfile 期间显示）</summary>
    private ProgressWindow? _progress;

    // ==================== 构造 ====================
    /// <summary>
    /// 构造查找窗口：搭四页页签界面、挂事件、回填历史与几何。
    /// </summary>
    /// <param name="host">主窗口提供的回调集合</param>
    public FindWindow(IFindWindowHost host)
    {
        _host = host;

        Title = "查找与替换";
        Width = 689;
        Height = 384;
        MinWidth = 620;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;

        // 历史回填（ND2 setFindHistory/setReplaceHistory：加进四个查找框/两个替换框，清空编辑文本）
        var s = SettingsService.Current;
        foreach (var h in s.FindHistory.Take(MaxHistoryCount)) _findHistory.Add(h);
        foreach (var h in s.ReplaceHistory.Take(MaxHistoryCount)) _replaceHistory.Add(h);
        _findCombo.ItemsSource = _findHistory;
        _replaceTextBox.ItemsSource = _findHistory;
        _dirFindWhat.ItemsSource = _findHistory;
        _markTextBox.ItemsSource = _findHistory;
        _replaceWithBox.ItemsSource = _replaceHistory;
        _dirReplaceWhat.ItemsSource = _replaceHistory;
        _findCombo.Text = string.Empty;
        _replaceTextBox.Text = string.Empty;
        _dirFindWhat.Text = string.Empty;
        _markTextBox.Text = string.Empty;
        _replaceWithBox.Text = string.Empty;
        _dirReplaceWhat.Text = string.Empty;

        // 占位符（ND2 placeholderText）
        _skipDirNames.Text = "debug:Debug:.vs:.git:.svn";
        _fileType.Text = "*.c:*.cpp:*.h";

        // 四页页签
        _tabs.Items.Add(BuildFindTab());
        _tabs.Items.Add(BuildReplaceTab());
        _tabs.Items.Add(BuildDirFindTab());
        _tabs.Items.Add(BuildMarkTab());
        _tabs.Items.Add(BuildSettingsTab());
        _tabs.SelectionChanged += (_, _) => SlotTabIndexChange(_tabs.SelectedIndex);

        // 状态栏
        var statusBar = new Border
        {
            Background = Application.Current.Resources["PanelBackground"] as Brush,
            BorderBrush = Application.Current.Resources["BorderBrush"] as Brush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 3, 8, 3),
            Child = _statusText,
        };

        var root = new DockPanel();
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);
        root.Children.Add(_tabs);
        Content = root;

        // 事件连线（findwin.cpp:50-56）
        _findModeRegularBt.Checked += (_, _) => SlotFindModeRegularBtChange(true);
        _findModeRegularBt.Unchecked += (_, _) => SlotFindModeRegularBtChange(false);
        _replaceModeRegularBt.Checked += (_, _) => SlotReplaceModeRegularBtChange(true);
        _replaceModeRegularBt.Unchecked += (_, _) => SlotReplaceModeRegularBtChange(false);
        _dealFileType.Checked += (_, _) => SlotDealFileTypeChange(true);
        _dealFileType.Unchecked += (_, _) => SlotDealFileTypeChange(false);
        _skipDir.Checked += (_, _) => SlotSkipDirChange(true);
        _skipDir.Unchecked += (_, _) => SlotSkipDirChange(false);
        _findCombo.KeyDown += (_, e) =>
        {
            // eventFilter（findwin.cpp:367-388）：查找框里回车 = 点「查找下一个」
            if (e.Key == Key.Enter) { SlotFindNext(); e.Handled = true; }
        };

        // 窗口级快捷键：Esc 关闭（ccnotepad.cpp:7061-7064 QShortcut WidgetWithChildrenShortcut）；
        // 按钮上挂的快捷键（findwin.ui:224/240/256：F3=查找下一个、F4=查找上一个、Ctrl+T=计数）
        // 在 Qt 里是 QPushButton::shortcut，窗口内焦点在哪都能触发，这里统一在预览阶段拦。
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
            if (e.Key == Key.F3) { SlotFindNext(); e.Handled = true; return; }
            if (e.Key == Key.F4) { SlotFindPrev(); e.Handled = true; return; }
            if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control) { SlotFindCount(); e.Handled = true; }
        };
        // 失去焦点时窗口变半透明（findwin.cpp:342-364）
        Deactivated += (_, _) => Opacity = 0.6;
        Activated += (_, _) => Opacity = 1.0;
        // 关窗保存几何与历史（ND2 slot_saveSearchHistory / FINDWINSIZE）
        Closing += (_, _) => SaveOnClose();
    }

    // ==================== 界面搭建小工具 ====================
    /// <summary>造一个可编辑下拉框（宽度撑满、主题前景色）</summary>
    private static ComboBox MakeEditableCombo() => new()
    {
        IsEditable = true,
        StaysOpenOnEdit = true,
        Height = 24,
        VerticalContentAlignment = VerticalAlignment.Center,
        Foreground = Application.Current.Resources["TextBrush"] as Brush,
    };

    /// <summary>造一个按钮（统一内边距）</summary>
    private static Button MakeButton(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6), MinWidth = 72 };
        b.Click += click;
        return b;
    }

    /// <summary>按 ND2 的「标签 + 控件」一行包装成 DockPanel（标签固定宽度）</summary>
    private static DockPanel LabeledRow(string label, System.Windows.UIElement control, double labelWidth = 90)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var tb = new TextBlock
        {
            Text = label,
            Width = labelWidth,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Application.Current.Resources["TextSecondaryBrush"] as Brush,
        };
        DockPanel.SetDock(tb, Dock.Left);
        row.Children.Add(tb);
        row.Children.Add(control);
        return row;
    }

    /// <summary>把一组复选框/单选钮排成一行</summary>
    private static StackPanel CheckRow(params System.Windows.Controls.Primitives.ToggleButton[] boxes)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var b in boxes)
        {
            b.Margin = new Thickness(0, 0, 14, 0);
            b.Foreground = Application.Current.Resources["TextBrush"] as Brush;
            p.Children.Add(b);
        }
        return p;
    }

    /// <summary>造「查找模式」GroupBox：普通 / 正则表达式 / 扩展 三选一</summary>
    /// <summary>ND2 复选框竖排列（findwin.ui verticalLayout_2 等：间距 6，全部左对齐）</summary>
    private static StackPanel CheckColumn(params System.Windows.Controls.Primitives.ToggleButton[] boxes)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var b in boxes)
        {
            b.Margin = new Thickness(0, 0, 0, 6);
            b.Foreground = Application.Current.Resources["TextBrush"] as Brush;
            p.Children.Add(b);
        }
        return p;
    }

    /// <summary>固定高度间隔（ND2 verticalSpacer 的 20/40px 等价物）</summary>
    private static System.Windows.FrameworkElement VSpacer(double height)
        => new System.Windows.Controls.Border { Height = height };

    /// <summary>
    /// 查找模式组：ND2 各页的 QGroupBox「Search Mode」（findwin.ui gridLayout row0-2）：
    /// 竖排、顺序固定为 普通 → 扩展(...) → 正则表达式（注意正则在最下面）。
    /// </summary>
    private static GroupBox ModeColumn(RadioButton normal, RadioButton extend, RadioButton regex)
    {
        foreach (var r in new[] { normal, extend, regex })
        {
            r.GroupName = "mode_" + normal.GetHashCode();
            r.Margin = new Thickness(0, 0, 0, 6);
            r.Foreground = Application.Current.Resources["TextBrush"] as Brush;
        }
        var col = new StackPanel();
        col.Children.Add(normal);
        col.Children.Add(extend);
        col.Children.Add(regex);
        return new GroupBox { Header = "查找模式", Content = col, Margin = new Thickness(0, 0, 0, 6) };
    }

    /// <summary>右侧竖排按钮列（ND2 四页签同款：按钮最小 200×28、等宽拉伸、间距 6，findwin.ui 各页右侧 QVBoxLayout）</summary>
    private static StackPanel ButtonColumn(params System.Windows.Controls.Button[] buttons)
    {
        var col = new StackPanel { Margin = new Thickness(12, 0, 0, 0), MinWidth = 200 };
        foreach (var b in buttons)
        {
            b.MinHeight = 28;
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(0, 0, 0, 6);
            col.Children.Add(b);
        }
        return col;
    }

    /// <summary>两栏根布局（ND2 各页根 QHBoxLayout：左内容自适应拉伸、右按钮列固定）</summary>
    private static System.Windows.Controls.Grid TwoColumnRoot(System.Windows.UIElement left, System.Windows.UIElement right)
    {
        var g = new System.Windows.Controls.Grid();
        g.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        System.Windows.Controls.Grid.SetColumn(left, 0);
        System.Windows.Controls.Grid.SetColumn(right, 1);
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }

    /// <summary>搭「查找」页（findwin.ui tab_find）</summary>
    private TabItem BuildFindTab()
    {
        // 左内容列（findwin.ui tab_find 左侧 verticalLayout_4：查找行 → 间隔 → 复选框竖排 →
        // 间隔 → 查找模式组；复选框与单选全部竖排，单选顺序 普通/扩展/正则）
        var left = new StackPanel();
        left.Children.Add(LabeledRow("查找目标：", _findCombo));
        left.Children.Add(VSpacer(14));
        left.Children.Add(CheckColumn(_findBackwardBox, _findMatchWholeBox, _findMatchCaseBox, _findWrapBox));
        left.Children.Add(VSpacer(14));
        left.Children.Add(ModeColumn(_findModeNormalBt, _findModeExtendBt, _findModeRegularBt));

        // 右侧按钮列（findwin.ui verticalLayout：8 个按钮竖排，最小 200×28）
        var right = ButtonColumn(
            MakeButton("查找下一个(F3)", (_, _) => SlotFindNext()),
            MakeButton("查找上一个(F4)", (_, _) => SlotFindPrev()),
            MakeButton("计数(T)", (_, _) => SlotFindCount()),
            MakeButton("在当前文件中查找", (_, _) => SlotFindAllInCurDoc()),
            MakeButton("查找所有打开文件", (_, _) => SlotFindAllInOpenDoc()),
            MakeButton("提取正则结果到剪切板", (_, _) => OnCopyReFindResult()),
            MakeButton("清空结果", (_, _) => _host.ClearFindResult()),
            MakeButton("关闭", (_, _) => Close()));
        return new TabItem { Header = "查找", Content = TwoColumnRoot(left, right) };
    }

    /// <summary>搭「替换」页（findwin.ui tab_replace）</summary>
    private TabItem BuildReplaceTab()
    {
        // 左内容列（findwin.ui tab_replace：查找/替换两行 → 复选框竖排 → 查找模式组）
        var left = new StackPanel();
        left.Children.Add(LabeledRow("查找目标：", _replaceTextBox));
        left.Children.Add(LabeledRow("替换为：", _replaceWithBox));
        left.Children.Add(CheckColumn(_replaceBackwardBox, _replaceMatchWholeBox, _replaceMatchCaseBox, _replaceWrapBox));
        left.Children.Add(VSpacer(14));
        left.Children.Add(ModeColumn(_replaceModeNormalBox, _replaceModeExtendBox, _replaceModeRegularBt));

        // 右侧按钮列（findwin.ui verticalLayout_8，按钮文案照 realcompare_zh.ts）
        var right = ButtonColumn(
            MakeButton("查找下一个", (_, _) => SlotReplaceFindNext()),
            MakeButton("替换", (_, _) => SlotReplace()),
            MakeButton("在当前文件中替换", (_, _) => SlotReplaceAll()),
            MakeButton("替换所有打开文件", (_, _) => SlotReplaceAllInOpenDoc()),
            MakeButton("关闭", (_, _) => Close()));
        return new TabItem { Header = "替换", Content = TwoColumnRoot(left, right) };
    }

    /// <summary>搭「在目录查找」页（findwin.ui tab_dirfind）</summary>
    private TabItem BuildDirFindTab()
    {
        var panel = new StackPanel { Margin = new Thickness(10) };

        // 目标目录 + 选择按钮
        var dirRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var selectBtn = MakeButton("选择", (_, _) => SlotDirSelectDest());
        DockPanel.SetDock(selectBtn, Dock.Right);
        dirRow.Children.Add(selectBtn);
        dirRow.Children.Add(LabeledRow("目标目录：", _destFindDir));
        panel.Children.Add(dirRow);

        panel.Children.Add(LabeledRow("查找目标：", _dirFindWhat));
        panel.Children.Add(LabeledRow("替换为：", _dirReplaceWhat));

        // 跳过目录名 / 文件类型：勾选 + 文本框（默认禁用）
        var skipRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        _skipDir.Margin = new Thickness(0, 0, 6, 0);
        _skipDir.Foreground = Application.Current.Resources["TextBrush"] as Brush;
        _skipDirNames.Width = 230;
        skipRow.Children.Add(_skipDir);
        skipRow.Children.Add(_skipDirNames);
        panel.Children.Add(skipRow);

        var typeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        _dealFileType.Margin = new Thickness(0, 0, 6, 0);
        _dealFileType.Foreground = Application.Current.Resources["TextBrush"] as Brush;
        _fileType.Width = 230;
        typeRow.Children.Add(_dealFileType);
        typeRow.Children.Add(_fileType);
        panel.Children.Add(typeRow);

        // 复选框竖排 + 查找模式竖排（ND2 tab_dirfind 的 gridLayout_6 同款）
        panel.Children.Add(CheckColumn(_dirFindMatchWholeBox, _dirFindMatchCaseBox));
        panel.Children.Add(VSpacer(14));
        panel.Children.Add(ModeColumn(_dirFindModeNormalBox, _dirFindModeExtendBox, _dirFindModeRegularBt));

        // 选项组
        var optRow1 = CheckRow(_skipChildDirs, _skipHideFile, _skipBinary);
        var optRow2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        _skipFileMaxSize.Margin = new Thickness(0, 0, 6, 0);
        _skipFileMaxSize.Foreground = Application.Current.Resources["TextBrush"] as Brush;
        optRow2.Children.Add(_skipFileMaxSize);
        optRow2.Children.Add(_maxFileSizeSpinBox);
        optRow2.Children.Add(new TextBlock
        {
            Text = "MB",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Foreground = Application.Current.Resources["TextSecondaryBrush"] as Brush,
        });
        var optContent = new StackPanel();
        optContent.Children.Add(optRow1);
        optContent.Children.Add(optRow2);
        panel.Children.Add(new GroupBox { Header = "选项", Content = optContent, Margin = new Thickness(0, 0, 0, 6) });

        // 右侧按钮列（findwin.ui tab_dirfind 右侧：全部查找 / 在目录文件中替换 / 清空结果 / 关闭）
        var right = ButtonColumn(
            MakeButton("全部查找", (_, _) => SlotDirFindAll()),
            MakeButton("在目录文件中替换", (_, _) => SlotDirReplaceAll()),
            MakeButton("清空结果", (_, _) => _host.ClearFindResult()),
            MakeButton("关闭", (_, _) => Close()));

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = TwoColumnRoot(panel, right) };
        return new TabItem { Header = "在目录查找", Content = scroll };
    }

    /// <summary>搭「标记」页（findwin.ui tab_mark）</summary>
    private TabItem BuildMarkTab()
    {
        // 左内容列（findwin.ui tab_mark：标记目标行 → 全词/大小写竖排 → 查找模式组）
        var left = new StackPanel();
        left.Children.Add(LabeledRow("标记目标：", _markTextBox));
        left.Children.Add(CheckColumn(_markMatchWholeBox, _markMatchCaseBox));
        left.Children.Add(VSpacer(14));
        left.Children.Add(ModeColumn(_markModeNormalBox, _markModeExtendBox, _markModeRegularBt));

        // 右侧按钮列（findwin.ui verticalLayout_12）
        var right = ButtonColumn(
            MakeButton("全部标记", (_, _) => SlotMarkAll()),
            MakeButton("标记加书签", (_, _) => OnMarkAndBook()),
            MakeButton("清除", (_, _) => SlotClearMark()),
            MakeButton("清除全部标记", (_, _) => SlotClearAllMark()),
            MakeButton("关闭", (_, _) => Close()));
        return new TabItem { Header = "标记", Content = TwoColumnRoot(left, right) };
    }

    // ==================== 设置页（ND2 新版 FindWin 第 5 页签「设置」） ====================

    /// <summary>
    /// 第 5 页签「设置」：查找历史上限、结果行显示模式、F3/F4 快捷键行为、双击/选中高亮选项。
    /// 逐项照新版 notepad-- 截图复刻；「保存」把整页写回 SettingsService 并立即生效。
    /// </summary>
    private TabItem BuildSettingsTab()
    {
        var st = SettingsService.Current;

        // —— 最大历史记录数量 ——
        var histMax = new TextBox
        {
            Text = Math.Clamp(st.FindMaxHistory, 5, 100).ToString(),
            Width = 60,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var histRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8) };
        histRow.Children.Add(new TextBlock { Text = "最大历史记录数量:", VerticalAlignment = VerticalAlignment.Center });
        histRow.Children.Add(histMax);
        histRow.Children.Add(new TextBlock { Text = "(5-100)", Margin = new Thickness(6, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        histRow.Children.Add(MakeButton("清除历史记录", (_, _) =>
        {
            // ND2 新版「清除历史记录」：查找/替换两份历史一起清（旧版 slot_clearHistoryOpenList 同义）
            _findHistory.Clear();
            _replaceHistory.Clear();
            SettingsService.Current.FindHistory.Clear();
            SettingsService.Current.ReplaceHistory.Clear();
            SettingsService.Save();
            Status("查找历史已清除", 4000);
        }));

        // —— 查找结果行显示模式 ——
        var modeFull = new RadioButton { Content = "显示结果所在的整个内容（不推荐，长行卡）", GroupName = "resMode", Margin = new Thickness(0, 2, 0, 2) };
        var modePartial = new RadioButton { Content = "显示结果前后的部分内容", GroupName = "resMode", Margin = new Thickness(0, 2, 0, 2) };
        var partialChars = new TextBox
        {
            Text = Math.Clamp(st.ResultPartialChars, 20, 500).ToString(),
            Width = 120,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var partialRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 2, 0, 2) };
        partialRow.Children.Add(modePartial);
        partialRow.Children.Add(partialChars);
        partialRow.Children.Add(new TextBlock { Text = "(20-500)", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (st.ResultShowMode == 0) modeFull.IsChecked = true; else modePartial.IsChecked = true;
        var resultGroup = new GroupBox
        {
            Header = "查找结果行显示模式",
            Margin = new Thickness(0, 0, 0, 8),
            Content = new StackPanel { Margin = new Thickness(6) },
        };
        ((StackPanel)resultGroup.Content).Children.Add(modeFull);
        ((StackPanel)resultGroup.Content).Children.Add(partialRow);

        // —— 查找快捷键行为（F3 F4）——
        var f3FollowText = new RadioButton { Content = "快捷键F3 F4查找时，跟随上次查找框中的查找内容。", GroupName = "f3Mode", Margin = new Thickness(0, 2, 0, 2) };
        var f3FollowSel = new RadioButton { Content = "快捷键F3 F4查找时，跟随当前选中的文本字段。", GroupName = "f3Mode", Margin = new Thickness(0, 2, 0, 2) };
        if (st.F3F4FollowSelection) f3FollowSel.IsChecked = true; else f3FollowText.IsChecked = true;
        var f3WholeWord = new CheckBox { Content = "全词匹配", IsChecked = st.F3F4WholeWord, Margin = new Thickness(24, 4, 40, 2) };
        var f3Case = new CheckBox { Content = "大小写敏感", IsChecked = st.F3F4CaseSensitive, Margin = new Thickness(24, 2, 0, 2) };
        var f3Flags = new StackPanel { Orientation = Orientation.Horizontal };
        f3Flags.Children.Add(f3WholeWord);
        f3Flags.Children.Add(f3Case);
        var f3Group = new GroupBox
        {
            Header = "查找快捷键行为（F3 F4）",
            Margin = new Thickness(0, 0, 0, 8),
            Content = new StackPanel { Margin = new Thickness(6) },
        };
        ((StackPanel)f3Group.Content).Children.Add(f3FollowText);
        ((StackPanel)f3Group.Content).Children.Add(f3FollowSel);
        ((StackPanel)f3Group.Content).Children.Add(f3Flags);

        // —— 其它查找选项 ——
        var optWholeWord = new CheckBox { Content = "双击或选中内容高亮时，全词匹配。", IsChecked = st.DblClickWholeWord, Margin = new Thickness(0, 2, 0, 2) };
        var optIgnoreCase = new CheckBox { Content = "双击或选中内容高亮时，忽略大小写。", IsChecked = st.DblClickIgnoreCase, Margin = new Thickness(0, 2, 0, 2) };
        var optDisable = new CheckBox { Content = "关闭双击或选择内容时高亮功能", IsChecked = st.DisableSelectHighlight, Margin = new Thickness(0, 2, 0, 2) };
        var optAutoFold = new CheckBox { Content = "自动折叠现有查找结果", IsChecked = st.AutoFoldFindResults, Margin = new Thickness(0, 2, 0, 2) };
        var optGroup = new GroupBox
        {
            Header = "其它查找选项",
            Margin = new Thickness(0, 0, 0, 8),
            Content = new StackPanel { Margin = new Thickness(6) },
        };
        ((StackPanel)optGroup.Content).Children.Add(optWholeWord);
        ((StackPanel)optGroup.Content).Children.Add(optIgnoreCase);
        ((StackPanel)optGroup.Content).Children.Add(optDisable);
        ((StackPanel)optGroup.Content).Children.Add(optAutoFold);

        // —— 保存 ——
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        saveRow.Children.Add(MakeButton("保存", (_, _) =>
        {
            int hist = int.TryParse(histMax.Text.Trim(), out var h) ? h : 15;
            int chars = int.TryParse(partialChars.Text.Trim(), out var c) ? c : 260;
            SettingsService.Current.FindMaxHistory = Math.Clamp(hist, 5, 100);
            SettingsService.Current.ResultShowMode = modeFull.IsChecked == true ? 0 : 1;
            SettingsService.Current.ResultPartialChars = Math.Clamp(chars, 20, 500);
            SettingsService.Current.F3F4FollowSelection = f3FollowSel.IsChecked == true;
            SettingsService.Current.F3F4WholeWord = f3WholeWord.IsChecked == true;
            SettingsService.Current.F3F4CaseSensitive = f3Case.IsChecked == true;
            SettingsService.Current.DblClickWholeWord = optWholeWord.IsChecked == true;
            SettingsService.Current.DblClickIgnoreCase = optIgnoreCase.IsChecked == true;
            SettingsService.Current.DisableSelectHighlight = optDisable.IsChecked == true;
            SettingsService.Current.AutoFoldFindResults = optAutoFold.IsChecked == true;
            SettingsService.Save();
            // 历史上限可能变小：两份历史立即按新上限裁剪
            while (_findHistory.Count > MaxHistoryCount) _findHistory.RemoveAt(_findHistory.Count - 1);
            while (_replaceHistory.Count > MaxHistoryCount) _replaceHistory.RemoveAt(_replaceHistory.Count - 1);
            Status("查找设置已保存", 4000);
        }));

        var panel = new StackPanel { Margin = new Thickness(10) };
        panel.Children.Add(histRow);
        panel.Children.Add(resultGroup);
        panel.Children.Add(f3Group);
        panel.Children.Add(optGroup);
        panel.Children.Add(saveRow);
        return new TabItem { Header = "设置", Content = panel };
    }

    // ==================== 状态栏与关闭 ====================

    /// <summary>窗口状态栏消息（ND2 ui.statusbar->showMessage；带 timeout 毫秒时到点清空）</summary>
    /// <param name="message">要显示的文本</param>
    /// <param name="timeoutMs">多少毫秒后清空；&lt;=0 表示不清</param>
    public void Status(string message, int timeoutMs = 0)
    {
        _statusText.Text = message;
        _statusTimer?.Stop();
        if (timeoutMs <= 0) return;
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(timeoutMs) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer?.Stop();
            _statusText.Text = string.Empty;
        };
        _statusTimer.Start();
    }

    /// <summary>蜂鸣（ND2 QApplication::beep）</summary>
    private static void Beep() => System.Media.SystemSounds.Beep.Play();

    /// <summary>
    /// 关窗拦截：参考实现的 FindWin 没有 WA_DeleteOnClose，close() 只是把窗口藏起来，
    /// 下次 initFindWindow 复用同一个实例（勾选状态、输入框内容、查找历史都还在）。
    /// 这里照做：取消真正的关闭，只隐藏；真正销毁留给主窗口退出时调 <see cref="DisposeWindow"/>。
    /// </summary>
    /// <param name="e">关闭事件参数；置 Cancel 阻止销毁</param>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        // 只有显式销毁（DisposeWindow）才放行；用户点 ✕ / Esc / 「关闭」按钮一律隐藏
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
        }
    }

    /// <summary>是否允许真正关闭（主窗口退出时由 <see cref="DisposeWindow"/> 置真）</summary>
    private bool _allowClose;

    /// <summary>
    /// 真正关闭并释放查找窗口（主窗口退出时调用，对应 ND2 析构里的 delete pEditTemp）。
    /// </summary>
    public void DisposeWindow()
    {
        _allowClose = true;
        Close();
    }

    /// <summary>关窗时保存几何（ND2 FINDWINSIZE）与查找/替换历史（ND2 slot_saveSearchHistory，最多 15 条）</summary>
    private void SaveOnClose()
    {
        try
        {
            var s = SettingsService.Current;
            s.FindWindowGeometry = FormattableString.Invariant($"{Left},{Top},{Width},{Height}");
            s.FindHistory = _findHistory.Take(MaxHistoryCount).ToList();
            s.ReplaceHistory = _replaceHistory.Take(MaxHistoryCount).ToList();
            SettingsService.Save();
        }
        catch
        {
            // 保存失败不影响关闭
        }
        // 释放离屏查找编辑器（ND2 ~FindWin 里 delete pEditTemp）
        if (_pEditTemp != null)
        {
            _host.ReleaseSearchEditor(_pEditTemp);
            _pEditTemp = null;
        }
    }

    /// <summary>恢复上次窗口几何（ND2 restoreGeometry(FINDWINSIZE)）</summary>
    public void RestoreGeometry()
    {
        var parts = SettingsService.Current.FindWindowGeometry.Split(',');
        if (parts.Length != 4) return;
        var v = new double[4];
        for (int i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v[i]))
                return;
        }
        Left = v[0];
        Top = v[1];
        Width = v[2];
        Height = v[3];
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

    // ==================== 页签与焦点（findwin.cpp:85-256） ====================

    /// <summary>切换页签（ND2 setCurrentTab）：设置选中页并按页聚焦对应输入框</summary>
    /// <param name="index">0=查找 1=替换 2=目录 3=标记</param>
    public void SetCurrentTab(int index)
    {
        if (index >= 0 && index < _tabs.Items.Count) _tabs.SelectedIndex = index;
        if (index == 0)
        {
            _findCombo.Focus();
            SelectAllComboText(_findCombo);
        }
        else if (index == 1)
        {
            _replaceTextBox.Focus();
            SelectAllComboText(_replaceTextBox);
        }
        Activate();
    }

    /// <summary>按页聚焦输入框并全选（ND2 keywordWinGetFouse，findwin.cpp:214-238）</summary>
    /// <param name="tabIndex">0=查找 1=替换 2=目录 3=标记</param>
    public void KeywordWinGetFocus(int tabIndex)
    {
        switch (tabIndex)
        {
            case 0:
                Activate();
                _findCombo.Focus();
                SelectAllComboText(_findCombo);
                break;
            case 1:
                _replaceTextBox.Focus();
                SelectAllComboText(_replaceTextBox);
                break;
            case 2:
                _dirFindWhat.Focus();
                SelectAllComboText(_dirFindWhat);
                break;
            case 3:
                _markTextBox.Focus();
                SelectAllComboText(_markTextBox);
                break;
        }
    }

    /// <summary>选中可编辑 ComboBox 内部 TextBox 的全部文本（QComboBox::lineEdit()->selectAll）</summary>
    private static void SelectAllComboText(ComboBox combo)
    {
        if (combo.Template?.FindName("PART_EditableTextBox", combo) is TextBox box) box.SelectAll();
    }

    /// <summary>页签切换槽（findwin.cpp:85-132 slot_tabIndexChange）</summary>
    /// <param name="index">新页签下标</param>
    private void SlotTabIndexChange(int index)
    {
        if (index == 1)
        {
            _replaceTextBox.Focus();
            SelectAllComboText(_replaceTextBox);
            // 替换框为空且查找框有词（且词长 &lt; 120）→ 把查找词抄进替换框
            if (_replaceTextBox.Text.Length == 0 && _findCombo.Text.Length > 0 && _findCombo.Text.Length < MaxRecordKeyLength)
                _replaceTextBox.Text = _findCombo.Text;
        }
        else if (index == 0)
        {
            _findCombo.Focus();
            SelectAllComboText(_findCombo);
            if (_findCombo.Text.Length == 0 && _replaceTextBox.Text.Length > 0 && _replaceTextBox.Text.Length < MaxRecordKeyLength)
                _findCombo.Text = _replaceTextBox.Text;
        }
        else if (index == 2)
        {
            _dirFindWhat.Focus();
            SelectAllComboText(_dirFindWhat);
        }
        else if (index == 3)
        {
            _markTextBox.Focus();
            SelectAllComboText(_markTextBox);
        }

        _isFindFirst = true;
        if (_findHistory.Count == 0) return;
    }

    /// <summary>勾选「文件类型」时启用文本框并填占位符（findwin.cpp:134-151 slot_dealFileTypeChange）</summary>
    private void SlotDealFileTypeChange(bool state)
    {
        if (state)
        {
            _fileType.IsEnabled = true;
            if (_fileType.Text.Length == 0) _fileType.Text = "*.c:*.cpp:*.h";
            _fileType.Focus();
            _fileType.SelectAll();
        }
        else
        {
            _fileType.IsEnabled = false;
        }
    }

    /// <summary>勾选「跳过目录名」时启用文本框并填占位符（findwin.cpp:153-170 slot_skipDirChange）</summary>
    private void SlotSkipDirChange(bool state)
    {
        if (state)
        {
            _skipDirNames.IsEnabled = true;
            if (_skipDirNames.Text.Length == 0) _skipDirNames.Text = "debug:Debug:.vs:.git:.svn";
            _skipDirNames.Focus();
            _skipDirNames.SelectAll();
        }
        else
        {
            _skipDirNames.IsEnabled = false;
        }
    }

    /// <summary>自动调整当前编辑器：文档变了就认定第一次查找（findwin.cpp:173-183）</summary>
    private EditorControl? AutoAdjustCurrentEditWin()
    {
        var editor = _host.CurrentFindEditor;
        if (!ReferenceEquals(_curEditWin, editor))
        {
            _curEditWin = editor;
            _isFindFirst = true;
        }
        return editor;
    }

    // ==================== 文本预填（findwin.cpp:208-256） ====================

    /// <summary>预填查找框并记历史（ND2 setFindText）</summary>
    /// <param name="text">要预填的文本</param>
    public void SetFindText(string text)
    {
        _findCombo.Text = text;
        AddFindHistory(text);
    }

    /// <summary>预填替换页查找框并记查找历史（ND2 setReplaceFindText）</summary>
    /// <param name="text">要预填的文本</param>
    public void SetReplaceFindText(string text)
    {
        _replaceTextBox.Text = text;
        AddFindHistory(text);
    }

    /// <summary>预填目录查找框并记查找历史（ND2 setDirFindText）</summary>
    /// <param name="text">要预填的文本</param>
    public void SetDirFindText(string text)
    {
        _dirFindWhat.Text = text;
        AddFindHistory(text);
    }

    /// <summary>预填标记框并记查找历史（ND2 setMarkFindText）</summary>
    /// <param name="text">要预填的文本</param>
    public void SetMarkFindText(string text)
    {
        _markTextBox.Text = text;
        AddFindHistory(text);
    }

    /// <summary>设置查找页「反向查找」勾选（ND2 setFindBackward，findwin.cpp:1100-1106）</summary>
    /// <param name="isBackward">是否勾选</param>
    public void SetFindBackward(bool isBackward)
    {
        if (_findBackwardBox.IsChecked != isBackward) _findBackwardBox.IsChecked = isBackward;
    }

    // ==================== 参数读取（findwin.cpp:392-648） ====================

    /// <summary>
    /// 从当前页的控件读取全部参数到成员变量（findwin.cpp:392-648 updateParameterFromUI）：
    /// 任一参数变化都把 m_isFindFirst 置真；末尾按页计算 m_forward / m_isReverseFind 方向。
    /// </summary>
    private void UpdateParameterFromUI()
    {
        bool extend = false;
        int tab = _tabs.SelectedIndex;
        if (tab == 0)
        {
            int searchMode = 0;
            if (_findModeNormalBt.IsChecked == true) { searchMode = 1; extend = false; }
            else if (_findModeRegularBt.IsChecked == true) { searchMode = 2; extend = false; }
            else if (_findModeExtendBt.IsChecked == true) { searchMode = 1; extend = true; }
            if (_searchMode != searchMode) { _searchMode = searchMode; _isFindFirst = true; }
            if (_expr != _findCombo.Text) { _expr = _findCombo.Text; _isFindFirst = true; }
            if (_backwardDir != (_findBackwardBox.IsChecked == true)) { _backwardDir = _findBackwardBox.IsChecked == true; _isFindFirst = true; }
            if (_matchWhole != (_findMatchWholeBox.IsChecked == true)) { _matchWhole = _findMatchWholeBox.IsChecked == true; _isFindFirst = true; }
            if (_matchCase != (_findMatchCaseBox.IsChecked == true)) { _matchCase = _findMatchCaseBox.IsChecked == true; _isFindFirst = true; }
            if (_matchWrap != (_findWrapBox.IsChecked == true)) { _matchWrap = _findWrapBox.IsChecked == true; _isFindFirst = true; }
        }
        else if (tab == 1)
        {
            int searchMode = 0;
            if (_replaceModeNormalBox.IsChecked == true) { searchMode = 1; extend = false; }
            else if (_replaceModeRegularBt.IsChecked == true) { searchMode = 2; extend = false; }
            else if (_replaceModeExtendBox.IsChecked == true) { searchMode = 1; extend = true; }
            if (_searchMode != searchMode) { _searchMode = searchMode; _isFindFirst = true; }
            if (_expr != _replaceTextBox.Text) { _expr = _replaceTextBox.Text; _isFindFirst = true; }
            if (_replaceWithText != _replaceWithBox.Text) { _replaceWithText = _replaceWithBox.Text; _isFindFirst = true; }
            if (_backwardDir != (_replaceBackwardBox.IsChecked == true)) { _backwardDir = _replaceBackwardBox.IsChecked == true; _isFindFirst = true; }
            if (_matchWhole != (_replaceMatchWholeBox.IsChecked == true)) { _matchWhole = _replaceMatchWholeBox.IsChecked == true; _isFindFirst = true; }
            if (_matchCase != (_replaceMatchCaseBox.IsChecked == true)) { _matchCase = _replaceMatchCaseBox.IsChecked == true; _isFindFirst = true; }
            if (_matchWrap != (_replaceWrapBox.IsChecked == true)) { _matchWrap = _replaceWrapBox.IsChecked == true; _isFindFirst = true; }
        }
        else if (tab == 2)
        {
            int searchMode = 0;
            if (_dirFindModeNormalBox.IsChecked == true) { searchMode = 1; extend = false; }
            else if (_dirFindModeRegularBt.IsChecked == true) { searchMode = 2; extend = false; }
            else if (_dirFindModeExtendBox.IsChecked == true) { searchMode = 1; extend = true; }
            if (_searchMode != searchMode) { _searchMode = searchMode; _isFindFirst = true; }
            if (_expr != _dirFindWhat.Text) { _expr = _dirFindWhat.Text; _isFindFirst = true; }
            if (_replaceWithText != _dirReplaceWhat.Text) { _replaceWithText = _dirReplaceWhat.Text; _isFindFirst = true; }
            _backwardDir = false;
            if (_matchWhole != (_dirFindMatchWholeBox.IsChecked == true)) { _matchWhole = _dirFindMatchWholeBox.IsChecked == true; _isFindFirst = true; }
            if (_matchCase != (_dirFindMatchCaseBox.IsChecked == true)) { _matchCase = _dirFindMatchCaseBox.IsChecked == true; _isFindFirst = true; }
            _matchWrap = true;
        }
        else if (tab == 3)
        {
            int searchMode = 0;
            if (_markModeNormalBox.IsChecked == true) { searchMode = 1; extend = false; }
            else if (_markModeRegularBt.IsChecked == true) { searchMode = 2; extend = false; }
            else if (_markModeExtendBox.IsChecked == true) { searchMode = 1; extend = true; }
            if (_searchMode != searchMode) { _searchMode = searchMode; _isFindFirst = true; }
            if (_expr != _markTextBox.Text) { _expr = _markTextBox.Text; _isFindFirst = true; }
            _backwardDir = false;
            if (_matchWhole != (_markMatchWholeBox.IsChecked == true)) { _matchWhole = _markMatchWholeBox.IsChecked == true; _isFindFirst = true; }
            if (_matchCase != (_markMatchCaseBox.IsChecked == true)) { _matchCase = _markMatchCaseBox.IsChecked == true; _isFindFirst = true; }
            _matchWrap = true;
        }

        _re = _searchMode == 2;
        if (_cs != _matchCase) _cs = _matchCase;
        if (_wo != _matchWhole) _wo = _matchWhole;
        if (_wrap != _matchWrap) _wrap = _matchWrap;
        if (_extend != extend) { _extend = extend; _isFindFirst = true; }

        // 本来的 m_BackwardDir 只控制是否勾选反向；m_isReverseFind 只在查找页生效（findwin.cpp:640-647）
        _forward = !_backwardDir;
        if (tab == 0)
            _forward = _isReverseFind ? !_forward : _forward;
    }

    // ==================== 历史（findwin.cpp:662-768） ====================

    /// <summary>
    /// 记一条查找历史（findwin.cpp:662-719 addFindHistory）：
    /// 空串或长度 ≥120 不记；已在最前不重复；已有则删旧插新；超过 15 条丢最旧。
    /// </summary>
    /// <param name="text">查找文本</param>
    private void AddFindHistory(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length >= MaxRecordKeyLength) return;
        int index = _findHistory.IndexOf(text);
        if (index == 0) return;
        if (index == -1)
        {
            _findHistory.Insert(0, text);
        }
        else
        {
            _findHistory.RemoveAt(index);
            _findHistory.Insert(0, text);
        }
        if (_findHistory.Count >= MaxHistoryCount)
            _findHistory.RemoveAt(_findHistory.Count - 1);
    }

    /// <summary>记一条替换历史（findwin.cpp:721-768 addReplaceHistory），规则同查找历史</summary>
    /// <param name="text">替换文本</param>
    private void AddReplaceHistory(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length >= MaxRecordKeyLength) return;
        int index = _replaceHistory.IndexOf(text);
        if (index == 0) return;
        if (index == -1)
        {
            _replaceHistory.Insert(0, text);
        }
        else
        {
            _replaceHistory.RemoveAt(index);
            _replaceHistory.Insert(0, text);
        }
        if (_replaceHistory.Count >= MaxHistoryCount)
            _replaceHistory.RemoveAt(_replaceHistory.Count - 1);
    }

    // ==================== 零长匹配处理（findwin.cpp:965-1022） ====================

    /// <summary>零长匹配处理：把下次查找起点 +1，否则原地打转（findwin.cpp:968-977 dealWithZeroFound）</summary>
    private static void DealWithZeroFound(EditorControl editor)
    {
        var st = editor.LastFindState;
        if (st.TargStart == st.TargEnd) st.StartPos++;
    }

    /// <summary>光标被移动过时，把查找起点对齐到当前光标（findwin.cpp:980-989 adjustSearchStartPosChange）</summary>
    private static void AdjustSearchStartPosChange(EditorControl editor)
    {
        var st = editor.LastFindState;
        int caretPos = editor.CurrentPos;
        if (st.TargEnd != caretPos) st.StartPos = caretPos;
    }

    /// <summary>
    /// 带提示的零长匹配处理（findwin.cpp:995-1022 dealWithZeroFoundShowTip）：
    /// 每次成功查找后在状态栏报「目标在行 N 位置 x - y」；零长匹配时 startpos++ 并弹 calltip。
    /// </summary>
    /// <param name="editor">命中的编辑器</param>
    /// <param name="showTip">是否显示提示（替换链路传 false 时只做 startpos++）</param>
    private void DealWithZeroFoundShowTip(EditorControl editor, bool showTip = true)
    {
        if (!showTip)
        {
            DealWithZeroFound(editor);
            return;
        }
        var st = editor.LastFindState;
        int lineStart = editor.LineFromPosition(st.TargStart);
        int indexStart = st.TargStart - editor.LineStartPosition(lineStart);
        int lineEnd = editor.LineFromPosition(st.TargEnd);
        int indexEnd = st.TargEnd - editor.LineStartPosition(lineEnd);
        Status($"目标在行 {lineStart + 1} 位置 {indexStart} - {indexEnd}", 8000);

        if (st.TargStart == st.TargEnd)
        {
            st.StartPos++;
            editor.ShowCallTip(st.TargStart, "正则查找零长匹配");
        }
    }

    // ==================== 查找（findwin.cpp:1024-1116） ====================

    /// <summary>查找下一个/上一个的公共实现（findwin.cpp:1024-1086 dofindNext）</summary>
    private void DoFindNext()
    {
        if (_findCombo.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }

        UpdateParameterFromUI();

        var editor = AutoAdjustCurrentEditWin();

        if (_isFindFirst)
        {
            if (editor != null)
            {
                string whatFind = _findCombo.Text;
                AddFindHistory(whatFind);
                if (_extend) whatFind = SearchCondition.Unescape(whatFind);

                if (!editor.FindFirst(whatFind, _re, _cs, _wo, _wrap, _forward, FindNextType.FindNext, -1, -1, true))
                {
                    Status($"找不到字段 '{_expr}'", 8000);
                    Beep();
                    _isFindFirst = true;
                }
                else
                {
                    _isFindFirst = false;
                    DealWithZeroFoundShowTip(editor);
                }
            }
        }
        else
        {
            if (editor != null)
            {
                AdjustSearchStartPosChange(editor);
                if (!editor.FindNext())
                {
                    Status($"没有更多的字段 '{_expr}'", 8000);
                    _isFindFirst = true;
                    Beep();
                }
                else
                {
                    DealWithZeroFoundShowTip(editor);
                }
            }
        }
    }

    /// <summary>「查找下一个(F3)」按钮（findwin.cpp:1089-1098 slot_findNext）</summary>
    private void SlotFindNext()
    {
        if (_isReverseFind)
        {
            _isReverseFind = false;
            _isFindFirst = true;
        }
        DoFindNext();
    }

    /// <summary>「查找上一个(F4)」按钮（findwin.cpp:1108-1116 slot_findPrev）</summary>
    private void SlotFindPrev()
    {
        if (!_isReverseFind)
        {
            _isReverseFind = true;
            _isFindFirst = true;
        }
        DoFindNext();
    }

    /// <summary>外部（F3）调用的查找下一个（ND2 findNext，findwin.cpp:955-958）</summary>
    public void FindNext() => SlotFindNext();

    /// <summary>外部（F4）调用的查找上一个（ND2 findPrev，findwin.cpp:960-963）</summary>
    public void FindPrev() => SlotFindPrev();

    /// <summary>菜单「在当前文件中查找」：走 findAllInOpenDoc(当前下标)（ND2 slot_findAllInCurDoc，findwin.cpp:1705-1715）</summary>
    public void RunFindAllInCurrentDoc() => SlotFindAllInCurDoc();

    /// <summary>菜单「查找所有打开文件」：走 findAllInOpenDoc(-1)（ND2 slot_findAllInOpenDoc，findwin.cpp:1806-1809）</summary>
    public void RunFindAllInOpenDoc() => SlotFindAllInOpenDoc();

    /// <summary>菜单「提取正则结果到剪切板」（ND2 on_copyReFindResult，findwin.cpp:3149-3165）</summary>
    public void RunCopyRegexResult() => OnCopyReFindResult();

    /// <summary>菜单「计数(T)」：走计数槽（ND2 countBt → slot_findCount，findwin.cpp:1120-1195）</summary>
    public void RunFindCount() => SlotFindCount();

    /// <summary>
    /// 查找计数（findwin.cpp:1120-1195 slot_findCount）：
    /// 只读拦截 → 从 0 行 0 列开始不回环地数一遍 → 恢复光标与首可见行 → 状态栏报「计数 N 次匹配 'expr'」。
    /// </summary>
    private void SlotFindCount()
    {
        if (_findCombo.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }

        var editor = AutoAdjustCurrentEditWin();
        if (editor == null)
        {
            Status("当前模式下的文档不允许该操作！", 8000);
            Beep();
            return;
        }
        if (editor.ReadOnly)
        {
            Status("当前只读显示文件不允许该操作！", 8000);
            Beep();
            return;
        }

        UpdateParameterFromUI();

        int srcPosition = editor.CurrentPos;
        int firstDisLineNum = editor.FirstVisibleLine;

        int countNums = 0;
        string whatFind = _findCombo.Text;
        if (_extend) whatFind = SearchCondition.Unescape(whatFind);

        // forward 必须是 true、wrap 必须是 false；从 0 行 0 列开始（findwin.cpp:1158）
        if (!editor.FindFirst(whatFind, _re, _cs, _wo, false, true, FindNextType.FindNext, 0, 0, false))
        {
            Status($"计数 {countNums} 次匹配 '{_expr}'", 8000);
            Beep();
            _isFindFirst = true;
            return;
        }
        DealWithZeroFound(editor);
        ++countNums;
        while (editor.FindNext())
        {
            ++countNums;
            DealWithZeroFound(editor);
        }

        editor.GotoPos(srcPosition);
        editor.SetFirstVisibleLine(firstDisLineNum);
        _isFindFirst = true;
        Status($"计数 {countNums} 次匹配 '{_expr}'", 8000);
    }

    // ==================== 命中记录收集（findwin.cpp:1198-1278） ====================

    /// <summary>
    /// 把当前 FindState 的命中记进 results（findwin.cpp:1216-1278 addCurFindRecord）。
    /// isMark=true 只记 pos/end/lineNum；否则补行首位置与整行内容（空行长度 &lt;=0 时不记）；
    /// getResult=true 且命中非零长时把命中文本作为返回值（提取正则结果用）。
    /// </summary>
    /// <param name="editor">命中的编辑器</param>
    /// <param name="results">结果集</param>
    /// <param name="isMark">是否标记路径（不取行内容）</param>
    /// <param name="getResult">是否取命中文本</param>
    /// <returns>命中文本（getResult 为真且非零长）；否则空串</returns>
    private static string AddCurFindRecord(EditorControl editor, FindRecords results, bool isMark = false, bool getResult = false)
    {
        var st = editor.LastFindState;
        var record = new FindRecord
        {
            Pos = st.TargStart,
            End = st.TargEnd,
            LineNum = st.LineNum,
        };
        string ret = string.Empty;

        if (!isMark)
        {
            // 静默查找时 doFind 不记行号（-1），这里手动补
            if (record.LineNum == -1)
                record.LineNum = editor.LineFromPosition(record.Pos);
            record.LineStartPos = editor.LineStartPosition(record.LineNum);
            int lineLen = editor.LineLengthRaw(record.LineNum);
            if (lineLen <= 0)
                return ret;   // ND2：lineLens <= 0 直接 return，不记这条

            record.LineContents = editor.GetLineTextTrimmed(record.LineNum);

            if (getResult && st.TargEnd - st.TargStart > 0)
                ret = editor.GetRangeText(st.TargStart, st.TargEnd);
        }

        results.Records.Add(record);
        return ret;
    }

    // ==================== 批量后台查找/替换/标记（findwin.cpp:1281-1562） ====================

    /// <summary>
    /// 后台批量查找（findwin.cpp:1281-1365 findAtBack）：
    /// 当前文档只读直接拒绝；把全文按 UTF-8 字节逐个关键词数不重叠出现次数，区分大小写。
    /// </summary>
    /// <param name="keyword">关键词表</param>
    /// <returns>总出现次数</returns>
    public int FindAtBack(IReadOnlyList<string> keyword)
    {
        if (keyword.Count == 0) return 0;

        var editor = AutoAdjustCurrentEditWin();
        if (editor != null && editor.ReadOnly)
        {
            Status("当前只读文档不允许执行替换操作！", 8000);
            Beep();
            return 0;
        }

        _isStatic = true;
        int times = 0;
        string text = editor?.GetContent() ?? string.Empty;
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        foreach (var kw in keyword)
        {
            byte[] findBytes = System.Text.Encoding.UTF8.GetBytes(kw);
            int keyLens = findBytes.Length;
            if (keyLens == 0) continue;   // 空关键词防死循环（ND2 由表格过滤保证非空）
            int index = 0;
            while (true)
            {
                index = IndexOfBytes(bytes, findBytes, index);
                if (index == -1) break;
                ++times;
                index += keyLens;
            }
        }
        _isStatic = false;
        return times;
    }

    /// <summary>UTF-8 字节数组里找子串（QByteArray::indexOf 的等价物）</summary>
    private static int IndexOfBytes(byte[] haystack, byte[] needle, int start)
    {
        if (needle.Length == 0) return start <= haystack.Length ? start : -1;
        int limit = haystack.Length - needle.Length;
        for (int i = Math.Max(0, start); i <= limit; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { ok = false; break; }
            }
            if (ok) return i;
        }
        return -1;
    }

    /// <summary>
    /// 后台批量替换（findwin.cpp:1368-1448 replaceAtBack）：
    /// 只读拒绝；按顺序在内存里对全文做字面 Replace，然后一次性 SCI_REPLACETARGET 写回（一个撤销组）。
    /// 返回值恒为 0（ND2 里 times 从未自增，状态栏报的是词对数）。
    /// </summary>
    /// <param name="keyword">查找词表</param>
    /// <param name="replace">替换词表（与 keyword 等长）</param>
    /// <returns>恒 0（同 ND2）</returns>
    public int ReplaceAtBack(IReadOnlyList<string> keyword, IReadOnlyList<string> replace)
    {
        if (keyword.Count == 0) return 0;

        var editor = AutoAdjustCurrentEditWin();
        if (editor == null) return 0;
        if (editor.ReadOnly)
        {
            Status("当前只读文档不允许执行替换操作！", 8000);
            Beep();
            return 0;
        }

        _isStatic = true;
        string text = editor.GetContent();
        for (int i = 0; i < keyword.Count; i++)
            text = text.Replace(keyword[i], replace[i]);
        // 一次性整体替换（SCI_SETTARGETRANGE(0, len) + SCI_REPLACETARGET），包一个撤销组
        editor.ReplaceWholeText(text);
        _isStatic = false;
        return 0;
    }

    /// <summary>
    /// 后台批量高亮（findwin.cpp:1451-1562 markAtBack）：
    /// 只读拒绝；按 UTF-8 字节找每个关键词的全部不重叠位置，用当前标记色 indicator 填充。
    /// </summary>
    /// <param name="keyword">关键词表</param>
    /// <returns>填上的命中总数</returns>
    public int MarkAtBack(IReadOnlyList<string> keyword)
    {
        if (keyword.Count == 0) return 0;

        var editor = AutoAdjustCurrentEditWin();
        if (editor == null) return 0;
        if (editor.ReadOnly)
        {
            Status("当前只读文档不允许执行替换操作！", 8000);
            Beep();
            return 0;
        }

        _isStatic = true;
        int times = 0;
        string text = editor.GetContent();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);

        // 字节偏移 → 托管字符位置的换算：逐段映射，避免每个命中都 O(n) 扫全文
        // （ND2 直接拿字节偏移调 SCI_INDICATORFILLRANGE，因为它的 Scintilla 就是 UTF-8 字节口径；
        //   本项目托管 Scintilla 用 UTF-16 码元位，这里做等价换算）
        var positions = new List<(int Start, int End)>();
        foreach (var kw in keyword)
        {
            byte[] findBytes = System.Text.Encoding.UTF8.GetBytes(kw);
            int keyLens = findBytes.Length;
            if (keyLens == 0) continue;
            int index = 0;
            while (true)
            {
                index = IndexOfBytes(bytes, findBytes, index);
                if (index == -1) break;
                ++times;
                int charStart = ByteIndexToCharIndex(bytes, index);
                int charEnd = ByteIndexToCharIndex(bytes, index + keyLens);
                positions.Add((charStart, charEnd));
                index += keyLens;
            }
        }

        // 结果高亮：ND2 用 CCNotePad::s_curMarkColorId，这里用宿主当前色槽
        editor.FillMarkRanges(_host.CurrentMarkSlot, positions);
        _isStatic = false;
        return times;
    }

    /// <summary>UTF-8 字节偏移 → UTF-16 字符下标（文档字节来自同一字符串的 UTF-8 编码）</summary>
    private static int ByteIndexToCharIndex(byte[] utf8, int byteIndex)
    {
        int charIndex = 0, b = 0;
        while (b < byteIndex && b < utf8.Length)
        {
            byte lead = utf8[b];
            int size = lead < 0x80 ? 1 : lead < 0xE0 ? 2 : lead < 0xF0 ? 3 : 4;
            b += size;
            charIndex += size >= 4 ? 2 : 1;
        }
        return charIndex;
    }

    // ==================== 查找全部（findwin.cpp:1564-1804） ====================

    /// <summary>
    /// 当前文件查找全部并可选提取正则结果（findwin.cpp:1564-1703 findAllInCurDoc）。
    /// 注意：ND2 的「在当前文件中查找」按钮实际走 <see cref="SlotFindAllInCurDoc"/> → findAllInOpenDoc(index)，
    /// 只有「提取正则结果」直接调本方法取 reResult。
    /// </summary>
    /// <param name="reResult">非空且为「查找」页正则模式时，把每处命中文本追加进来</param>
    /// <returns>命中总数</returns>
    private int FindAllInCurDoc(List<string>? reResult = null)
    {
        if (_findCombo.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return 0;
        }

        var editor = AutoAdjustCurrentEditWin();
        if (editor == null)
        {
            if (!_isStatic)
            {
                Status("当前模式下的文档不允许该操作！", 8000);
                Beep();
            }
            return 0;
        }
        if (editor.ReadOnly)
        {
            if (!_isStatic) Status("当前只读显示文件不允许该操作！", 8000);
            Beep();
            return 0;
        }

        string resultDestStr;
        int askAbortTimes = 0;
        var results = new FindRecords { Editor = editor, FindFilePath = _host.CurrentFindDocumentPath };

        UpdateParameterFromUI();

        bool isNeedResult = _re && reResult != null;
        int srcPosition = editor.CurrentPos;
        int firstDisLineNum = editor.FirstVisibleLine;

        int findNums = 0;
        string whatFind = _findCombo.Text;
        results.FindText = whatFind;
        if (_extend) whatFind = SearchCondition.Unescape(whatFind);

        if (!editor.FindFirst(whatFind, _re, _cs, _wo, false, true, FindNextType.FindNext, 0, 0))
        {
            Status($"找不到字段 '{_expr}'", 8000);
            if (!_isStatic)
            {
                Beep();
                _host.ShowFindResult(new List<FindRecords> { results }, 0, whatFind);
            }
            _isFindFirst = true;
            return 0;
        }
        DealWithZeroFound(editor);

        resultDestStr = AddCurFindRecord(editor, results, false, isNeedResult);
        if (isNeedResult) reResult!.Add(resultDestStr);
        ++findNums;

        while (editor.FindNext())
        {
            resultDestStr = AddCurFindRecord(editor, results, false, isNeedResult);
            ++findNums;
            if (isNeedResult) reResult!.Add(resultDestStr);
            DealWithZeroFound(editor);

            // 2000 和 4000 时各询问一次，避免查询结果过大（findwin.cpp:1660-1669）
            if ((askAbortTimes == 0 && findNums > 2000) || (askAbortTimes == 1 && findNums > 4000))
            {
                bool cont = MessageBox.Show(this,
                    $"查找结果已经有 {findNums} 处在 1 个文件中，结果太多会比较慢，是否继续查找？",
                    "是否继续查找？", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                if (!cont) break;
                ++askAbortTimes;
            }
        }

        editor.GotoPos(srcPosition);
        editor.SetFirstVisibleLine(firstDisLineNum);
        _isFindFirst = true;

        if (!isNeedResult)
            Status($"查找完成，一共 {findNums} 处发现。", 10000);
        else
            Status($"查找完成，一共 {findNums} 处发现，目标结果字段已经提取到剪切板。", 10000);

        return findNums;
    }

    /// <summary>「在当前文件中查找」按钮（findwin.cpp:1705-1715 slot_findAllInCurDoc）</summary>
    private void SlotFindAllInCurDoc()
    {
        int index = _host.CurrentFindDocumentIndex;
        if (index >= 0) FindAllInOpenDoc(index);
    }

    /// <summary>「查找所有打开文件」按钮（findwin.cpp:1806-1809 slot_findAllInOpenDoc）</summary>
    private void SlotFindAllInOpenDoc() => FindAllInOpenDoc(-1);

    /// <summary>
    /// 在已打开文档里查找全部（findwin.cpp:1717-1804 findAllInOpenDoc）：
    /// index=-1 查全部打开文档，否则只查那一个；只读文档跳过；结果交给结果窗。
    /// </summary>
    /// <param name="index">只查的文档下标；-1 表示全部</param>
    private void FindAllInOpenDoc(int index)
    {
        if (_findCombo.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }

        string originWhatFine = _findCombo.Text;
        string whatFind = originWhatFine;
        if (_extend) whatFind = SearchCondition.Unescape(whatFind);

        int replaceNums = 0;
        var allOpenFileRecord = new List<FindRecords>();
        var docs = _host.FindDocuments;
        for (int i = 0; i < docs.Count; ++i)
        {
            if (index != -1 && i != index) continue;
            var (doc, editor) = docs[i];
            if (editor == null) continue;
            if (editor.ReadOnly) continue;

            var results = new FindRecords
            {
                Editor = editor,
                FindFilePath = doc.FilePath,
                FindText = originWhatFine,
            };

            UpdateParameterFromUI();

            if (!editor.FindFirst(whatFind, _re, _cs, _wo, false, true, FindNextType.FindNext, 0, 0))
                continue;
            DealWithZeroFound(editor);
            AddCurFindRecord(editor, results);
            ++replaceNums;

            while (editor.FindNext())
            {
                AddCurFindRecord(editor, results);
                ++replaceNums;
                DealWithZeroFound(editor);
            }
            allOpenFileRecord.Add(results);
        }

        _isFindFirst = true;
        Status($"查找完成，一共 {replaceNums} 处发现。", 10000);
        _host.ShowFindResult(allOpenFileRecord, replaceNums, whatFind);
    }

    // ==================== 替换（findwin.cpp:1894-2453） ====================

    /// <summary>替换链路的查找下一处（findwin.cpp:1894-1953 replaceFindNext）</summary>
    /// <param name="editor">目标编辑器</param>
    /// <param name="showZeroFindTip">零长匹配时是否显示提示</param>
    /// <returns>是否找到</returns>
    private bool ReplaceFindNext(EditorControl? editor, bool showZeroFindTip)
    {
        _isFound = false;

        if (_isFindFirst)
        {
            if (editor != null)
            {
                string whatFind = _replaceTextBox.Text;
                AddFindHistory(whatFind);
                string replaceWith = _replaceWithBox.Text;
                AddReplaceHistory(replaceWith);
                if (_extend) whatFind = SearchCondition.Unescape(whatFind);

                if (!editor.FindFirst(whatFind, _re, _cs, _wo, _wrap, _forward, FindNextType.ReplaceNext))
                {
                    Status($"找不到字段 '{_expr}'", 8000);
                    Beep();
                    _isFindFirst = true;
                }
                else
                {
                    _isFound = true;
                    _isFindFirst = false;
                    DealWithZeroFoundShowTip(editor, showZeroFindTip);
                }
            }
        }
        else
        {
            if (editor != null)
            {
                AdjustSearchStartPosChange(editor);
                if (!editor.FindNext())
                {
                    Status($"没有更多的字段 '{_expr}'", 8000);
                    _isFindFirst = true;
                    Beep();
                }
                else
                {
                    _isFound = true;
                    DealWithZeroFoundShowTip(editor, showZeroFindTip);
                }
            }
        }
        return _isFound;
    }

    /// <summary>「查找下一个」按钮（替换页）（findwin.cpp:1955-1971 slot_replaceFindNext）</summary>
    private void SlotReplaceFindNext()
    {
        if (_replaceTextBox.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }
        UpdateParameterFromUI();
        var editor = AutoAdjustCurrentEditWin();
        ReplaceFindNext(editor, true);
    }

    /// <summary>替换当前命中处（findwin.cpp:1974-2045 replace）</summary>
    /// <param name="editor">目标编辑器</param>
    /// <returns>是否还可以继续替换</returns>
    private bool Replace(EditorControl editor)
    {
        if (_isFindFirst)
        {
            ReplaceFindNext(editor, false);
            if (!_isFound) return false;
        }

        string findText = _replaceTextBox.Text;
        string replaceText = _replaceWithBox.Text;
        if (_extend)
        {
            findText = SearchCondition.Unescape(findText);
            replaceText = SearchCondition.Unescape(replaceText);
        }

        if (_isFound && editor.HasSelectedText)
        {
            if (_searchMode == 1 &&
                string.Equals(editor.SelectedTextNow, findText,
                    _cs ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            {
                editor.ReplaceSelectionByFind(replaceText);
                return ReplaceFindNext(editor, false);
            }
            else if (_searchMode == 2)
            {
                if (_isFound)
                {
                    editor.ReplaceSelectionByFind(replaceText);
                    return ReplaceFindNext(editor, false);
                }
                else
                {
                    Status($"没有更多替换文本 '{_expr}'", 8000);
                    Beep();
                    return false;
                }
            }
            else
            {
                Status($"没有更多替换文本 '{_expr}'", 8000);
                Beep();
                return false;
            }
        }
        else if (_isFound && _searchMode == 2)
        {
            // 正则零长命中：选不中内容但替换点仍在选区，替换后 startpos +1 再找下一处
            editor.ReplaceSelectionByFind(replaceText);
            DealWithZeroFound(editor);
            return ReplaceFindNext(editor, false);
        }

        return ReplaceFindNext(editor, false);
    }

    /// <summary>「替换」按钮（findwin.cpp:2048-2081 slot_replace）</summary>
    private void SlotReplace()
    {
        if (_replaceTextBox.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }

        var editor = AutoAdjustCurrentEditWin();
        if (editor != null)
        {
            if (editor.ReadOnly)
            {
                Status("当前只读文档不允许执行替换操作！", 8000);
                Beep();
                return;
            }
            UpdateParameterFromUI();
            Replace(editor);
        }
        else
        {
            Status("当前模式的文档不允许执行替换操作！", 8000);
            Beep();
        }
    }

    /// <summary>查找页「正则」单选切换（findwin.cpp:2083-2098）：正则时禁用反向与全词并取消勾选</summary>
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

    /// <summary>替换页「正则」单选切换（findwin.cpp:2100-2115）：同上</summary>
    private void SlotReplaceModeRegularBtChange(bool isChecked)
    {
        if (isChecked)
        {
            _replaceBackwardBox.IsEnabled = false;
            _replaceBackwardBox.IsChecked = false;
            _replaceMatchWholeBox.IsEnabled = false;
            _replaceMatchWholeBox.IsChecked = false;
        }
        else
        {
            _replaceBackwardBox.IsEnabled = true;
            _replaceMatchWholeBox.IsEnabled = true;
        }
        _isFindFirst = true;
    }

    /// <summary>
    /// 整篇替换（findwin.cpp:2241-2322 doReplaceAll）：
    /// 按 [startRange, endRange] 循环 SearchInTarget → 替换 → 修正区间偏移；整批包撤销组；恢复光标与首可见行。
    /// </summary>
    /// <param name="editor">目标编辑器</param>
    /// <param name="whatFind">查找文本（已做扩展还原）</param>
    /// <param name="replaceText">替换文本（已做扩展还原）</param>
    /// <param name="isCombineUndo">是否包成一个撤销单元</param>
    /// <returns>替换处数</returns>
    private int DoReplaceAll(EditorControl editor, string whatFind, string replaceText, bool isCombineUndo = true)
    {
        int replaceNums = 0;
        int srcPosition = editor.CurrentPos;
        int firstDisLineNum = editor.FirstVisibleLine;

        if (isCombineUndo) editor.BeginEditGroup();

        int flags = EditorControl.BuildSearchFlags(_re, _cs, _wo, FindNextType.ReplaceNext);
        editor.SetSearchFlags(flags);

        int targetStart = 0;
        int targetEnd = 0;
        long startRange = 0;
        long endRange = editor.TextLengthNow;

        while (targetStart >= 0)
        {
            targetStart = editor.SearchInTarget(whatFind, (int)startRange, (int)endRange);
            if (targetStart == -1 || targetStart == -2) break;

            targetEnd = editor.TargetEndNow;
            if (targetEnd > endRange) break;

            long foundTextLen = targetEnd - targetStart;
            long replacedLength = _re
                ? editor.ReplaceTargetRe(replaceText)
                : editor.ReplaceTarget(replaceText);
            long replaceDelta = replacedLength - foundTextLen;

            ++replaceNums;

            if (targetStart + foundTextLen == endRange) break;

            startRange = targetStart + foundTextLen + replaceDelta;
            endRange += replaceDelta;
        }

        if (isCombineUndo) editor.EndEditGroup();

        editor.GotoPos(srcPosition);
        editor.SetFirstVisibleLine(firstDisLineNum);
        return replaceNums;
    }

    /// <summary>当前文件全部替换（findwin.cpp:2324-2370 replaceAll）</summary>
    /// <returns>替换处数</returns>
    private int ReplaceAll()
    {
        if (_replaceTextBox.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            return 0;
        }

        if (!_isStatic &&
            MessageBox.Show(this, "是否确认在当前打开的文档中替换？", "在当前文件中替换所有",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return 0;

        var editor = AutoAdjustCurrentEditWin();
        if (editor == null)
        {
            Status("当前模式的文档不允许执行替换操作！", 8000);
            Beep();
            return 0;
        }
        if (editor.ReadOnly)
        {
            Status("当前只读文档不允许执行替换操作！", 8000);
            Beep();
            return 0;
        }
        UpdateParameterFromUI();

        string whatFind = _replaceTextBox.Text;
        string replaceText = _replaceWithBox.Text;
        if (_extend)
        {
            whatFind = SearchCondition.Unescape(whatFind);
            replaceText = SearchCondition.Unescape(replaceText);
        }

        int replaceNums = DoReplaceAll(editor, whatFind, replaceText);
        _isFindFirst = true;
        Status($"替换完成，一共 {replaceNums} 处替换！", 10000);
        return replaceNums;
    }

    /// <summary>「在当前文件中替换」按钮（findwin.cpp:2374-2377 slot_replaceAll）</summary>
    private void SlotReplaceAll() => ReplaceAll();

    /// <summary>「替换所有打开的文档」按钮（findwin.cpp:2379-2453 slot_replaceAllInOpenDoc）</summary>
    private void SlotReplaceAllInOpenDoc()
    {
        if (_replaceTextBox.Text.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }

        if (MessageBox.Show(this, "是否确认在所有打开的文档中替换？", "替换所有打开的文档",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        UpdateParameterFromUI();

        int replaceNums = 0;
        string whatFind = _replaceTextBox.Text;
        string whatReplace = _replaceWithText;
        if (_extend)
        {
            whatFind = SearchCondition.Unescape(whatFind);
            whatReplace = SearchCondition.Unescape(whatReplace);
        }

        foreach (var (_, editor) in _host.FindDocuments)
        {
            if (editor == null) continue;
            if (editor.ReadOnly) continue;   // 只读的文档不能替换
            replaceNums += DoReplaceAll(editor, whatFind, whatReplace);
        }

        _isFindFirst = true;
        Status($"在打开的文档中替换：{replaceNums} 处已经被替换。", 10000);
    }

    // ==================== 标记（findwin.cpp:2455-2593, 3167-3180） ====================

    /// <summary>
    /// 标记全部匹配（findwin.cpp:2455-2561 markAll）：
    /// 只读不拦（ND2 没检查）；空词报「标记字段为空！」；首处零长直接拒绝「不能标记文本」；
    /// 记录全部命中 → 用当前色槽 indicator 填充 → 写标记记录 → 可选把行号塞进 outLineNum → 恢复光标。
    /// </summary>
    /// <param name="outLineNum">非空时收集命中所在行号（标记加书签用）</param>
    /// <returns>标记处数</returns>
    private int MarkAll(HashSet<int>? outLineNum = null)
    {
        if (_markTextBox.Text.Length == 0)
        {
            Status("标记字段为空！", 8000);
            Beep();
            return 0;
        }

        var editor = AutoAdjustCurrentEditWin();
        if (editor == null)
        {
            Status("当前模式的文档不允许执行标记操作！", 8000);
            Beep();
            return 0;
        }

        int slot = _host.CurrentMarkSlot;
        var results = new FindRecords
        {
            Editor = editor,
            HighlightColor = EditorControl.MarkIndicatorFromSlot(slot),
            FindFilePath = _host.CurrentFindDocumentPath,
        };

        UpdateParameterFromUI();

        int replaceNums = 0;
        string whatMark = _markTextBox.Text;
        results.FindText = whatMark;
        if (_extend) whatMark = SearchCondition.Unescape(whatMark);

        int srcPosition = editor.CurrentPos;
        int firstDisLineNum = editor.FirstVisibleLine;

        if (!editor.FindFirst(whatMark, _re, _cs, _wo, false, true, FindNextType.FindNext, 0, 0))
        {
            Status($"找不到字段 '{_expr}'", 8000);
            // ND2 这里注释掉了 beep
            return 0;
        }
        else
        {
            var st = editor.LastFindState;
            if (st.TargStart == st.TargEnd)
            {
                Status($"不能标记文本 ‘{_expr}’", 8000);
                Beep();
                return 0;
            }
        }

        AddCurFindRecord(editor, results, true);
        ++replaceNums;

        while (editor.FindNext())
        {
            // ND2 没做零长保护；这里遇到后续零长匹配直接收手，避免死循环
            var st = editor.LastFindState;
            if (st.TargStart == st.TargEnd) break;
            AddCurFindRecord(editor, results, true);
            ++replaceNums;
        }

        // 把结果高亮起来（findwin.cpp:2520-2537）：零长不画；行号可选收集
        var ranges = new List<(int Start, int End)>();
        foreach (var rs in results.Records)
        {
            int foundTextLen = rs.End - rs.Pos;
            if (foundTextLen > 0) ranges.Add((rs.Pos, rs.End));
            if (outLineNum != null) outLineNum.Add(rs.LineNum);
        }
        editor.FillMarkRanges(slot, ranges);

        if (results.Records.Count > 0)
            editor.AddMarkRecord(results.FindText, slot, ranges);

        editor.GotoPos(srcPosition);
        editor.SetFirstVisibleLine(firstDisLineNum);

        _isFindFirst = true;
        Status($"标记完成，一共 {replaceNums} 处发现！", 10000);
        return replaceNums;
    }

    /// <summary>「全部标记」按钮（findwin.cpp:2563-2566 slot_markAll）</summary>
    private void SlotMarkAll() => MarkAll();

    /// <summary>「清除」按钮（findwin.cpp:2569-2583 slot_clearMark）：清掉当前标记框里那个词的标记</summary>
    private void SlotClearMark()
    {
        if (_markTextBox.Text.Length == 0)
        {
            Status("标记字段为空！", 8000);
            Beep();
            return;
        }
        _host.ClearHighlightWord(_markTextBox.Text);
    }

    /// <summary>「清除全部标记」按钮（findwin.cpp:2586-2593 slot_clearAllMark）</summary>
    private void SlotClearAllMark() => _host.ClearAllMarks();

    /// <summary>
    /// F8 单词高亮（findwin.cpp:296-305 markAllWord）：
    /// 标记框设为该词、切到标记页、取消全词、勾上区分大小写，然后 MarkAll。
    /// </summary>
    /// <param name="word">要高亮的词</param>
    /// <returns>标记处数</returns>
    public int MarkAllWord(string word)
    {
        _markTextBox.Text = word;
        _tabs.SelectedIndex = 3;
        _markMatchWholeBox.IsChecked = false;
        _markMatchCaseBox.IsChecked = true;
        return MarkAll();
    }

    /// <summary>
    /// 「双击/选中内容高亮」用的标记变体（ND2 新版「设置」页的可配开关）：
    /// 与 <see cref="MarkAllWord"/> 走同一条 MarkAll 通道，只是全词/大小写按设置页的开关来，
    /// 不像 F8 那样强制「区分大小写、取消全词」。
    /// </summary>
    /// <param name="word">要高亮的词</param>
    /// <param name="wholeWord">是否全词匹配</param>
    /// <param name="ignoreCase">是否忽略大小写</param>
    /// <returns>标记处数</returns>
    public int MarkAllWordEx(string word, bool wholeWord, bool ignoreCase)
    {
        _markTextBox.Text = word;
        _tabs.SelectedIndex = 3;
        _markMatchWholeBox.IsChecked = wholeWord;
        _markMatchCaseBox.IsChecked = !ignoreCase;
        return MarkAll();
    }

    /// <summary>
    /// 一次性查找（ND2 新版「设置」页的 F3/F4「跟随当前选中的文本字段」模式）：
    /// 临时把查找页签的文本与全词/大小写/方向换成参数值跑一次 F3/F4，跑完恢复用户原来的状态，
    /// 不污染查找页签（ND2 新版这些开关独立于查找页签的勾选）。
    /// </summary>
    /// <param name="what">要找的文本（取自编辑器选区）</param>
    /// <param name="wholeWord">全词匹配（设置页「全词匹配」）</param>
    /// <param name="caseSensitive">大小写敏感（设置页「大小写敏感」）</param>
    /// <param name="backward">true=查找上一个（F4）</param>
    public void RunOneShotFind(string what, bool wholeWord, bool caseSensitive, bool backward)
    {
        var oldText = _findCombo.Text;
        var oldWhole = _findMatchWholeBox.IsChecked;
        var oldCase = _findMatchCaseBox.IsChecked;
        var oldBack = _findBackwardBox.IsChecked;

        SetCurrentTab(0);
        _findCombo.Text = what;
        _findMatchWholeBox.IsChecked = wholeWord;
        _findMatchCaseBox.IsChecked = caseSensitive;
        _findBackwardBox.IsChecked = backward;
        if (backward) SlotFindPrev(); else SlotFindNext();

        _findCombo.Text = oldText;
        _findMatchWholeBox.IsChecked = oldWhole;
        _findMatchCaseBox.IsChecked = oldCase;
        _findBackwardBox.IsChecked = oldBack;
    }

    /// <summary>「标记加书签」（findwin.cpp:3167-3180 on_markAndBook）：标记全部并把命中行都加书签</summary>
    private void OnMarkAndBook()
    {
        var outLineNum = new HashSet<int>();
        MarkAll(outLineNum);

        var editor = AutoAdjustCurrentEditWin();
        editor?.BookmarkLines(outLineNum);
    }

    // ==================== 提取正则结果（findwin.cpp:3149-3165） ====================

    /// <summary>「提取正则结果到剪切板」按钮（findwin.cpp:3149-3165 on_copyReFindResult）</summary>
    private void OnCopyReFindResult()
    {
        if (_findModeRegularBt.IsChecked != true)
        {
            Status("只在正则查找模式才能使用该功能！", 10000);
            return;
        }
        var reResult = new List<string>();
        FindAllInCurDoc(reResult);
        if (reResult.Count > 0)
        {
            try { Clipboard.SetText(string.Join("\n", reResult)); } catch { }
        }
    }

    // ==================== 目录查找 / 替换（findwin.cpp:2595-3145） ====================

    /// <summary>「选择」目录按钮（findwin.cpp:2596-2613 slot_dirSelectDest）</summary>
    private void SlotDirSelectDest()
    {
        string curDirPath = _destFindDir.Text;
        if (curDirPath.Length == 0)
            curDirPath = _host.GetLastOpenDir();

        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "打开目录",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(curDirPath) ? curDirPath : string.Empty,
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            _destFindDir.Text = dlg.SelectedPath;
            _host.SetLastOpenDir(dlg.SelectedPath);
        }
    }

    /// <summary>
    /// 读取目录页的过滤配置（slot_dirFindAll / slot_dirReplaceAll 里重复的那两段解析）：
    /// 文件类型 "*.c:*.cpp:*.h" 取冒号分隔每项的第 3 个字符起（mid(2)）；跳过目录名同样按冒号切。
    /// </summary>
    private (bool filterFileType, List<string> extList, bool skipDirs, List<string> skipDirList) ParseDirFilters()
    {
        bool isfilterFileType = _dealFileType.IsChecked == true;
        var fileExtTypeList = new List<string>();
        if (isfilterFileType)
        {
            string fileExtType = _fileType.Text.Trim();
            if (fileExtType.Length == 0 || fileExtType == "*.*")
            {
                isfilterFileType = false;
            }
            else
            {
                foreach (var part in fileExtType.Split(':'))
                {
                    if (part.Length >= 3) fileExtTypeList.Add(part.Substring(2));
                }
                if (fileExtTypeList.Count == 0) isfilterFileType = false;
            }
        }

        bool isSkipDirs = _skipDir.IsChecked == true;
        var skipDirNameList = new List<string>();
        if (isSkipDirs)
        {
            string dirNames = _skipDirNames.Text.Trim();
            if (dirNames.Length == 0)
            {
                isSkipDirs = false;
            }
            else
            {
                foreach (var part in dirNames.Split(':'))
                {
                    if (part.Length > 0) skipDirNameList.Add(part);
                }
                if (skipDirNameList.Count == 0) isSkipDirs = false;
            }
        }
        return (isfilterFileType, fileExtTypeList, isSkipDirs, skipDirNameList);
    }

    /// <summary>读取「跳过超过大小的文件」阈值：勾选则 N MB → 字节，不勾则 0</summary>
    private int GetSkipMaxSize()
    {
        if (_skipFileMaxSize.IsChecked != true) return 0;
        if (!int.TryParse(_maxFileSizeSpinBox.Text.Trim(), out int mb)) mb = 20;
        mb = Math.Clamp(mb, 1, 30);
        return mb * 1024 * 1024;
    }

    /// <summary>
    /// 目录中查找全部（findwin.cpp:2917-3038 slot_dirFindAll）：
    /// 校验目录与关键字 → 解析过滤配置 → 遍历目录（walkDirfile）逐文件查 → 结果交给结果窗。
    /// </summary>
    private void SlotDirFindAll()
    {
        string dirPath = _destFindDir.Text.Trim();
        string whatFind = _dirFindWhat.Text;

        if (dirPath.Length == 0)
        {
            Status("请选择目标文件夹！", 8000);
            Beep();
            return;
        }
        if (whatFind.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }
        if (!Directory.Exists(dirPath))
        {
            Status($"目标文件夹 {dirPath} 不存在！", 8000);
            Beep();
            return;
        }

        var (isfilterFileType, fileExtTypeList, isSkipDirs, skipDirNameList) = ParseDirFilters();
        bool isSkipBinary = _skipBinary.IsChecked == true;
        bool isSkipHide = _skipHideFile.IsChecked == true;
        int skipMaxSize = GetSkipMaxSize();
        bool isSkipChildDir = _skipChildDirs.IsChecked == true;

        UpdateParameterFromUI();

        if (_pEditTemp == null) _pEditTemp = _host.CreateSearchEditor();

        int foundNums = 0;
        var allfileInDirRecord = new List<FindRecords>();
        int filesNum = WalkDirfile(dirPath, ref foundNums, isSkipBinary, isSkipHide, skipMaxSize,
            isfilterFileType, fileExtTypeList, isSkipDirs, skipDirNameList, isSkipChildDir,
            path => FindTextInFile(path, ref foundNums, allfileInDirRecord));

        _isFindFirst = true;
        Status($"查找完成，遍历 {filesNum} 个文件，一共 {foundNums} 处发现在 {allfileInDirRecord.Count} 个文件！");
        _host.ShowFindResult(allfileInDirRecord, foundNums, whatFind);
        AddFindHistory(whatFind);
    }

    /// <summary>
    /// 目录中替换（findwin.cpp:3041-3145 slot_dirReplaceAll）：
    /// 校验 → 确认 → 遍历目录逐文件做 doReplaceAll，改过的文件按原编码写回。
    /// </summary>
    private void SlotDirReplaceAll()
    {
        string dirPath = _destFindDir.Text;
        string whatFind = _dirFindWhat.Text;
        string dirReplaceWhat = _dirReplaceWhat.Text;

        if (dirPath.Length == 0)
        {
            Status("请选择目标文件夹！", 8000);
            Beep();
            return;
        }
        if (whatFind.Length == 0)
        {
            Status("查找字段为空", 8000);
            Beep();
            return;
        }
        if (MessageBox.Show(this,
                $"您确定替换目录文件中所有 \"{whatFind}\" 为 \"{dirReplaceWhat}\" 吗？",
                "目录全部替换", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var (isfilterFileType, fileExtTypeList, isSkipDirs, skipDirNameList) = ParseDirFilters();
        bool isSkipBinary = _skipBinary.IsChecked == true;
        bool isSkipHide = _skipHideFile.IsChecked == true;
        int skipMaxSize = GetSkipMaxSize();
        bool isSkipChildDir = _skipChildDirs.IsChecked == true;

        AddReplaceHistory(dirReplaceWhat);
        UpdateParameterFromUI();

        if (_pEditTemp == null) _pEditTemp = _host.CreateSearchEditor();

        int replaceNums = 0;
        int filesNum = WalkDirfile(dirPath, ref replaceNums, isSkipBinary, isSkipHide, skipMaxSize,
            isfilterFileType, fileExtTypeList, isSkipDirs, skipDirNameList, isSkipChildDir,
            path => ReplaceTextInFile(path, ref replaceNums), isAskAbort: false);

        _isFindFirst = true;
        Status($"替换完成，遍历 {filesNum} 个文件，一共 {replaceNums} 处替换！");
    }

    /// <summary>
    /// 读取一个文件到离屏查找编辑器（ND2 FileManager::loadFileForSearch，filemanager.cpp:640-694）：
    /// 编码检测后整篇解码，检测到乱码返回 false（ND2 existGrbledCode → 4）。
    /// 同时记下代码页/BOM 供写回用（ND2 Edit_Text_Code 属性）。
    /// </summary>
    /// <param name="filePath">文件路径</param>
    /// <returns>true 表示加载成功可查找</returns>
    private bool LoadFileForSearch(string filePath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            var (cp, bom) = EncodingService.Detect(bytes);
            var open = EncodingService.DecodeForOpen(bytes, cp, bom);
            if (open.Garbled) return false;
            _tempCodePage = open.CodePage;
            _tempBom = open.Bom;
            _pEditTemp!.LoadContent(open.Text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 在单个文件里查找（findwin.cpp:2616-2666 findTextInFile）：
    /// 加载失败跳过；收集全部命中到 allfileInDirRecord；命中返回 true。
    /// </summary>
    private bool FindTextInFile(string filePath, ref int findNums, List<FindRecords> allfileInDirRecord)
    {
        _pEditTemp!.LoadContent(string.Empty);
        if (!LoadFileForSearch(filePath)) return false;

        var results = new FindRecords
        {
            Editor = null,
            FindFilePath = filePath,
            FindText = _expr,
        };

        string whatFind = _expr;
        if (_extend) whatFind = SearchCondition.Unescape(whatFind);

        if (!_pEditTemp.FindFirst(whatFind, _re, _cs, _wo, false, _forward, FindNextType.FindNext, 0, 0, false))
            return false;
        DealWithZeroFound(_pEditTemp);

        AddCurFindRecord(_pEditTemp, results);
        ++findNums;

        while (_pEditTemp.FindNext())
        {
            AddCurFindRecord(_pEditTemp, results);
            ++findNums;
            DealWithZeroFound(_pEditTemp);
        }

        allfileInDirRecord.Add(results);
        return true;
    }

    /// <summary>
    /// 在单个文件里替换（findwin.cpp:2669-2701 replaceTextInFile）：
    /// 加载 → doReplaceAll → 有改动才按原编码写盘并通知宿主刷新标签页。
    /// </summary>
    private bool ReplaceTextInFile(string filePath, ref int replaceNums)
    {
        _pEditTemp!.LoadContent(string.Empty);
        if (!LoadFileForSearch(filePath)) return false;

        string find = _expr;
        string replace = _replaceWithText;
        if (_extend)
        {
            find = SearchCondition.Unescape(find);
            replace = SearchCondition.Unescape(replace);
        }

        int modifyTimes = DoReplaceAll(_pEditTemp, find, replace);
        if (modifyTimes > 0)
        {
            replaceNums += modifyTimes;
            // 如果进行过替换，则必须要保存一下；否则不能保存，不然文件被修改（ND2 注释原话）
            _host.SaveReplacedFile(filePath, _pEditTemp.GetContent(), _tempCodePage, _tempBom);
        }
        return true;
    }

    /// <summary>
    /// 目录遍历（findwin.cpp:2710-2913 walkDirfile）：
    /// 队列式非递归遍历；子目录处理、隐藏/二进制/大小/后缀/目录名过滤、进度窗与取消、
    /// 命中跨 100 文件/1000 处、8000 处两道门槛时弹「是否继续查找？」。
    /// </summary>
    /// <param name="path">起始目录</param>
    /// <param name="foundTimes">累计命中/替换次数（引用传递）</param>
    /// <param name="isSkipBinary">跳过二进制后缀</param>
    /// <param name="isSkipHide">跳过隐藏文件/目录</param>
    /// <param name="skipMaxSize">单文件大小上限（字节；0=不限）</param>
    /// <param name="isfilterFileType">是否按后缀白名单过滤</param>
    /// <param name="fileExtType">后缀白名单（不带点）</param>
    /// <param name="isSkipDir">是否跳过指定目录名</param>
    /// <param name="skipDirNames">要跳过的目录名（区分大小写精确匹配）</param>
    /// <param name="isSkipChildDirs">是否跳过子目录</param>
    /// <param name="foundCallBack">单文件回调：返回 true 表示命中</param>
    /// <param name="isAskAbort">是否启用两道「是否继续查找」询问（替换时为 false）</param>
    /// <returns>遍历到的文件总数</returns>
    private int WalkDirfile(string path, ref int foundTimes, bool isSkipBinary, bool isSkipHide,
        int skipMaxSize, bool isfilterFileType, List<string> fileExtType, bool isSkipDir,
        List<string> skipDirNames, bool isSkipChildDirs, Func<string, bool> foundCallBack, bool isAskAbort = true)
    {
        var dirsList = new List<string> { path };
        int fileNums = 0;
        int hitFileNums = 0;

        _progress = new ProgressWindow("load dir file in progress\n, please wait ...") { Owner = this };
        _progress.Show();

        int dirNums = 0;
        bool firstChildDirs = true;
        int totalStep = 0;
        bool canAbort = true;
        bool canAbortSecond = true;
        if (!isAskAbort)
        {
            canAbort = false;
            canAbortSecond = false;
        }

        try
        {
            while (dirsList.Count > 0)
            {
                string curDir = dirsList[0];
                dirsList.RemoveAt(0);

                if (!isSkipChildDirs)
                {
                    // 添加子目录（ND2 dirfilter: Dirs|NoDotAndDotDot|NoSymLinks，跳过隐藏时去掉 Hidden）
                    IEnumerable<string> subDirs;
                    try { subDirs = Directory.EnumerateDirectories(curDir); }
                    catch { subDirs = Array.Empty<string>(); }

                    foreach (var sub in subDirs)
                    {
                        try
                        {
                            var attr = File.GetAttributes(sub);
                            if ((attr & FileAttributes.ReparsePoint) != 0) continue;   // NoSymLinks
                            if (isSkipHide && (attr & FileAttributes.Hidden) != 0) continue;
                        }
                        catch { continue; }

                        string name = Path.GetFileName(sub);
                        if (name.Length == 0)
                        {
                            _progress.Info($"跳过目录 {sub}");
                            continue;
                        }
                        if (isSkipDir && skipDirNames.Contains(name))
                        {
                            _progress.Info($"跳过目录 {sub}");
                            continue;
                        }
                        dirsList.Insert(0, sub);
                        dirNums++;
                        _progress.Info($"发现 {dirNums} 个目录 {sub}");
                    }

                    if (firstChildDirs)
                    {
                        totalStep = dirNums;
                        _progress.SetTotalSteps(dirNums);
                        firstChildDirs = false;
                    }
                    if (dirsList.Count < totalStep)
                    {
                        totalStep = dirsList.Count;
                        _progress.MoveStep();
                    }
                }

                // 当前目录的文件（Files|NoDotAndDotDot|NoSymLinks，跳过隐藏时去掉 Hidden）
                List<string> listFile;
                try { listFile = Directory.EnumerateFiles(curDir).ToList(); }
                catch { listFile = new List<string>(); }

                for (int i = 0; i < listFile.Count; i++)
                {
                    string namepath = listFile[i];
                    FileInfo fileInfo;
                    try { fileInfo = new FileInfo(namepath); }
                    catch { continue; }

                    if (isSkipHide && (fileInfo.Attributes & FileAttributes.Hidden) != 0) continue;
                    if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                    // 不支持所有文件，仅仅支持指定类型文件；没有后缀的一律跳过
                    if (isfilterFileType)
                    {
                        string suffix = fileInfo.Extension.TrimStart('.');
                        bool ok = suffix.Length > 0 && fileExtType.Contains(suffix);
                        if (!ok)
                        {
                            _progress.Info($"跳过类型文件 {namepath}");
                            continue;
                        }
                    }

                    // 大小过滤
                    if (skipMaxSize != 0 && fileInfo.Length > skipMaxSize) continue;

                    // 二进制过滤（ND2 DocTypeListView::isHexExt(fi.suffix())）
                    if (isSkipBinary && BinaryFileTypes.IsHexSuffix(fileInfo.Extension.TrimStart('.'))) continue;

                    if (foundCallBack(namepath)) ++hitFileNums;

                    if (i % 2 == 0)
                    {
                        if (_progress.IsCancel)
                        {
                            _progress.Info("查找取消...");
                            break;
                        }
                    }

                    if ((canAbort && (hitFileNums > 100 || foundTimes > 1000)) ||
                        (canAbortSecond && foundTimes > 8000))
                    {
                        bool cont = MessageBox.Show(this,
                            $"查找结果已经有 {foundTimes} 处在 {hitFileNums} 个文件中，结果太多会比较慢，是否继续查找？",
                            "是否继续查找？", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                        if (!cont)
                        {
                            _progress.SetCancel();
                            break;
                        }
                        else
                        {
                            if (canAbort && (hitFileNums > 100 || foundTimes > 1000)) canAbort = false;
                            if (canAbortSecond && foundTimes > 8000) canAbortSecond = false;
                        }
                    }
                }

                fileNums += listFile.Count;

                if (_progress.IsCancel) break;
            }
        }
        finally
        {
            try { _progress.Close(); } catch { }
            _progress = null;
        }

        return fileNums;
    }
}
