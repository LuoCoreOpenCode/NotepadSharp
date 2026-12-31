using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NotepadSharp.Controls;
using NotepadSharp.Services;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListView = System.Windows.Controls.ListView;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;
using MessageBox = System.Windows.MessageBox;
using FolderDialog = System.Windows.Forms.FolderBrowserDialog;

namespace NotepadSharp.Views;

/// <summary>
/// 目录批量转码窗口（ND2 <c>EncodeConvert</c>，encodeconvert.cpp / encodeconvert.ui）：
/// 选目录 → 后台扫描并按后缀白名单列出每个文件的「路径 / 大小 / 原编码 / 目标编码 / 转换结果」，
/// 原编码与目标编码相同的跳过并标 <c>already ignore</c>，完成后日志区给出统计。
/// 与 ND2 的差异：目标编码下拉用的是本项目 EncodingService 的编码表（含 GB18030/Big5 等），
/// 不单独维护一份 Qt 编码枚举。
/// </summary>
public sealed class EncodeConvertWindow : Window
{
    /// <summary>列表一行：一个待/已转码的文件。实现 INotifyPropertyChanged 以便后台扫描后逐行刷新。</summary>
    private sealed class EncodeItem : INotifyPropertyChanged
    {
        /// <summary>文件绝对路径</summary>
        public string FilePath { get; init; } = string.Empty;
        /// <summary>路径列（直接显示完整路径）</summary>
        public string Path => FilePath;
        /// <summary>大小列（字节数）</summary>
        public string SizeText { get; init; } = string.Empty;
        /// <summary>原编码显示名（扫描时探测得出）</summary>
        public string SourceEncoding { get; set; } = string.Empty;
        /// <summary>目标编码显示名（按当前下拉填，转码前会再同步一次）</summary>
        public string TargetEncoding { get; set; } = string.Empty;
        /// <summary>转换结果：空串=待处理、already ignore、转换成功、失败：原因</summary>
        public string Result { get; set; } = string.Empty;
        /// <summary>扫描时检测到的原代码页与 BOM（转码时直接复用，不二次探测）</summary>
        public int SourceCodePage { get; set; }
        /// <summary>扫描时检测到的原 BOM 标志</summary>
        public bool SourceBom { get; set; }

        /// <summary>属性变化通知，ListView 绑定即可刷新</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>触发属性变化通知（反射属性名传给 WPF 绑定）</summary>
        /// <param name="name">变化的属性名（由调用方用 nameof 传）</param>
        public void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>目标编码候选（显示名 / 代码页 / 是否带 BOM）；顺序与 ND2 下拉一致</summary>
    private static readonly EncodingOption[] TargetEncodings =
    {
        new("UTF8", EncodingService.CpUtf8, false),
        new("UTF8 BOM", EncodingService.CpUtf8, true),
        new("UTF16-LE", EncodingService.CpUtf16Le, true),
        new("UTF16-BE", EncodingService.CpUtf16Be, true),
        new("GBK", EncodingService.CpGbk, false),
        new("GB18030", EncodingService.CpGb18030, false),
        new("Big5", EncodingService.CpBig5, false),
    };

    /// <summary>「已知文本类型」后缀白名单（对应 ND2 DocTypeListView 的支持后缀）</summary>
    private static readonly HashSet<string> KnownTextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".c", ".h", ".cpp", ".hpp", ".cc", ".cs", ".java", ".py", ".js", ".ts", ".jsx", ".tsx",
        ".json", ".xml", ".html", ".htm", ".css", ".sql", ".md", ".yaml", ".yml", ".ini", ".cfg",
        ".conf", ".log", ".csv", ".bat", ".cmd", ".sh", ".ps1", ".go", ".rs", ".php", ".rb", ".lua",
        ".csproj", ".sln", ".props", ".targets", ".xaml", ".axaml", ".toml", ".diff", ".patch", ".tex",
        ".asm", ".s", ".v", ".vhd", ".f90", ".pas", ".kt", ".swift", ".pl",
    };

    /// <summary>目录输入框（可拖入或手填，也可点「选择目录…」）</summary>
    private readonly TextBox _dirBox = new() { Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>文件后缀筛选下拉：0=全部文件 1=已知文本类型 2=自定义</summary>
    private readonly ComboBox _extCombo = new() { Width = 190, ItemsSource = new[] { "全部文件 (*.*)", "已知文本类型", "自定义…" }, SelectedIndex = 1 };
    /// <summary>自定义后缀集合（选「自定义…」后填）</summary>
    private HashSet<string> _customExts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>目标编码下拉</summary>
    private readonly ComboBox _targetCombo = new() { Width = 150, ItemsSource = TargetEncodings.Select(e => e.Display).ToArray(), SelectedIndex = 0 };
    /// <summary>结果表数据源</summary>
    private readonly ObservableCollection<EncodeItem> _items = new();
    /// <summary>底部日志区</summary>
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, Height = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap };
    /// <summary>「开始」按钮（扫描/转换进行中禁用）</summary>
    private readonly Button _startButton;
    /// <summary>是否已有进行中的后台任务</summary>
    private bool _busy;

    /// <summary>
    /// 构造批量转码窗口：搭界面、不读磁盘；目录默认取当前文档所在目录。
    /// </summary>
    /// <param name="initialDir">初始目录（可为空）</param>
    public EncodeConvertWindow(string? initialDir)
    {
        // Esc 关闭（ND2 对所有工具窗统一 registerEscKeyShort，如 ccnotepad.cpp:9071/8428）
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; }
        };

        Title = "目录批量转换编码";
        Width = 900;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        var foreground = Application.Current.Resources["TextBrush"] as Brush;

        if (!string.IsNullOrEmpty(initialDir)) _dirBox.Text = initialDir;

        // 第 1 行：目录选择
        var dirRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var pickDir = new Button { Content = "选择目录…", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
        pickDir.Click += (_, _) => PickDirectory();
        DockPanel.SetDock(pickDir, Dock.Right);
        dirRow.Children.Add(pickDir);
        dirRow.Children.Add(new TextBlock { Text = "目录：", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Width = 60 });
        dirRow.Children.Add(_dirBox);

        // 第 2 行：后缀筛选 + 目标编码 + 动作按钮
        var optRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _startButton = new Button { Content = "开始", Width = 76, Margin = new Thickness(8, 0, 0, 0) };
        _startButton.Click += async (_, _) => await StartAsync();
        var close = new Button { Content = "关闭", Width = 76, Margin = new Thickness(6, 0, 0, 0) };
        close.Click += (_, _) => Close();
        actions.Children.Add(_startButton);
        actions.Children.Add(close);
        DockPanel.SetDock(actions, Dock.Right);
        optRow.Children.Add(actions);

        var defRow = new StackPanel { Orientation = Orientation.Horizontal };
        defRow.Children.Add(new TextBlock { Text = "文件类型：", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Width = 60 });
        _extCombo.Margin = new Thickness(0, 0, 10, 0);
        _extCombo.SelectionChanged += (_, _) =>
        {
            if (_extCombo.SelectedIndex == 2) AskCustomExts();
        };
        defRow.Children.Add(_extCombo);
        defRow.Children.Add(new TextBlock { Text = "转换到编码：", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        defRow.Children.Add(_targetCombo);
        optRow.Children.Add(defRow);

        // 结果表：5 列
        var list = new ListView { ItemsSource = _items, Margin = new Thickness(0, 0, 0, 6) };
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "路径 (filePath)", Width = 430, DisplayMemberBinding = new System.Windows.Data.Binding("Path") });
        grid.Columns.Add(new GridViewColumn { Header = "大小 (file size)", Width = 90, DisplayMemberBinding = new System.Windows.Data.Binding("SizeText") });
        grid.Columns.Add(new GridViewColumn { Header = "原编码 (file code)", Width = 110, DisplayMemberBinding = new System.Windows.Data.Binding("SourceEncoding") });
        grid.Columns.Add(new GridViewColumn { Header = "目标编码 (convert code)", Width = 110, DisplayMemberBinding = new System.Windows.Data.Binding("TargetEncoding") });
        grid.Columns.Add(new GridViewColumn { Header = "转换结果 (convert result)", Width = 160, DisplayMemberBinding = new System.Windows.Data.Binding("Result") });
        list.View = grid;
        // 右键：在资源管理器中显示
        var menu = new ContextMenu();
        var showInExplorer = new MenuItem { Header = "在资源管理器中显示" };
        showInExplorer.Click += (_, _) =>
        {
            if (list.SelectedItem is EncodeItem it)
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{it.FilePath}\"");
        };
        menu.Items.Add(showInExplorer);
        list.ContextMenu = menu;
        list.MouseDoubleClick += (_, _) =>
        {
            if (list.SelectedItem is EncodeItem it)
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{it.FilePath}\"");
        };

        var root = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(dirRow, Dock.Top);
        DockPanel.SetDock(optRow, Dock.Top);
        DockPanel.SetDock(_log, Dock.Bottom);
        root.Children.Add(dirRow);
        root.Children.Add(optRow);
        root.Children.Add(_log);
        root.Children.Add(list);
        Content = root;
    }

    /// <summary>选择目录并立刻触发一次扫描回填（与 ND2 选目录即扫描一致）。</summary>
    private async void PickDirectory()
    {
        using var dlg = new FolderDialog { Description = "选择要批量转换编码的目录", UseDescriptionForTitle = true };
        if (Directory.Exists(_dirBox.Text)) dlg.SelectedPath = _dirBox.Text;
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _dirBox.Text = dlg.SelectedPath;
        await ScanAsync();
    }

    /// <summary>弹输入框让用户填自定义后缀（冒号分隔，带点），填完切回自定义档。</summary>
    private void AskCustomExts()
    {
        var text = Prompt.ShowInputDialog(this, "自定义后缀", "输入文件后缀（用冒号分隔，例如 .h:.cpp）", ".h:.cpp");
        if (string.IsNullOrWhiteSpace(text))
        {
            _extCombo.SelectedIndex = 1;
            return;
        }
        ParseCustomExts(text);
        Log($"已设置自定义后缀：[{string.Join(", ", _customExts)}]");
    }

    /// <summary>把「.h:.cpp」形式的输入解析成后缀集合（没写点的补点，统一小写比较）。</summary>
    /// <param name="text">用户输入的后缀串</param>
    private void ParseCustomExts(string text)
    {
        _customExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split(new[] { ':', ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var ext = raw.Trim();
            if (!ext.StartsWith('.')) ext = "." + ext;
            _customExts.Add(ext);
        }
    }

    /// <summary>判断一个路径是否符合当前后缀筛选。</summary>
    /// <param name="path">文件完整路径</param>
    /// <returns>true 表示纳入处理范围</returns>
    private bool MatchesFilter(string path)
    {
        string ext = Path.GetExtension(path);
        return _extCombo.SelectedIndex switch
        {
            0 => true,
            1 => KnownTextExts.Contains(ext),
            _ => _customExts.Count == 0 || _customExts.Contains(ext),
        };
    }

    /// <summary>取当前目标编码选项。</summary>
    private EncodingOption SelectedTarget => TargetEncodings[Math.Max(0, _targetCombo.SelectedIndex)];

    /// <summary>往底部日志区追加一行并滚到末尾。</summary>
    /// <param name="line">日志文本</param>
    private void Log(string line)
    {
        _log.AppendText(line + Environment.NewLine);
        _log.ScrollToEnd();
    }

    /// <summary>后台扫描目录：枚举匹配文件、探测原编码、回填结果表（ND2 的「拖目录即后台异步扫描并回填」）。</summary>
    private async Task ScanAsync()
    {
        if (_busy) return;
        string dir = _dirBox.Text.Trim();
        if (!Directory.Exists(dir))
        {
            MessageBox.Show(this, "请先选择一个存在的目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _busy = true;
        _startButton.IsEnabled = false;
        _items.Clear();
        var known = KnownTextExts;
        int mode = _extCombo.SelectedIndex;
        var custom = new HashSet<string>(_customExts, StringComparer.OrdinalIgnoreCase);

        try
        {
            Log($"开始扫描：{dir}");
            var found = await Task.Run(() =>
            {
                var files = new List<(string Path, long Size)>();
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        string e = Path.GetExtension(f);
                        bool ok = mode switch
                        {
                            0 => true,
                            1 => known.Contains(e),
                            _ => custom.Count == 0 || custom.Contains(e),
                        };
                        if (!ok) continue;
                        try { files.Add((f, new FileInfo(f).Length)); } catch { }
                    }
                }
                catch { }
                return files;
            });
            Log($"扫描完成：匹配 {found.Count} 个文件");
            foreach (var (path, size) in found)
            {
                var item = new EncodeItem
                {
                    FilePath = path,
                    SizeText = size.ToString(),
                    TargetEncoding = SelectedTarget.Display,
                };
                _items.Add(item);
                // 探测原编码比较吃 IO，放后台单文件读
                try
                {
                    byte[] bytes = await Task.Run(() => File.ReadAllBytes(path));
                    var (cp, bom) = EncodingService.Detect(bytes);
                    item.SourceCodePage = cp;
                    item.SourceBom = bom;
                    item.SourceEncoding = EncodingService.GetDisplayName(cp, bom);
                    item.Notify(nameof(EncodeItem.SourceEncoding));
                }
                catch (Exception ex)
                {
                    item.SourceEncoding = "读取失败";
                    item.Result = "失败：" + ex.Message;
                    item.Notify(nameof(EncodeItem.SourceEncoding));
                    item.Notify(nameof(EncodeItem.Result));
                }
            }
            Log($"已回填 {_items.Count} 行原编码");
        }
        finally
        {
            _busy = false;
            _startButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 「开始」：没扫过就先扫；然后逐文件把检测到的编码解码、按目标编码重写。
    /// 原编码与目标一致的文件标 <c>already ignore</c> 跳过；结果写回各行的「转换结果」列并进日志。
    /// </summary>
    private async Task StartAsync()
    {
        if (_busy) return;
        if (_items.Count == 0)
        {
            await ScanAsync();
            if (_items.Count == 0) return;
        }

        var target = SelectedTarget;
        _busy = true;
        _startButton.IsEnabled = false;

        // 先把当前下拉的目标编码回填到所有行（用户可能在扫描后改了目标）
        foreach (var it in _items)
        {
            it.TargetEncoding = target.Display;
            it.Notify(nameof(EncodeItem.TargetEncoding));
        }

        int done = 0, converted = 0, ignored = 0, failed = 0;
        try
        {
            foreach (var it in _items.ToList())
            {
                if (it.SourceEncoding == "读取失败") { failed++; continue; }
                if (it.SourceCodePage == target.CodePage && it.SourceBom == target.Bom)
                {
                    it.Result = "already ignore";
                    ignored++;
                }
                else
                {
                    try
                    {
                        byte[] bytes = await Task.Run(() => File.ReadAllBytes(it.FilePath));
                        string text = EncodingService.Decode(bytes, it.SourceCodePage, stripBom: true);
                        await Task.Run(() => EncodingService.WriteFile(it.FilePath, text, target.CodePage, target.Bom));
                        it.Result = "转换成功";
                        converted++;
                    }
                    catch (Exception ex)
                    {
                        it.Result = "失败：" + ex.Message;
                        failed++;
                    }
                }
                it.Notify(nameof(EncodeItem.Result));
                done++;
                if (done % 50 == 0) Log($"进度：{done}/{_items.Count}");
            }
            Log($"转换完成：共 {_items.Count} 个文件，成功 {converted}，跳过 {ignored}，失败 {failed}");
        }
        finally
        {
            _busy = false;
            _startButton.IsEnabled = true;
        }
    }
}
