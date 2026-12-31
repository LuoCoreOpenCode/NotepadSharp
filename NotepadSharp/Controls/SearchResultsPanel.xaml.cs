using System.Drawing;
using System.Windows;
using System.Windows.Forms.Integration;
using NotepadSharp.Models;
using NotepadSharp.Services;
using ScintillaNET;
using ScStyle = ScintillaNET.Style;
using UserControl = System.Windows.Controls.UserControl;

namespace NotepadSharp.Controls;

/// <summary>
/// 查找结果停靠面板：对应 ND2 的 <c>FindResultWin</c> + <c>FindResultView</c>
/// （findresultwin.cpp / findresultview.cpp）。内容是一个只读 Scintilla 视图：
/// 标题行 + 每个文件一行「路径 (N 命中)」+ 每条命中一行「    行 N: 行内容」，带折叠、样式着色、
/// 关键字高亮、双击跳转与 ND2 同款右键菜单（全部折叠 / 全部展开 / 复制选择行 / 自动换行 / 清空 / 关闭）。
/// </summary>
public partial class SearchResultsPanel : UserControl
{
    // ---- Scintilla 样式号（findresultview.cpp:10-16）----
    /// <summary>标题行样式（STYLE_COLOUR_TITLE = 1）</summary>
    private const int StyleTitle = 1;
    /// <summary>文件行样式（STYLE_COLOUR_DEST_FILE = 2）</summary>
    private const int StyleDestFile = 2;
    /// <summary>关键字行号前缀样式（STYLE_COLOUR_KEYWORD_HIGH = 3）</summary>
    private const int StyleKeywordHigh = 3;
    /// <summary>关键字背景高亮样式（STYLE_COLOUR_KEYWORD_BACK_HIGH = 4）</summary>
    private const int StyleKeywordBackHigh = 4;
    /// <summary>深色主题关键字样式（STYLE_DEEP_COLOUR_KEYWORD_HIGH = 5）</summary>
    private const int StyleDeepKeywordHigh = 5;
    /// <summary>深色主题文件行样式（STYLE_DEEP_COLOUR_DEST_FILE = 6）</summary>
    private const int StyleDeepDestFile = 6;

    // ---- Scintilla 原生消息号 ----
    /// <summary>SCI_SETFOLDLEVEL</summary>
    private const int SCI_SETFOLDLEVEL = 2222;
    /// <summary>SCI_FOLDLINE</summary>
    private const int SCI_FOLDLINE = 2232;
    /// <summary>SCI_STARTSTYLING</summary>
    private const int SCI_STARTSTYLING = 2031;
    /// <summary>SCI_SETSTYLING</summary>
    private const int SCI_SETSTYLING = 2032;
    /// <summary>SCI_STYLESETEOLFILLED</summary>
    private const int SCI_STYLESETEOLFILLED = 2487;

    /// <summary>SC_FOLDLEVELBASE</summary>
    private const int SC_FOLDLEVELBASE = 0x400;
    /// <summary>SC_FOLDLEVELHEADERFLAG</summary>
    private const int SC_FOLDLEVELHEADERFLAG = 0x2000;
    /// <summary>SC_FOLDACTION_CONTRACT</summary>
    private const int SC_FOLDACTION_CONTRACT = 0;
    /// <summary>SC_FOLDACTION_EXPAND</summary>
    private const int SC_FOLDACTION_EXPAND = 1;
    /// <summary>SC_FOLDACTION_TOGGLE</summary>
    private const int SC_FOLDACTION_TOGGLE = 2;

    // 折叠 marker 槽位与掩码（与 EditorControl 同一组 Scintilla 常量）
    /// <summary>SC_MASK_FOLDERS</summary>
    private const uint SC_MASK_FOLDERS = 0xFE000000u;
    /// <summary>SC_MARKNUM_FOLDEREND</summary>
    private const int SC_MARKNUM_FOLDEREND = 25;
    /// <summary>SC_MARKNUM_FOLDEROPENMID</summary>
    private const int SC_MARKNUM_FOLDEROPENMID = 26;
    /// <summary>SC_MARKNUM_FOLDERMIDTAIL</summary>
    private const int SC_MARKNUM_FOLDERMIDTAIL = 27;
    /// <summary>SC_MARKNUM_FOLDERTAIL</summary>
    private const int SC_MARKNUM_FOLDERTAIL = 28;
    /// <summary>SC_MARKNUM_FOLDERSUB</summary>
    private const int SC_MARKNUM_FOLDERSUB = 29;
    /// <summary>SC_MARKNUM_FOLDER</summary>
    private const int SC_MARKNUM_FOLDER = 30;
    /// <summary>SC_MARKNUM_FOLDEROPEN</summary>
    private const int SC_MARKNUM_FOLDEROPEN = 31;

    /// <summary>一行结果的信息（对应 ND2 ResultLineInfo，findresultwin.h:11-16）</summary>
    private sealed class ResultLineInfo
    {
        /// <summary>层级：0=标题 1=文件行 2=命中行</summary>
        public int Level;
        /// <summary>命中起点（原文档位置）</summary>
        public int ResultPos;
        /// <summary>命中终点（原文档位置）</summary>
        public int ResultEnd;
        /// <summary>所属文件路径（仅 level 2 有意义）</summary>
        public string FilePath = string.Empty;
    }

    /// <summary>只读结果视图（Scintilla）</summary>
    private readonly Scintilla _scintilla = new();
    /// <summary>视图内查找游标（ND2 QsciDisplayWindow::m_findCurPos，qscidisplaywindow.cpp:83）</summary>
    private int _findCurPos;
    /// <summary>视图内查找小窗（ND2 QsciDisplayWindow::m_textFindWin，惰性创建）</summary>
    private Views.TextFindWindow? _textFindWin;
    /// <summary>每行对应的结果信息，双击时按行号查</summary>
    private readonly List<ResultLineInfo> _lineInfo = new();

    /// <summary>双击命中行：宿主负责打开/切到对应文档并选中 (pos, end)</summary>
    public Action<string, int, int>? LineDoubleClicked;
    /// <summary>点面板标题栏 ✕（或结果视图右键「关闭」）：宿主收起面板</summary>
    public Action? CloseRequested;

    /// <summary>
    /// 构造面板：装配 XAML、创建 Scintilla 结果视图并按 ND2 findresultview.cpp 配样式。
    /// </summary>
    public SearchResultsPanel()
    {
        InitializeComponent();
        ResultHost.Child = _scintilla;
        ConfigureView();
    }

    /// <summary>是否深色主题（对应 ND2 StyleSet::isCurrentDeepStyle）</summary>
    private static bool IsDeepStyle => ThemeService.IsDark;

    /// <summary>
    /// 按 ND2 FindResultView 构造函数（findresultview.cpp:35-110）配置结果视图：
    /// 折叠边距、只读、字号 12、各样式前景/背景、EOLFilled。
    /// </summary>
    private void ConfigureView()
    {
        var sc = _scintilla;
        // 折叠边距（MARGE_FOLDER = 1）：symbol 类型、掩码只放折叠位、宽 14
        sc.Margins[0].Width = 0;
        sc.Margins[1].Type = MarginType.Symbol;
        sc.Margins[1].Mask = SC_MASK_FOLDERS;
        sc.Margins[1].Width = 14;
        sc.Margins[1].Sensitive = true;
        for (int i = 2; i < 5; i++) sc.Margins[i].Width = 0;

        // 折叠标记（SC_MARKNUM_FOLDEROPEN 等 7 个槽位）
        sc.Markers[SC_MARKNUM_FOLDEROPEN].Symbol = MarkerSymbol.BoxMinusConnected;
        sc.Markers[SC_MARKNUM_FOLDER].Symbol = MarkerSymbol.BoxPlusConnected;
        sc.Markers[SC_MARKNUM_FOLDERSUB].Symbol = MarkerSymbol.VLine;
        sc.Markers[SC_MARKNUM_FOLDERTAIL].Symbol = MarkerSymbol.LCorner;
        sc.Markers[SC_MARKNUM_FOLDEREND].Symbol = MarkerSymbol.BoxPlusConnected;
        sc.Markers[SC_MARKNUM_FOLDEROPENMID].Symbol = MarkerSymbol.BoxMinusConnected;
        sc.Markers[SC_MARKNUM_FOLDERMIDTAIL].Symbol = MarkerSymbol.TCorner;
        sc.SetFoldFlags(FoldFlags.LineAfterContracted);
        sc.AutomaticFold = AutomaticFold.None;

        sc.CaretLineVisible = true;
        sc.WrapMode = WrapMode.None;
        sc.ReadOnly = true;

        // 基础样式：12 号 Consolas
        sc.Styles[ScStyle.Default].Font = "Consolas";
        sc.Styles[ScStyle.Default].Size = 12;

        // 样式配色（findresultview.cpp:62-104）
        var paper = IsDeepStyle ? Color.FromArgb(0x1E, 0x1E, 0x1E) : Color.White;
        sc.Styles[ScStyle.Default].BackColor = paper;
        sc.Styles[ScStyle.Default].ForeColor = IsDeepStyle ? Color.FromArgb(0xD4, 0xD4, 0xD4) : Color.Black;
        sc.Styles[ScStyle.LineNumber].BackColor = paper;
        sc.Styles[ScStyle.LineNumber].ForeColor = IsDeepStyle ? Color.FromArgb(0x85, 0x85, 0x85) : Color.FromArgb(0x80, 0x80, 0x80);

        // STYLE_COLOUR_TITLE：背景 0xffbbbb + EOLFilled
        sc.Styles[StyleTitle].BackColor = ColorFromColorRef(0xffbbbb);
        sc.DirectMessage(SCI_STYLESETEOLFILLED, (IntPtr)StyleTitle, (IntPtr)1);

        if (!IsDeepStyle)
        {
            // STYLE_COLOUR_DEST_FILE：背景 0xd5ffd5 + EOLFilled
            sc.Styles[StyleDestFile].BackColor = ColorFromColorRef(0xd5ffd5);
            sc.DirectMessage(SCI_STYLESETEOLFILLED, (IntPtr)StyleDestFile, (IntPtr)1);
            // STYLE_COLOUR_KEYWORD_HIGH：前景 0x4080ff
            sc.Styles[StyleKeywordHigh].ForeColor = ColorFromColorRef(0x4080ff);
            // STYLE_COLOUR_KEYWORD_BACK_HIGH：背景 0xbfffff
            sc.Styles[StyleKeywordBackHigh].BackColor = ColorFromColorRef(0xbfffff);
        }
        else
        {
            // 深色：STYLE_DEEP_COLOUR_DEST_FILE 前景 0x99cc99 + 字号 14
            sc.Styles[StyleDeepDestFile].BackColor = paper;
            sc.Styles[StyleDeepDestFile].ForeColor = ColorFromColorRef(0x99cc99);
            sc.Styles[StyleDeepDestFile].Size = 14;
            // STYLE_DEEP_COLOUR_KEYWORD_HIGH 前景 0x00aaff
            sc.Styles[StyleDeepKeywordHigh].ForeColor = ColorFromColorRef(0x00aaff);
            sc.Styles[StyleDeepKeywordHigh].BackColor = paper;
            // STYLE_COLOUR_KEYWORD_HIGH 前景 0x4080ff
            sc.Styles[StyleKeywordHigh].ForeColor = ColorFromColorRef(0x4080ff);
            sc.Styles[StyleKeywordHigh].BackColor = paper;
        }

        // 双击：FindResultView::mouseDoubleClickEvent（findresultview.cpp:134-144）
        sc.MouseDoubleClick += (_, _) =>
        {
            int line = sc.LineFromPosition(sc.CurrentPosition);
            OnLineDoubleClick(line);
        };
        // 右键菜单（findresultview.cpp:146-179）
        sc.ContextMenuStrip = BuildContextMenu();
    }

    /// <summary>Scintilla 的 COLORREF 整数（0x00BBGGRR）转 System.Drawing.Color</summary>
    private static Color ColorFromColorRef(int c)
        => Color.FromArgb(c & 0xFF, (c >> 8) & 0xFF, (c >> 16) & 0xFF);

    /// <summary>
    /// 结果视图右键菜单，逐项对应 FindResultView::contextUserDefineMenuEvent：
    /// 全部折叠 / 全部展开 / 分隔 / 复制选择行 / 自动换行 / 分隔 / 清空 / 关闭。
    /// </summary>
    private System.Windows.Forms.ContextMenuStrip BuildContextMenu()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        // 视图内查找（ND2 qscidisplaywindow.cpp:426 menu->addAction(tr("Find Text"), ... slot_findText())）
        menu.Items.Add("查找文本", null, (_, _) => ShowFindText());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("全部折叠", null, (_, _) => FoldAll());
        menu.Items.Add("全部展开", null, (_, _) => ExpandAll());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("复制选择行", null, (_, _) => CopySelectLine());
        menu.Items.Add("自动换行", null, (_, _) => ToggleWrap());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("清空", null, (_, _) => ClearResults());
        menu.Items.Add("关闭", null, (_, _) => CloseRequested?.Invoke());
        return menu;
    }

    /// <summary>
    /// 追加一批结果并显示面板（ND2 FindResultWin::appendResultsToShow，findresultwin.cpp:329-476）：
    /// 先全部折叠，再在顶部插入标题行，随后插入每个文件行与命中行，设置折叠层级、
    /// 行背景样式与关键字高亮，最后光标回到第 0 行。
    /// </summary>
    /// <param name="record">按文件分组的查找结果</param>
    /// <param name="hits">总命中数（写进标题行）</param>
    /// <param name="whatFind">查找框原文（写进标题行）</param>
    public void ShowResults(IReadOnlyList<FindRecords> record, int hits, string whatFind)
    {
        var sc = _scintilla;
        if (record == null) return;

        // 「自动折叠现有查找结果」（ND2 新版设置页，出厂勾选）：关闭时结果默认展开
        if (SettingsService.Current.AutoFoldFindResults) FoldAll();

        // 标题行：查找 "%1" (%2 命中在 %3 个文件）\n
        string findTitle = $"查找 \"{whatFind}\" ({hits} 命中在 {record.Count} 个文件）\n";
        sc.InsertText(0, findTitle);
        _lineInfo.Insert(0, new ResultLineInfo { Level = 0 });
        sc.DirectMessage(SCI_SETFOLDLEVEL, IntPtr.Zero, (IntPtr)(0 | SC_FOLDLEVELHEADERFLAG));

        if (record.Count == 0)
        {
            TitleText.Text = $"查找结果 - {hits} 命中";
            Visibility = Visibility.Visible;
            return;
        }

        // 逐文件构造行文本：文件行「 路径 (N 命中)\n」+ 每条命中「    行 N: 行内容\n」
        var contents = new System.Text.StringBuilder();
        var destFileLineNum = new List<int>();          // 每个文件行在结果视图里的行号
        // 记录每条命中行：相对行内关键字起点（字符数）+ 命中的 (pos,end) + 文件路径
        var hitLineMetas = new List<(int LineIndex, int PrefixLen, int RelStart, int RelLen)>();
        int lineIndex = 1;                              // 0 是标题行，从 1 开始
        foreach (var pr in record)
        {
            string desc = $" {pr.FindFilePath} ({pr.Records.Count} 命中)\n";
            contents.Append(desc);
            _lineInfo.Add(new ResultLineInfo { Level = 1, FilePath = pr.FindFilePath });
            destFileLineNum.Add(lineIndex);
            lineIndex++;

            foreach (var v in pr.Records)
            {
                string linePrefix = $"    行 {v.LineNum + 1}: ";
                string content = v.LineContents;
                int relStart = v.Pos - v.LineStartPos;
                int relLen = v.End - v.Pos;
                // 「显示结果前后的部分内容」（ND2 新版设置页，出厂 260 字符窗口）：
                // 以命中为中心取窗口，两端加 … 占位；关键字高亮偏移随窗口起点平移
                if (SettingsService.Current.ResultShowMode == 1 && content.Length > 20)
                {
                    int chars = Math.Clamp(SettingsService.Current.ResultPartialChars, 20, 500);
                    if (content.Length > chars)
                    {
                        int half = Math.Max(1, (chars - relLen) / 2);
                        int start = Math.Max(0, relStart - half);
                        int end = Math.Min(content.Length, start + chars);
                        if (end - start < chars) start = Math.Max(0, end - chars);
                        bool lead = start > 0, tail = end < content.Length;
                        content = (lead ? "…" : "") + content.Substring(start, end - start) + (tail ? "…" : "");
                        relStart = relStart - start + (lead ? 1 : 0);
                    }
                }
                contents.Append(linePrefix).Append(content).Append('\n');
                hitLineMetas.Add((lineIndex, linePrefix.Length, relStart, relLen));
                _lineInfo.Add(new ResultLineInfo
                {
                    Level = 2,
                    ResultPos = v.Pos,
                    ResultEnd = v.End,
                    FilePath = pr.FindFilePath,
                });
                lineIndex++;
            }
        }

        // ND2 先插标题在 0，再把正文插在位置 1
        sc.InsertText(1, contents.ToString());

        // 折叠层级：文件行 1|HEADER，命中行 2|BASE（findresultwin.cpp:419-437）
        int ln = 1;
        foreach (var pr in record)
        {
            sc.DirectMessage(SCI_SETFOLDLEVEL, (IntPtr)ln, (IntPtr)(1 | SC_FOLDLEVELHEADERFLAG));
            ln++;
            for (int j = 0; j < pr.Records.Count; j++)
            {
                sc.DirectMessage(SCI_SETFOLDLEVEL, (IntPtr)ln, (IntPtr)(2 | SC_FOLDLEVELBASE));
                ln++;
            }
        }

        // 行背景样式：标题行 STYLE_COLOUR_TITLE；文件行 DEST_FILE（深色用 DEEP_DEST_FILE）
        SetLineBackColorStyle(0, StyleTitle);
        int destStyle = IsDeepStyle ? StyleDeepDestFile : StyleDestFile;
        foreach (int line in destFileLineNum) SetLineBackColorStyle(line, destStyle);

        // 关键字高亮（findresultwin.cpp:447-474）：行号前缀用 STYLE_COLOUR_KEYWORD_HIGH，
        // 命中区间用 STYLE_COLOUR_KEYWORD_BACK_HIGH（深色用 STYLE_DEEP_COLOUR_KEYWORD_HIGH）
        int keywordStyle = IsDeepStyle ? StyleDeepKeywordHigh : StyleKeywordBackHigh;
        const int skipLineNumOffset = 6;   // 「    行 」在 UTF-16 下的长度（对应 ND2 里 tr("    Line ").toUtf8().size()）
        foreach (var meta in hitLineMetas)
        {
            // 行号前缀（行号数字部分）用关键字前景色
            int numLen = meta.PrefixLen - skipLineNumOffset - 2;
            if (numLen > 0) SetLineColorStyle(meta.LineIndex, skipLineNumOffset, numLen, StyleKeywordHigh);
            // 命中文本本身
            if (meta.RelLen > 0)
                SetLineColorStyle(meta.LineIndex, meta.PrefixLen + meta.RelStart, meta.RelLen, keywordStyle);
        }

        // 光标回第 0 行（SCI_GOTOLINE, 0）
        sc.GotoPosition(0);
        TitleText.Text = $"查找结果 - {hits} 命中";
        Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 呼出视图内查找小窗（ND2 QsciDisplayWindow::slot_findText，qscidisplaywindow.cpp:444-469）：
    /// 首次创建并接上查找回调，之后再次调用只激活；每次呼出都把查找游标归 0。
    /// </summary>
    private void ShowFindText()
    {
        if (_textFindWin == null)
        {
            _textFindWin = new Views.TextFindWindow(0) { Owner = System.Windows.Window.GetWindow(this) };
            _textFindWin.FindRequested += (prevOrNext, text) => SlotFindTextWithPara(prevOrNext, text);
        }
        _textFindWin.Show();
        _textFindWin.Activate();
        _findCurPos = 0;   // ND2: m_findCurPos = 0（qscidisplaywindow.cpp:462）
    }

    /// <summary>
    /// 视图内查找回调（ND2 QsciDisplayWindow::slot_FindTextWithPara，qscidisplaywindow.cpp:471-520）。
    /// </summary>
    /// <param name="prevOrNext">0=查找前一个 1=查找下一个</param>
    /// <param name="text">已 trim 的查找文本</param>
    private void SlotFindTextWithPara(int prevOrNext, string text)
    {
        bool found = prevOrNext == 1
            ? Views.TextViewSearch.FindNext(_scintilla, ref _findCurPos, text)
            : Views.TextViewSearch.FindPrev(_scintilla, ref _findCurPos, text);
        if (found) return;

        // ND2 没找到时 QMessageBox::information(this, tr("Not Find"), tr("Not Find Next!"/"Not Find Prev!"))
        System.Windows.MessageBox.Show(
            System.Windows.Window.GetWindow(this),
            prevOrNext == 1 ? "没有找到下一个！" : "没有找到上一个！",
            "没有找到", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        _textFindWin?.Activate();
    }

    /// <summary>整行套某个样式（FindResultView::setLineBackColorStyle，findresultview.cpp:116-123）</summary>
    private void SetLineBackColorStyle(int line, int style)
    {
        if (line < 0 || line >= _scintilla.Lines.Count) return;
        int startPos = _scintilla.Lines[line].Position;
        int len = _scintilla.Lines[line].Length;
        _scintilla.DirectMessage(SCI_STARTSTYLING, (IntPtr)startPos, (IntPtr)0x1f);
        _scintilla.DirectMessage(SCI_SETSTYLING, (IntPtr)len, (IntPtr)style);
    }

    /// <summary>行内某段套某个样式（FindResultView::setLineColorStyle，findresultview.cpp:126-131）</summary>
    private void SetLineColorStyle(int line, int offsetPos, int length, int style)
    {
        if (line < 0 || line >= _scintilla.Lines.Count || length <= 0) return;
        int startPos = _scintilla.Lines[line].Position + offsetPos;
        _scintilla.DirectMessage(SCI_STARTSTYLING, (IntPtr)startPos, (IntPtr)0x1f);
        _scintilla.DirectMessage(SCI_SETSTYLING, (IntPtr)length, (IntPtr)style);
    }

    /// <summary>双击某行（FindResultWin::on_lineDoubleClick，findresultwin.cpp:489-504）：
    /// level=2 抛 LineDoubleClicked；level=0/1 折叠/展开该行。</summary>
    private void OnLineDoubleClick(int lineNum)
    {
        if (lineNum < 0 || lineNum >= _lineInfo.Count) return;
        var info = _lineInfo[lineNum];
        if (info.Level == 2)
        {
            LineDoubleClicked?.Invoke(info.FilePath, info.ResultPos, info.ResultEnd);
        }
        else if (info.Level == 0 || info.Level == 1)
        {
            _scintilla.DirectMessage(SCI_FOLDLINE, (IntPtr)lineNum, (IntPtr)SC_FOLDACTION_TOGGLE);
        }
    }

    /// <summary>全部折叠（FindResultView::on_foldAll）：level 0/1 的行全部 CONTRACT</summary>
    private void FoldAll()
    {
        for (int i = 0; i < _lineInfo.Count; i++)
        {
            if (_lineInfo[i].Level == 0 || _lineInfo[i].Level == 1)
                _scintilla.DirectMessage(SCI_FOLDLINE, (IntPtr)i, (IntPtr)SC_FOLDACTION_CONTRACT);
        }
    }

    /// <summary>全部展开（FindResultView::on_expandAll）：level 0/1 的行全部 EXPAND</summary>
    private void ExpandAll()
    {
        for (int i = 0; i < _lineInfo.Count; i++)
        {
            if (_lineInfo[i].Level == 0 || _lineInfo[i].Level == 1)
                _scintilla.DirectMessage(SCI_FOLDLINE, (IntPtr)i, (IntPtr)SC_FOLDACTION_EXPAND);
        }
    }

    /// <summary>复制选中行（FindResultView::on_copySelectLine，findresultview.cpp:223-265）：
    /// 每行取第一个「: 」之后的内容，逐行拼进剪贴板。</summary>
    private void CopySelectLine()
    {
        int startPos = _scintilla.SelectionStart;
        int endPos = _scintilla.SelectionEnd;
        int startLine = _scintilla.LineFromPosition(startPos);
        int endLine = _scintilla.LineFromPosition(endPos);
        var sb = new System.Text.StringBuilder();
        for (int line = startLine; line <= endLine && line < _scintilla.Lines.Count; line++)
        {
            string t = _scintilla.Lines[line].Text.TrimEnd('\r', '\n');
            int pos = t.IndexOf(": ", StringComparison.Ordinal);
            if (pos != -1)
            {
                sb.Append(t.Substring(pos + 2));
                sb.Append('\n');
            }
        }
        try { System.Windows.Forms.Clipboard.SetText(sb.ToString()); } catch { }
    }

    /// <summary>自动换行开关（FindResultView::on_warp）：CHAR ↔ NONE</summary>
    private void ToggleWrap()
    {
        _scintilla.WrapMode = _scintilla.WrapMode == WrapMode.Char ? WrapMode.None : WrapMode.Char;
    }

    /// <summary>清空结果（FindResultWin::slot_clearAllContents，findresultwin.cpp:51-55）</summary>
    public void ClearResults()
    {
        _lineInfo.Clear();
        _scintilla.ClearAll();
    }

    /// <summary>面板标题栏 ✕：只通知宿主收起（ND2 是关掉 QDockWidget）</summary>
    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
        => CloseRequested?.Invoke();
}
