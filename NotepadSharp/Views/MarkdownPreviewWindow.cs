using System.Windows;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;

namespace NotepadSharp.Views;

/// <summary>
/// Markdown 预览窗口：对应 ND2 的 <c>MarkdownView</c>（markdownview.h / markdownview.cpp / markdownview.ui）。
/// 参考实现是一个<strong>独立顶层窗口</strong>（QMainWindow，ccnotepad.cpp:1928 <c>new MarkdownView(this)</c>），
/// 且设了 <c>WA_DeleteOnClose</c>——用户点窗口自己的 ✕ 就关掉、QPointer 自动置空，下次点菜单再新建。
/// 这里照做：原生标题栏自带关闭按钮，Closed 事件通知宿主清引用。
/// 预览区用 WinForms WebBrowser 显示完整 HTML（Markdig 渲染 + 主题配色，由宿主传入）。
/// </summary>
public sealed class MarkdownPreviewWindow : Window
{
    /// <summary>承载 WebBrowser 的宿主（markdownview.ui:34 textEdit 的等价物）</summary>
    private readonly System.Windows.Forms.Integration.WindowsFormsHost _host = new();

    /// <summary>实际显示 HTML 的浏览器（markdownview.cpp 的 ui.textEdit 对应物；WebBrowser 比 QTextEdit 多吃完整 CSS）</summary>
    private readonly System.Windows.Forms.WebBrowser _browser =
        new() { ScriptErrorsSuppressed = true, AllowWebBrowserDrop = false };

    /// <summary>窗口被用户关闭（点 ✕ / Alt+F4）后触发；宿主收到后清掉引用，对应 ND2 的 WA_DeleteOnClose + QPointer 置空</summary>
    public event Action? ClosedByUser;

    /// <summary>
    /// 构造预览窗口（ND2 MarkdownView::MarkdownView，markdownview.cpp:62-71：只读预览区 + 内边距）。
    /// </summary>
    public MarkdownPreviewWindow()
    {
        Title = "Markdown 预览";
        Width = 560;
        Height = 640;
        MinWidth = 320;
        MinHeight = 240;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["BackgroundBrush"] as Brush;
        Foreground = Application.Current.Resources["TextBrush"] as Brush;

        _host.Child = _browser;
        // 预览区留出内边距，别让文字贴着窗口边缘（ND2 setDocumentMargin(16)，markdownview.cpp:67）
        Content = new Border { Padding = new Thickness(8), Child = _host };

        Closed += (_, _) => ClosedByUser?.Invoke();
    }

    /// <summary>
    /// 显示一段渲染好的 HTML，并按 ND2 的口径把文件名带进窗口标题
    /// （ccnotepad.cpp:1943-1950：<c>Markdown Preview - %1</c>，无文件名时只有「Markdown Preview」）。
    /// </summary>
    /// <param name="html">完整的 HTML 文档（宿主已按主题配色包好）</param>
    /// <param name="shortName">当前文档的文件名（仅用于标题）；空串则不带后缀</param>
    public void ShowHtml(string html, string shortName)
    {
        Title = shortName.Length == 0 ? "Markdown 预览" : $"Markdown 预览 - {shortName}";
        try
        {
            _browser.DocumentText = html;
        }
        catch
        {
            // 句柄尚未创建（窗口刚建好）时忽略；宿主稍后的刷新会补上
        }
    }
}
