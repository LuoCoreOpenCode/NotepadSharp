using NotepadSharp.Controls;

namespace NotepadSharp.Models;

/// <summary>
/// 一条查找命中记录，逐字段移植自 ND2 的 <c>FindRecord</c>（findwin.h:22-28）：
/// 行号、行首位置、命中起止位置、整行内容（已去行尾换行）。
/// 位置是文档内的托管字符位置（0 基）；行号也是 0 基。
/// </summary>
public sealed class FindRecord
{
    /// <summary>命中所在行号（0 基）</summary>
    public int LineNum { get; set; }
    /// <summary>该行行首在文档里的位置</summary>
    public int LineStartPos { get; set; }
    /// <summary>命中起点位置</summary>
    public int Pos { get; set; }
    /// <summary>命中终点位置</summary>
    public int End { get; set; }
    /// <summary>命中所在整行内容（不含行尾换行符）</summary>
    public string LineContents { get; set; } = string.Empty;
}

/// <summary>
/// 一组查找结果（对应 ND2 的 <c>FindRecords</c>，findwin.h:30-50）：
/// 一次「查找全部」在单个文件里的全部命中 + 来源信息。
/// </summary>
public sealed class FindRecords
{
    /// <summary>结果所属文件路径（目录查找时是磁盘路径；打开文档时是标签对应的 FilePath，可为空）</summary>
    public string FindFilePath { get; set; } = string.Empty;
    /// <summary>查找框原文（扩展模式下是未还原的原文，显示用）</summary>
    public string FindText { get; set; } = string.Empty;
    /// <summary>高亮色 indicator 编号（ND2 hightLightColor，21..25；目录查找/普通查找结果为 0）</summary>
    public int HighlightColor { get; set; }
    /// <summary>命中来源编辑器（目录查找为 null，ND2 里就是 results->pEdit = nullptr）</summary>
    public EditorControl? Editor { get; set; }
    /// <summary>全部命中记录，按出现顺序</summary>
    public List<FindRecord> Records { get; } = new();
}
