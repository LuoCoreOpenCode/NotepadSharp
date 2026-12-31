using System.IO;
using System.Windows;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Dock = System.Windows.Controls.Dock;
using Application = System.Windows.Application;

namespace NotepadSharp.Views;

/// <summary>
/// 插件管理器（ND2 <c>PluginMgr</c>，pluginmgr.cpp / pluginmgr.ui）：
/// 一张五行表格（名称 / 版本 / 作者 / 说明 / 路径）列出 plugins 目录下的全部插件，
/// 底部「打开插件目录」按钮（pluginmgr.ui:72 pluginDirBt）。
/// 窗口形态照 ND2 slot_pluginMgr（ccnotepad.cpp:1722-1729）：非模态、WA_DeleteOnClose、
/// 每次点菜单新建；Esc 关闭与所有工具窗一致（registerEscKeyShort）。
/// ND2 扫描程序目录下 plugin 文件夹（ccnotepad.cpp:1735-1742 loadPluginLib），
/// 这里同口径扫 plugins 目录下的 *.dll。
/// </summary>
public sealed class PluginManagerWindow : Window
{
    /// <summary>插件目录：程序目录下的 plugins 子目录（ND2 是 ./plugin）</summary>
    public static string PluginDir
    {
        get
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "plugins");
            try
            {
                // 目录不存在就建（ND2 loadPluginLib 用 QDir::cd 失败后同样会要求先建目录）
                Directory.CreateDirectory(dir);
            }
            catch
            {
                // 建不出来（无权限等）就退回程序目录，扫描照样进行
                return AppContext.BaseDirectory;
            }
            return dir;
        }
    }

    /// <summary>
    /// 构造插件管理器并扫描插件目录（ND2 PluginMgr::init，pluginmgr.cpp:16-40：
    /// 逐行填 名称/版本/作者/说明/路径 五列）。
    /// </summary>
    public PluginManagerWindow()
    {
        Title = "插件管理";
        Width = 720;
        Height = 420;
        MinWidth = 520;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        Foreground = Application.Current.Resources["TextBrush"] as Brush;

        // 五列表格（pluginmgr.ui:28-55 的列头 Name/Version/Auther/Comment/Path）
        var grid = new System.Windows.Controls.DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Background = Application.Current.Resources["BackgroundBrush"] as Brush,
            Foreground = Application.Current.Resources["TextBrush"] as Brush,
            BorderBrush = Application.Current.Resources["BorderBrush"] as Brush,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            ItemsSource = ScanPlugins(),
        };
        grid.Columns.Add(new System.Windows.Controls.DataGridTextColumn
            { Header = "名称", Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new System.Windows.Controls.DataGridTextColumn
            { Header = "版本", Binding = new System.Windows.Data.Binding("Version"), Width = 90 });
        grid.Columns.Add(new System.Windows.Controls.DataGridTextColumn
            { Header = "作者", Binding = new System.Windows.Data.Binding("Author"), Width = 110 });
        grid.Columns.Add(new System.Windows.Controls.DataGridTextColumn
            { Header = "说明", Binding = new System.Windows.Data.Binding("Comment"), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new System.Windows.Controls.DataGridTextColumn
            { Header = "路径", Binding = new System.Windows.Data.Binding("Path"), Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) });

        // 底部按钮条：右侧「打开插件目录」（ND2 slot_openPluginDir：showFileInExplorer）
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        var openDir = new Button
        {
            Content = "打开插件目录",
            Padding = new Thickness(10, 3, 10, 3),
        };
        DockPanel.SetDock(openDir, Dock.Right);
        openDir.Click += (_, _) => TryOpenPluginDir();
        buttons.Children.Add(openDir);

        Content = new DockPanel { Margin = new Thickness(10), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Bottom);
        ((DockPanel)Content).Children.Add(buttons);
        ((DockPanel)Content).Children.Add(grid);

        // Esc 关闭（ND2 对工具窗统一 registerEscKeyShort）
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; }
        };
    }

    /// <summary>扫描插件目录下的 *.dll，一行一个（无插件时表格为空，与 ND2 全新安装时一致）</summary>
    /// <returns>插件行集合</returns>
    private System.Collections.Generic.IList<PluginRow> ScanPlugins()
    {
        var rows = new System.Collections.Generic.List<PluginRow>();
        try
        {
            var dir = PluginDir;
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.GetFiles(dir, "*.dll"))
                {
                    string version = string.Empty;
                    string comment = string.Empty;
                    try
                    {
                        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(file);
                        version = info.FileVersion ?? string.Empty;
                        comment = info.FileDescription ?? string.Empty;
                    }
                    catch
                    {
                        // 读不到版本信息的 dll 留空即可
                    }
                    rows.Add(new PluginRow
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        Version = version,
                        Author = string.Empty,
                        Comment = comment,
                        Path = file,
                    });
                }
            }
        }
        catch
        {
            // 目录读不了就给空表
        }
        return rows;
    }

    /// <summary>在资源管理器里打开插件目录（ND2 slot_openPluginDir → showFileInExplorer）</summary>
    private static void TryOpenPluginDir()
    {
        try
        {
            System.Diagnostics.Process.Start("explorer.exe", PluginDir);
        }
        catch
        {
            // 打不开（无 shell 环境）就静默
        }
    }

    /// <summary>表格一行：一个插件</summary>
    public sealed class PluginRow
    {
        /// <summary>插件名（ND2 NDD_PROC_DATA.m_strPlugName）</summary>
        public string Name { get; init; } = string.Empty;
        /// <summary>版本（m_version）</summary>
        public string Version { get; init; } = string.Empty;
        /// <summary>作者（m_strAuther）</summary>
        public string Author { get; init; } = string.Empty;
        /// <summary>说明（m_strComment）</summary>
        public string Comment { get; init; } = string.Empty;
        /// <summary>文件路径（m_strFilePath）</summary>
        public string Path { get; init; } = string.Empty;
    }
}
