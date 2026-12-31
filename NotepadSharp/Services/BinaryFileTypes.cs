using System;
using System.Collections.Generic;
using System.IO;

namespace NotepadSharp.Services;

/// <summary>
/// ND2 的已知二进制后缀表（doctypelistview.cpp:21-22 HEX_FILE_EXTS_LIST）。
/// 打开这类文件时不询问，直接进十六进制视图（ccnotepad.cpp:5417）。
/// </summary>
public static class BinaryFileTypes
{
    /// <summary>
    /// ND2 已知二进制/需按十六进制打开的后缀集合，全部小写存储。
    /// 用 <see cref="StringComparer.Ordinal"/>（序数比较）复刻 ND2 的「大小写敏感」行为：
    /// 例如 PNG 与 png 视为不同，只有小写后缀才会命中。
    /// </summary>
    private static readonly HashSet<string> HexExtensions = new(StringComparer.Ordinal)
    {
        "exe", "dll", "png", "jpg", "doc", "docx", "ppt", "pptx",
        "zip", "gz", "rar", "pdf", "7z", "lib", "so", "db", "obj",
        "bmp", "ico", "qm", "icns", "jpeg", "res", "exp", "ilk", "deb",
    };

    /// <summary>用户在设置窗口里追加的自定义十六进制后缀（不带点，忽略大小写）</summary>
    private static HashSet<string> _custom = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>设置窗口保存后刷新自定义后缀表（去空白去点；空项忽略）</summary>
    /// <param name="exts">自定义后缀集合，如 exe、bin</param>
    public static void SetCustomExtensions(IEnumerable<string> exts)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in exts)
        {
            var e = raw.Trim().TrimStart('.').Trim();
            if (e.Length > 0) set.Add(e);
        }
        _custom = set;
    }

    /// <summary>把当前自定义后缀表读出来（设置窗口回填用，返回副本）</summary>
    public static string[] GetCustomExtensions() => System.Linq.Enumerable.ToArray(_custom);

    /// <summary>内置已知二进制后缀（设置窗口展示用）</summary>
    public static IEnumerable<string> BuiltinExtensions => HexExtensions;

    /// <summary>ND2 直接比较后缀字符串，大小写敏感；自定义表走忽略大小写</summary>
    /// <param name="path">文件路径（可含目录，只取最后一段的扩展名参与判断）</param>
    /// <returns>该路径的后缀是否命中已知二进制表；无扩展名或大小写不符均返回 false</returns>
    public static bool IsHexExtension(string path)
    {
        string ext = Path.GetExtension(path).TrimStart('.');
        return HexExtensions.Contains(ext) || _custom.Contains(ext);
    }

    /// <summary>
    /// 按「后缀名」（不含点，如 "png"）判定是否二进制——供目录查找按 QFileInfo::suffix() 口径过滤用
    /// （ND2 findwin.cpp:2744 binaryFiltre 传的是 fi.suffix()，不带点）。
    /// </summary>
    /// <param name="suffix">后缀名（不含点；无后缀传空串）</param>
    /// <returns>是否命中已知二进制后缀表</returns>
    public static bool IsHexSuffix(string suffix)
    {
        if (suffix.Length == 0) return false;
        string ext = suffix.TrimStart('.');
        return HexExtensions.Contains(ext) || _custom.Contains(ext);
    }
}
