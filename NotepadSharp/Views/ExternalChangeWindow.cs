using System.Windows;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace NotepadSharp.Views;

/// <summary>外部变更提示框的三个出口（对应 ND2 checkRoladFile 的 Yes[Reload]/No[Drop]/Tailf）。</summary>
public enum ExternalChangeAction
{
    /// <summary>重新载入磁盘内容（放弃本地未保存改动）</summary>
    Reload,
    /// <summary>保留本地内容、忽略这次磁盘变更</summary>
    Ignore,
    /// <summary>打开 Tailf 跟随：之后文件每次变化都自动重载并滚到末尾</summary>
    Tailf,
}

/// <summary>
/// 「文件在磁盘上被其他程序修改」提示框：在原来的「是/否」之外补上 ND2 的第三个按钮「Tailf」。
/// 三按钮：重新载入（默认）/ 忽略 / Tailf 跟随；直接关窗与 Esc 都归到「忽略」，与原先选「否」一致。
/// </summary>
public sealed class ExternalChangeWindow : Window
{
    /// <summary>用户选择；默认忽略</summary>
    private ExternalChangeAction _result = ExternalChangeAction.Ignore;

    /// <summary>
    /// 构造提示框。
    /// </summary>
    /// <param name="displayName">文档显示名（标签标题）</param>
    /// <param name="dirty">是否有未保存改动（决定措辞）</param>
    private ExternalChangeWindow(string displayName, bool dirty)
    {
        Title = "外部变更";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        var foreground = Application.Current.Resources["TextBrush"] as Brush;

        string message = dirty
            ? $"\"{displayName}\" 在磁盘上已被其他程序修改，且你当前有未保存的改动。\n\n" +
              "「重新载入」= 放弃你的改动，从磁盘重新载入\n「忽略」= 保留当前内容，忽略这次变更\n「Tailf」= 之后自动跟随该文件的每次变化"
            : $"\"{displayName}\" 在磁盘上已被其他程序修改。\n\n是否重新载入最新内容？";

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = foreground,
            Margin = new Thickness(16, 16, 16, 12),
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12, 0, 12, 12),
        };
        var reload = new Button { Content = "重新载入", Width = 88, Margin = new Thickness(4), IsDefault = true };
        var tailf = new Button { Content = "Tailf", Width = 88, Margin = new Thickness(4), ToolTip = "开启 Tailf 跟随，自动重载并滚到末尾" };
        var ignore = new Button { Content = "忽略", Width = 88, Margin = new Thickness(4), IsCancel = true };
        reload.Click += (_, _) => { _result = ExternalChangeAction.Reload; Close(); };
        tailf.Click += (_, _) => { _result = ExternalChangeAction.Tailf; Close(); };
        ignore.Click += (_, _) => { _result = ExternalChangeAction.Ignore; Close(); };

        buttons.Children.Add(reload);
        buttons.Children.Add(tailf);
        buttons.Children.Add(ignore);

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(text);
        Content = root;
    }

    /// <summary>
    /// 模态弹出，返回用户选择。
    /// </summary>
    /// <param name="owner">主窗口</param>
    /// <param name="displayName">文档显示名</param>
    /// <param name="dirty">是否有未保存改动</param>
    /// <returns>三个动作之一；未点按钮关闭时为 Ignore</returns>
    public static ExternalChangeAction Ask(Window owner, string displayName, bool dirty)
    {
        var dlg = new ExternalChangeWindow(displayName, dirty);
        if (owner.IsVisible) dlg.Owner = owner;
        dlg.ShowDialog();
        return dlg._result;
    }
}
