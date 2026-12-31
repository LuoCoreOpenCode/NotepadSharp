using System;
using System.IO;

namespace NotepadSharp.Services;

/// <summary>
/// 十六进制视图的分页 IO：对应 ND2 <c>HexFileMgr</c>（filemanager.h:33-63、filemanager.cpp:696-756）。
/// 小于等于 <see cref="OneTimeReadMax"/> 字节的文件一次性全部读入内存（<c>LITTLE_FILE_MAX</c> = 1024000），
/// 更大的文件按 <see cref="PageBytes"/>（4096 字节，<c>ONE_PAGE_BYTES</c>）为页 seek 读取。
/// 本类只做「读一页」这一件事，当前页游标记在 <see cref="Models.Document.HexOffset"/> 上。
/// </summary>
public sealed class HexPager
{
    /// <summary>每页字节数（ND2 ONE_PAGE_BYTES = 4096）；每行 16 字节即一页 256 行</summary>
    public const int PageBytes = 4096;

    /// <summary>小于等于该大小的文件一次性全读，避免来回 seek（ND2 LITTLE_FILE_MAX）</summary>
    public const long OneTimeReadMax = 1024000;

    /// <summary>十六进制视图每行显示的字节数</summary>
    public const int BytesPerLine = 16;

    /// <summary>文件路径</summary>
    public string FilePath { get; }

    /// <summary>文件总字节数</summary>
    public long FileSize { get; }

    /// <summary>是否走「一次性全读」路径（小文件）</summary>
    public bool OneTimeRead { get; }

    /// <summary>小文件一次性读入的完整字节；大文件为 null</summary>
    private readonly byte[]? _allBytes;

    /// <summary>为大文件保持打开的只读文件流；小文件为 null</summary>
    private FileStream? _stream;

    /// <summary>
    /// 打开一个十六进制文件并准备分页读取。文件不存在会抛 <see cref="FileNotFoundException"/>。
    /// </summary>
    /// <param name="filePath">要读取的二进制文件绝对路径</param>
    public HexPager(string filePath)
    {
        FilePath = filePath;
        var info = new FileInfo(filePath);
        FileSize = info.Length;
        OneTimeRead = FileSize <= OneTimeReadMax;
        if (OneTimeRead)
        {
            _allBytes = File.ReadAllBytes(filePath);
        }
        else
        {
            _stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
    }

    /// <summary>
    /// 读取以 <paramref name="offset"/> 开头的一页字节（最多 <see cref="PageBytes"/> 字节）。
    /// offset 越界时返回空数组，由调用方决定是否夹紧。
    /// </summary>
    /// <param name="offset">页首字节偏移（0 基）</param>
    /// <returns>该页实际读到的字节；已到文件尾时为短页或空数组</returns>
    public byte[] ReadPage(long offset)
    {
        if (offset < 0 || offset >= FileSize) return Array.Empty<byte>();

        int want = (int)Math.Min(PageBytes, FileSize - offset);
        if (OneTimeRead)
        {
            byte[] page = new byte[want];
            Buffer.BlockCopy(_allBytes!, (int)offset, page, 0, want);
            return page;
        }

        try
        {
            _stream!.Seek(offset, SeekOrigin.Begin);
            byte[] buf = new byte[want];
            int read = 0;
            while (read < want)
            {
                int n = _stream.Read(buf, read, want - read);
                if (n <= 0) break;
                read += n;
            }
            if (read == want) return buf;
            byte[] shortPage = new byte[read];
            Buffer.BlockCopy(buf, 0, shortPage, 0, read);
            return shortPage;
        }
        catch
        {
            // 文件被占用/截断等：返回空页，让界面显示空内容而不是崩
            return Array.Empty<byte>();
        }
    }

    /// <summary>
    /// 渲染某一页为「地址 | 十六进制 | ASCII」三栏文本。地址栏位数按文件总长选：
    /// 不超过 4GB 用 8 位十六进制，超过用 12 位（对应 ND2 的 <c>%08llX</c> / <c>%012llX</c> 分支）。
    /// </summary>
    /// <param name="bytes">该页的实际字节（短页也行）</param>
    /// <param name="baseOffset">该页首字节在文件里的偏移，用于地址列与 ASCII 列定位</param>
    /// <param name="fileSize">文件总长度（决定地址列宽度）</param>
    /// <returns>多行十六进制文本，行间以 \n 分隔</returns>
    public static string RenderPage(byte[] bytes, long baseOffset, long fileSize)
    {
        int addrWidth = fileSize > 0xFFFFFFFFL ? 12 : 8;
        var sb = new System.Text.StringBuilder(bytes.Length * 4 + 64);
        for (int i = 0; i < bytes.Length; i += BytesPerLine)
        {
            int count = Math.Min(BytesPerLine, bytes.Length - i);
            sb.Append((baseOffset + i).ToString(addrWidth == 12 ? "X12" : "X8")).Append("  ");

            for (int j = 0; j < BytesPerLine; j++)
            {
                sb.Append(j < count ? bytes[i + j].ToString("X2") : "  ");
                sb.Append(j == 7 ? "   " : " ");
            }

            sb.Append(' ');
            for (int j = 0; j < count; j++)
            {
                byte b = bytes[i + j];
                sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>释放大文件路径上保持的只读流（小文件无资源要释放）</summary>
    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
