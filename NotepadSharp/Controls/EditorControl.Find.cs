using ScintillaNET;
using NotepadSharp.Services;

namespace NotepadSharp.Controls;

/// <summary>
/// 查找动作的三态，对应 QsciScintilla 的 <c>FindNextType</c>（qsciscintilla.h:75-79）：
/// 决定正则零长匹配（EMPTYMATCH_*）三个标志位怎么拼，见 <c>buildSearchFlags</c>（findwin.cpp:2207-2232）。
/// </summary>
public enum FindNextType
{
    /// <summary>普通查找/计数/标记：EMPTYMATCH_ALL | SKIPCRLFASONE</summary>
    FindNext = 0,
    /// <summary>替换链路：EMPTYMATCH_NOTAFTERMATCH | SKIPCRLFASONE</summary>
    ReplaceNext = 1,
    /// <summary>替换前定位：EMPTYMATCH_ALL | EMPTYMATCH_ALLOWATSTART | SKIPCRLFASONE</summary>
    FindNextForReplace = 2,
}

/// <summary>
/// 一次查找会话的状态，逐字段移植自 QsciScintilla 的 <c>FindState</c>（qsciscintilla.h:51-70）。
/// 由 <see cref="EditorControl.FindFirst"/> 建立，<see cref="EditorControl.FindNext"/> 推进，
/// <see cref="EditorControl.LastFindState"/> 对外暴露（ND2 的 findwin.cpp 全靠它取 targstart/targend/linenum）。
/// 位置一律是本项目托管层的 UTF-16 码元位（ScintillaNET 托管属性同口径）。
/// </summary>
public sealed class FindState
{
    /// <summary>查找会话状态：Finding=普通查找中；FindingInSelection=选区查找中；Idle=未开始/已取消</summary>
    public enum FindStatus
    {
        /// <summary>正在普通查找</summary>
        Finding,
        /// <summary>正在选区内查找</summary>
        FindingInSelection,
        /// <summary>空闲（没开始或已取消）</summary>
        Idle,
    }

    /// <summary>当前状态</summary>
    public FindStatus Status { get; set; } = FindStatus.Idle;
    /// <summary>本次查找表达式（扩展模式已还原过转义）</summary>
    public string Expr { get; set; } = string.Empty;
    /// <summary>是否循环（到文档尾绕回开头）</summary>
    public bool Wrap { get; set; }
    /// <summary>是否正向查找（false = 反向）</summary>
    public bool Forward { get; set; }
    /// <summary>SCI_SETSEARCHFLAGS 用的完整标志位</summary>
    public int Flags { get; set; }
    /// <summary>下一次 simpleFind 的搜索起点</summary>
    public int StartPos { get; set; }
    /// <summary>选区查找时保存的原始选区起点</summary>
    public int StartPosOrig { get; set; }
    /// <summary>下一次 simpleFind 的搜索终点</summary>
    public int EndPos { get; set; }
    /// <summary>选区查找时保存的原始选区终点</summary>
    public int EndPosOrig { get; set; }
    /// <summary>最近一次命中所在行号（0 基）；show=false 时为 -1（ND2 的 doFind 里写死 -1）</summary>
    public int LineNum { get; set; } = -1;
    /// <summary>最近一次命中的起点（SCI_GETTARGETSTART）</summary>
    public int TargStart { get; set; }
    /// <summary>最近一次命中的终点（SCI_GETTARGETEND）</summary>
    public int TargEnd { get; set; }
    /// <summary>是否把命中滚进可视区（ND2 findFirst 的 show 参数）</summary>
    public bool Show { get; set; }
}

/// <summary>EditorControl 的查找状态机部分：逐段移植 QsciScintilla 的 findFirst/findNext/doFind/simpleFind/replace。</summary>
public partial class EditorControl
{
    // 与 SearchCondition 里的正则零长匹配位保持同一组数值（Scintilla 5.x 原生值）
    /// <summary>SCFIND_REGEXP_EMPTYMATCH_ALL：允许正则匹配空串</summary>
    private const int FindFlagEmptyMatchAll = 0x01000000;
    /// <summary>SCFIND_REGEXP_EMPTYMATCH_NOTAFTERMATCH：不允许紧跟上次匹配后的空匹配</summary>
    private const int FindFlagEmptyMatchNotAfterMatch = 0x02000000;
    /// <summary>SCFIND_REGEXP_EMPTYMATCH_ALLOWATSTART：允许空匹配落在搜索区段起点</summary>
    private const int FindFlagEmptyMatchAllowAtStart = 0x04000000;
    /// <summary>SCFIND_REGEXP_SKIPCRLFASONE：\r\n 当成一个字符跨过</summary>
    private const int FindFlagSkipCrlfAsOne = 0x08000000;

    // 原生消息号（Qsci 用 SendScintilla 的地方，这里也走原生消息，避免托管属性额外换算）
    /// <summary>SCI_GETFIRSTVISIBLELINE</summary>
    private const int SCI_GETFIRSTVISIBLELINE = 215;
    /// <summary>SCI_SETFIRSTVISIBLELINE</summary>
    private const int SCI_SETFIRSTVISIBLELINE = 216;

    /// <summary>最近一次查找会话的状态（对应 QsciScintilla::getLastFindState）</summary>
    public FindState LastFindState { get; } = new();

    /// <summary>
    /// 拼搜索标志位，逐位移植自 <c>buildSearchFlags</c>（findwin.cpp:2207-2232）：
    /// cs→MATCHCASE、wo→WHOLEWORD、re→REGEXP，再按 FindNextType 叠三组零长匹配位。
    /// </summary>
    /// <param name="re">正则模式</param>
    /// <param name="cs">区分大小写</param>
    /// <param name="wo">全词匹配</param>
    /// <param name="findNextType">查找动作三态</param>
    /// <returns>可直接写入 SCI_SETSEARCHFLAGS 的整数值</returns>
    public static int BuildSearchFlags(bool re, bool cs, bool wo, FindNextType findNextType)
    {
        int flags = (cs ? (int)SearchFlags.MatchCase : 0)
                    | (wo ? (int)SearchFlags.WholeWord : 0)
                    | (re ? (int)SearchFlags.Regex : 0);
        switch (findNextType)
        {
            case FindNextType.FindNext:
                flags |= FindFlagEmptyMatchAll | FindFlagSkipCrlfAsOne;
                break;
            case FindNextType.ReplaceNext:
                flags |= FindFlagEmptyMatchNotAfterMatch | FindFlagSkipCrlfAsOne;
                break;
            case FindNextType.FindNextForReplace:
                flags |= FindFlagEmptyMatchAll | FindFlagEmptyMatchAllowAtStart | FindFlagSkipCrlfAsOne;
                break;
        }
        return flags;
    }

    /// <summary>
    /// 开始一次查找会话并立即找第一处。逐行移植自 QsciScintilla::findFirst（qsciscintilla.cpp:1752-1802）。
    /// </summary>
    /// <param name="expr">查找表达式（扩展模式传还原后的串）</param>
    /// <param name="re">是否正则</param>
    /// <param name="cs">是否区分大小写</param>
    /// <param name="wo">是否全词匹配</param>
    /// <param name="wrap">找不到时是否绕回另一端</param>
    /// <param name="forward">true 向前找，false 反向找</param>
    /// <param name="findNextType">动作三态（决定零长匹配位）</param>
    /// <param name="line">起始行（-1 表示从当前光标位置开始）</param>
    /// <param name="index">起始列（-1 表示从当前光标位置开始；与 line 一起对应 ND2 的 line/index 参数）</param>
    /// <param name="show">命中后是否滚到可见并记录行号</param>
    /// <returns>是否找到第一处</returns>
    public bool FindFirst(string expr, bool re, bool cs, bool wo, bool wrap, bool forward,
                          FindNextType findNextType = FindNextType.FindNext,
                          int line = -1, int index = -1, bool show = true)
    {
        if (string.IsNullOrEmpty(expr))
        {
            LastFindState.Status = FindState.FindStatus.Idle;
            return false;
        }

        LastFindState.Status = FindState.FindStatus.Finding;
        LastFindState.Expr = expr;
        LastFindState.Wrap = wrap;
        LastFindState.Forward = forward;
        LastFindState.Flags = BuildSearchFlags(re, cs, wo, findNextType);

        if (line < 0 || index < 0)
            LastFindState.StartPos = _scintilla.CurrentPosition;
        else
            LastFindState.StartPos = LineIndexToPosition(line, index);

        LastFindState.EndPos = forward ? _scintilla.TextLength : 0;
        LastFindState.Show = show;

        return DoFind();
    }

    /// <summary>
    /// 在选区范围内开始查找（QScintilla::findFirstInSelection，qsciscintilla.cpp:1806-1844）。
    /// 目前 findwin 没有调用点，作为状态机的完整移植保留。
    /// </summary>
    /// <param name="expr">查找表达式</param>
    /// <param name="re">正则</param>
    /// <param name="cs">区分大小写</param>
    /// <param name="wo">全词</param>
    /// <param name="forward">方向</param>
    /// <param name="show">是否滚动显示</param>
    /// <returns>是否找到</returns>
    public bool FindFirstInSelection(string expr, bool re, bool cs, bool wo, bool forward, bool show = true)
    {
        if (string.IsNullOrEmpty(expr))
        {
            LastFindState.Status = FindState.FindStatus.Idle;
            return false;
        }

        LastFindState.Status = FindState.FindStatus.FindingInSelection;
        LastFindState.Expr = expr;
        LastFindState.Wrap = false;
        LastFindState.Forward = forward;
        LastFindState.Flags = BuildSearchFlags(re, cs, wo, FindNextType.FindNext);

        LastFindState.StartPosOrig = _scintilla.SelectionStart;
        LastFindState.EndPosOrig = _scintilla.SelectionEnd;
        if (forward)
        {
            LastFindState.StartPos = LastFindState.StartPosOrig;
            LastFindState.EndPos = LastFindState.EndPosOrig;
        }
        else
        {
            LastFindState.StartPos = LastFindState.EndPosOrig;
            LastFindState.EndPos = LastFindState.StartPosOrig;
        }
        LastFindState.Show = show;
        return DoFind();
    }

    /// <summary>取消当前查找会话（QsciScintilla::cancelFind，qsciscintilla.cpp:1848-1851）</summary>
    public void CancelFind() => LastFindState.Status = FindState.FindStatus.Idle;

    /// <summary>
    /// 继续找下一处（QsciScintilla::findNext，qsciscintilla.cpp:1855-1861）。
    /// 未开始查找（Idle）时直接返回 false。
    /// </summary>
    /// <returns>是否找到</returns>
    public bool FindNext()
    {
        if (LastFindState.Status == FindState.FindStatus.Idle) return false;
        return DoFind();
    }

    /// <summary>
    /// 查找状态机核心，逐行移植自 QsciScintilla::doFind（qsciscintilla.cpp:1865-1934）：
    /// 设标志位 → simpleFind → 没找到且允许循环则重置区间再来一次 → 失败恢复选区并置 Idle →
    /// 成功记录 targstart/targend/linenum、落选区、推进 startpos（正向到匹配尾、反向到匹配头减一）。
    /// </summary>
    /// <returns>是否找到</returns>
    private bool DoFind()
    {
        var st = LastFindState;
        _scintilla.SearchFlags = (SearchFlags)st.Flags;

        int pos = SimpleFind();

        // 没找到且允许循环：正向 0..全长，反向 全长..0 再来一次
        if (pos == -1 && st.Wrap)
        {
            if (st.Forward)
            {
                st.StartPos = 0;
                st.EndPos = _scintilla.TextLength;
            }
            else
            {
                st.StartPos = _scintilla.TextLength;
                st.EndPos = 0;
            }
            pos = SimpleFind();
        }

        // 负数（-1/-2/-3）都是没找到
        if (pos < 0)
        {
            // 选区查找失败要把原选区恢复回去
            if (st.Status == FindState.FindStatus.FindingInSelection)
                _scintilla.SetSelection(st.EndPosOrig, st.StartPosOrig);
            st.Status = FindState.FindStatus.Idle;
            return false;
        }

        int targStart = _scintilla.TargetStart;
        int targEnd = _scintilla.TargetEnd;

        if (st.Show)
        {
            int startLine = _scintilla.LineFromPosition(targStart);
            int endLine = _scintilla.LineFromPosition(targEnd);
            st.LineNum = startLine;
            for (int i = startLine; i <= endLine; ++i)
                _scintilla.Lines[i].EnsureVisible();
        }
        else
        {
            // ND2 的 doFind 在 show=false 时把 linenum 写死 -1，调用方需自己 LineFromPosition 补
            st.LineNum = -1;
        }

        // SCI_SETSEL(targstart, targend)：锚点在 targstart、光标停在 targend
        _scintilla.SetSelection(targEnd, targStart);

        st.TargStart = targStart;
        st.TargEnd = targEnd;

        // 调整下一次的起点，避免原地重复命中
        if (st.Forward)
            st.StartPos = targEnd;
        else if ((st.StartPos = targStart - 1) < 0)
            st.StartPos = 0;

        return true;
    }

    /// <summary>
    /// 在 [StartPos, EndPos] 之间做一次搜索，移植自 QsciScintilla::simpleFind（qsciscintilla.cpp:1938-1958）。
    /// 反向时 StartPos &gt; EndPos，Scintilla 的 SearchInTarget 会按反向搜索处理。
    /// </summary>
    /// <returns>命中起点；没找到返回 -1</returns>
    private int SimpleFind()
    {
        var st = LastFindState;
        // 正向要求 start &lt; end；反向只要求不相等（允许 start &gt; end 反向搜）
        if (st.Forward && st.StartPos >= st.EndPos) return -1;
        if (!st.Forward && st.StartPos == st.EndPos) return -1;

        _scintilla.TargetStart = st.StartPos;
        _scintilla.TargetEnd = st.EndPos;
        return _scintilla.SearchInTarget(st.Expr);
    }

    /// <summary>
    /// 把「行号 + 行内列号」换算成文档位置（对应 QsciScintilla::positionFromLineIndex）。
    /// 列号按 UTF-16 码元计，越界夹到该行长度。
    /// </summary>
    /// <param name="line">0 基行号</param>
    /// <param name="index">行内列号（0 基）</param>
    /// <returns>文档位置</returns>
    public int LineIndexToPosition(int line, int index)
    {
        if (line < 0) return 0;
        if (line >= _scintilla.Lines.Count) return _scintilla.TextLength;
        var ln = _scintilla.Lines[line];
        return ln.Position + System.Math.Min(System.Math.Max(0, index), ln.Length);
    }

    /// <summary>
    /// 用上一次 FindFirst/FindNext 找到的区间做替换（QsciScintilla::replace，qsciscintilla.cpp:1962-1993）：
    /// Target 取当前选区、按是否正则决定 REPLACETARGET / REPLACETARGETRE、改选区并把 endpos 修正替换长度差。
    /// </summary>
    /// <param name="replaceStr">替换文本（正则模式可含 \1 / $1 反向引用）</param>
    public void ReplaceSelectionByFind(string replaceStr)
    {
        var st = LastFindState;
        if (st.Status == FindState.FindStatus.Idle) return;

        int start = _scintilla.SelectionStart;
        int origLen = _scintilla.SelectionEnd - start;

        st.TargStart = start;
        st.TargEnd = start + origLen;

        _scintilla.TargetStart = start;
        _scintilla.TargetEnd = start + origLen;

        bool isRegex = (st.Flags & (int)SearchFlags.Regex) != 0;
        int len = isRegex ? _scintilla.ReplaceTargetRe(replaceStr) : _scintilla.ReplaceTarget(replaceStr);

        // Reset the selection：SCI_SETSELECTIONSTART=start / SCI_SETSELECTIONEND=start+len
        _scintilla.SetSelection(start + len, start);

        st.EndPosOrig += len - origLen;
        if (st.Forward)
        {
            st.StartPos = start + len;
            st.EndPos += len - origLen;
        }
    }

    /// <summary>
    /// 在 [fromPos, toPos] 内搜索（ScintillaEditView::searchInTarget，scintillaeditview.cpp:1717-1721）。
    /// </summary>
    /// <param name="text">查找文本（或正则表达式）</param>
    /// <param name="fromPos">搜索区间起点</param>
    /// <param name="toPos">搜索区间终点</param>
    /// <returns>命中起点；-1 没找到</returns>
    public int SearchInTarget(string text, int fromPos, int toPos)
    {
        _scintilla.TargetStart = fromPos;
        _scintilla.TargetEnd = toPos;
        return _scintilla.SearchInTarget(text);
    }

    /// <summary>
    /// 按正则展开替换 Target 区间并返回写入长度（ScintillaEditView::replaceTargetRegExMode，scintillaeditview.cpp:1723-1730）。
    /// </summary>
    /// <param name="replacement">替换文本（可含反向引用）</param>
    /// <param name="fromTargetPos">目标区间起点；-1 表示沿用当前 Target</param>
    /// <param name="toTargetPos">目标区间终点；-1 表示沿用当前 Target</param>
    /// <returns>写入的字符数</returns>
    public int ReplaceTargetRe(string replacement, int fromTargetPos = -1, int toTargetPos = -1)
    {
        if (fromTargetPos != -1 || toTargetPos != -1)
        {
            _scintilla.TargetStart = fromTargetPos;
            _scintilla.TargetEnd = toTargetPos;
        }
        return _scintilla.ReplaceTargetRe(replacement);
    }

    /// <summary>
    /// 按字面替换 Target 区间并返回写入长度（ScintillaEditView::replaceTarget，scintillaeditview.cpp:1734-1742）。
    /// </summary>
    /// <param name="replacement">替换文本</param>
    /// <param name="fromTargetPos">目标区间起点；-1 表示沿用当前 Target</param>
    /// <param name="toTargetPos">目标区间终点；-1 表示沿用当前 Target</param>
    /// <returns>写入的字符数</returns>
    public int ReplaceTarget(string replacement, int fromTargetPos = -1, int toTargetPos = -1)
    {
        if (fromTargetPos != -1 || toTargetPos != -1)
        {
            _scintilla.TargetStart = fromTargetPos;
            _scintilla.TargetEnd = toTargetPos;
        }
        return _scintilla.ReplaceTarget(replacement);
    }

    /// <summary>当前第一个可见行号（SCI_GETFIRSTVISIBLELINE）</summary>
    public int FirstVisibleLine => (int)_scintilla.DirectMessage(SCI_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero);

    /// <summary>设置第一个可见行（SCI_SETFIRSTVISIBLELINE）</summary>
    /// <param name="line">要滚到顶部的那一行（0 基）</param>
    public void SetFirstVisibleLine(int line)
        => _scintilla.DirectMessage(SCI_SETFIRSTVISIBLELINE, (IntPtr)System.Math.Max(0, line), IntPtr.Zero);

    /// <summary>把光标移到指定位置并保持选区收起（SCI_GOTOPOS，ND2 计数/标记完成后恢复原光标用）</summary>
    /// <param name="pos">目标位置</param>
    public void GotoPos(int pos) => _scintilla.GotoPosition(pos);

    /// <summary>
    /// 取某一行不含行尾符的文本（ND2 addCurFindRecord 的 trimmedEnd(SCI_GETLINE)）。
    /// </summary>
    /// <param name="line">0 基行号</param>
    /// <returns>去掉尾部 \r/\n 的行内容</returns>
    public string GetLineTextTrimmed(int line)
    {
        if (line < 0 || line >= _scintilla.Lines.Count) return string.Empty;
        var ln = _scintilla.Lines[line];
        string text = _scintilla.GetTextRange(ln.Position, ln.Length);
        return TrimLineEnd(text);
    }

    /// <summary>去掉字符串末尾的一个换行（\r\n / \r / \n），移植自 findwin.cpp:1198-1213 的 trimmedEnd。</summary>
    /// <param name="lineText">原始行文本</param>
    /// <returns>去掉行尾换行后的文本</returns>
    public static string TrimLineEnd(string lineText)
    {
        if (lineText.EndsWith("\r\n")) return lineText.Substring(0, lineText.Length - 2);
        if (lineText.EndsWith("\r")) return lineText.Substring(0, lineText.Length - 1);
        if (lineText.EndsWith("\n")) return lineText.Substring(0, lineText.Length - 1);
        return lineText;
    }

    /// <summary>
    /// 取指定区间的文本（SCI_GETTEXTRANGE，addCurFindRecord 的 getResult 分支）。
    /// </summary>
    /// <param name="start">区间起点</param>
    /// <param name="end">区间终点</param>
    /// <returns>区间原文</returns>
    public string GetRangeText(int start, int end)
    {
        if (end <= start) return string.Empty;
        return _scintilla.GetTextRange(start, end - start);
    }

    /// <summary>当前光标位置（SCI_GETCURRENTPOS）</summary>
    public int CurrentPos => _scintilla.CurrentPosition;

    /// <summary>文档总长度（SCI_GETLENGTH）</summary>
    public int TextLengthNow => _scintilla.TextLength;

    /// <summary>当前选区起点（SCI_GETSELECTIONSTART）</summary>
    public int SelectionStartPos => _scintilla.SelectionStart;

    /// <summary>当前选区终点（SCI_GETSELECTIONEND）</summary>
    public int SelectionEndPos => _scintilla.SelectionEnd;

    /// <summary>是否有选中文本（hasSelectedText）</summary>
    public bool HasSelectedText => _scintilla.SelectionEnd > _scintilla.SelectionStart;

    /// <summary>当前选中文本（selectedText）</summary>
    public string SelectedTextNow => GetRangeText(_scintilla.SelectionStart, _scintilla.SelectionEnd);

    /// <summary>按文档位置选区（SCI_SETSEL 语义：anchor=start, caret=end）</summary>
    /// <param name="start">选区起点（锚点）</param>
    /// <param name="end">选区终点（光标）</param>
    public void SetSel(int start, int end) => _scintilla.SetSelection(end, start);

    /// <summary>取从选区起点到选区终点的文本长度（replace 用 orig_len）</summary>
    /// <param name="start">起点</param>
    /// <param name="end">终点</param>
    /// <returns>长度</returns>
    public int RangeLength(int start, int end) => end - start;

    /// <summary>位置所在行号（SCI_LINEFROMPOSITION）</summary>
    /// <param name="pos">文档位置</param>
    /// <returns>0 基行号</returns>
    public int LineFromPosition(int pos) => _scintilla.LineFromPosition(pos);

    /// <summary>某行行首的文档位置（SCI_POSITIONFROMLINE）</summary>
    /// <param name="line">0 基行号</param>
    /// <returns>行首位置；越界返回 0</returns>
    public int LineStartPosition(int line)
        => line >= 0 && line < _scintilla.Lines.Count ? _scintilla.Lines[line].Position : 0;

    /// <summary>某行长度（SCI_LINELENGTH，含行尾符）</summary>
    /// <param name="line">0 基行号</param>
    /// <returns>长度；越界返回 0</returns>
    public int LineLengthRaw(int line)
        => line >= 0 && line < _scintilla.Lines.Count ? _scintilla.Lines[line].Length : 0;

    /// <summary>在指定位置弹 calltip（SCI_CALLTIPSHOW；ND2 的零长匹配提示）</summary>
    /// <param name="pos">文档位置</param>
    /// <param name="text">气泡文字</param>
    public void ShowCallTip(int pos, string text) => _scintilla.CallTipShow(pos, text);

    /// <summary>写 SCI_SETSEARCHFLAGS（DoReplaceAll 里直接设标志位用）</summary>
    /// <param name="flags">BuildSearchFlags 算出的整数值</param>
    public void SetSearchFlags(int flags) => _scintilla.SearchFlags = (SearchFlags)flags;

    /// <summary>当前 Target 终点（SCI_GETTARGETEND）</summary>
    public int TargetEndNow => _scintilla.TargetEnd;

    /// <summary>色槽 1..5 → 标记 indicator 编号（20 + slot；ND2 EXT5..EXT1 = 21..25）</summary>
    /// <param name="slot">色槽 1..5</param>
    /// <returns>indicator 编号 21..25</returns>
    public static int MarkIndicatorFromSlot(int slot)
        => MarkIndicatorBase - 1 + Math.Clamp(slot, 1, MarkColorCount);

    // ==================== FindWindow（Mark tab / 批量标记 / F8）用的标记记录接口 ====================
    // ND2 把「哪些词、用了哪个 indicator、填了哪些 pos/end」记在编辑器的 m_curMarkList（FindRecords 列表）里：
    //   · markAll（findwin.cpp:2455-2561）填完 indicator 后 appendMarkRecord(results)
    //   · clearHighlightWord（ccnotepad.cpp:7204-7249）按记录区间逐个 IndicatorClearRange 并删记录
    //   · slot_wordHighlight（ccnotepad.cpp:7285-7359）找到同词记录就清，颜色不同则再 markAllWord 重标

    /// <summary>
    /// 把一组区间填到指定槽位的标记 indicator 上（ND2 markAll 的着色循环，findwin.cpp:2520-2537）。
    /// </summary>
    /// <param name="slot">标记色槽位 1..5（indicator = 20 + slot）</param>
    /// <param name="ranges">要填的区间集合（pos/end）</param>
    /// <returns>实际填上的区间数（零长区间跳过）</returns>
    public int FillMarkRanges(int slot, IReadOnlyList<(int Start, int End)> ranges)
    {
        int indicator = MarkIndicatorBase - 1 + Math.Clamp(slot, 1, MarkColorCount);
        _scintilla.IndicatorCurrent = indicator;
        int count = 0;
        foreach (var (start, end) in ranges)
        {
            if (end <= start) continue;
            _scintilla.IndicatorFillRange(start, end - start);
            count++;
        }
        return count;
    }

    // ==================== 双击/选中自动高亮（ND2 slot_delayWork 通道） ====================

    /// <summary>
    /// 选中/双击后自动高亮当前词（ND2 scintillaeditview.cpp:2602-2614 slot_delayWork：
    /// 有选中文本就 highlightViewWithWord）。行为按查找窗「设置」页的开关：
    /// 「关闭双击或选择内容时高亮功能」直接关；「全词匹配」「忽略大小写」控制匹配口径。
    /// 走与 F8 相同的标记记录通道（同色再点即取消），当前色槽取设置里的 MarkColorSlot。
    /// </summary>
    private void AutoHighlightSelection()
    {
        var st = SettingsService.Current;
        if (st.DisableSelectHighlight) return;

        string word = SelectedText;
        if (word.Length == 0 || word.Contains('\n')) return;

        int slot = Math.Clamp(st.MarkColorSlot, 1, MarkColorCount);
        var existing = GetMarkRecordSlot(word);
        if (existing != 0)
        {
            ClearMarkRecord(word);
            if (existing == slot) return;   // 同色再选一次＝取消
        }

        // 记住光标与首行，标完恢复（ND2 markAll 的 srcPosition/firstDisLineNum 口径）
        int savePos = _scintilla.CurrentPosition;
        int saveLine = _scintilla.FirstVisibleLine;

        var ranges = new List<(int Start, int End)>();
        if (FindFirst(word, false, !st.DblClickIgnoreCase, st.DblClickWholeWord, false, true, FindNextType.FindNext, 0, 0))
        {
            while (true)
            {
                var f = LastFindState;
                if (f.TargEnd > f.TargStart) ranges.Add((f.TargStart, f.TargEnd));
                if (f.TargStart == f.TargEnd) break;   // 零长匹配直接收手，避免死循环
                if (!FindNext()) break;
            }
        }

        _scintilla.GotoPosition(savePos);
        _scintilla.FirstVisibleLine = saveLine;

        if (ranges.Count == 0) return;
        FillMarkRanges(slot, ranges);
        AddMarkRecord(word, slot, ranges);
    }

    /// <summary>
    /// 记一条标记记录（ND2 appendMarkRecord）。记录按「词面文本 + 色槽 + 区间集合」保存，
    /// 供 ClearMarkRecord / F8 换色时按原样擦除。
    /// </summary>
    /// <param name="text">标记词原文（FindRecords.findText）</param>
    /// <param name="slot">色槽 1..5（FindRecords.hightLightColor = 20 + slot）</param>
    /// <param name="ranges">本次填过的区间</param>
    public void AddMarkRecord(string text, int slot, List<(int Start, int End)> ranges)
    {
        _markRecords.Add(new MarkRecord { Text = text, Slot = Math.Clamp(slot, 1, MarkColorCount), Ranges = ranges });
    }

    /// <summary>查这个词最近一次标记用的色槽；没有记录返回 0（ND2 遍历 m_curMarkList 找 findText 相等项）。</summary>
    /// <param name="text">词面文本</param>
    /// <returns>色槽 1..5；未标过为 0</returns>
    public int GetMarkRecordSlot(string text)
    {
        var record = _markRecords.LastOrDefault(r => string.Equals(r.Text, text, StringComparison.Ordinal));
        return record?.Slot ?? 0;
    }

    /// <summary>
    /// 按记录区间清掉某个词的标记并删除记录（ND2 clearHighlightWord，ccnotepad.cpp:7204-7249）。
    /// 与 <see cref="ClearMarkOf"/> 的区别：返回是否清掉了记录，供 F8 判断要不要换色重标。
    /// </summary>
    /// <param name="text">要取消的词面文本</param>
    /// <returns>true 表示找到记录并已清除；false 表示本来就没标过</returns>
    public bool ClearMarkRecord(string text)
    {
        var record = _markRecords.LastOrDefault(r => string.Equals(r.Text, text, StringComparison.Ordinal));
        if (record == null) return false;
        if (record.Ranges.Count > 0)
        {
            _scintilla.IndicatorCurrent = MarkIndicatorBase - 1 + Math.Clamp(record.Slot, 1, MarkColorCount);
            foreach (var (s, e) in record.Ranges)
            {
                if (e > s) _scintilla.IndicatorClearRange(s, e - s);
            }
        }
        else
        {
            ClearIndicatorRanges(record.Slot, record.Text);
        }
        _markRecords.Remove(record);
        return true;
    }

    /// <summary>
    /// 给一组行号加书签（ND2 bookmarkAdd(QSet&lt;int&gt;)，scintillaeditview.cpp:1447-1452；Mark &amp; Bookmark 用）。
    /// 整批包进一个撤销组。
    /// </summary>
    /// <param name="lines">0 基行号集合</param>
    public void BookmarkLines(IEnumerable<int> lines)
    {
        _scintilla.BeginUndoAction();
        try
        {
            foreach (int line in lines)
            {
                if (line >= 0 && line < _scintilla.Lines.Count)
                    _scintilla.Lines[line].MarkerAdd(BookmarkMarkerIndex);
            }
        }
        finally
        {
            _scintilla.EndUndoAction();
        }
    }
}
