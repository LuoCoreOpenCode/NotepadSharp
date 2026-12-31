using System.IO;
using System.Windows;
using System.Windows.Controls;
using NotepadSharp.Controls;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using MessageBox = System.Windows.MessageBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TabControl = System.Windows.Controls.TabControl;
using TabItem = System.Windows.Controls.TabItem;
using TextBox = System.Windows.Controls.TextBox;
using FolderDialog = System.Windows.Forms.FolderBrowserDialog;

namespace NotepadSharp.Views;

/// <summary>
/// 目录批量重命名窗口（ND2 <c>ReNameWin</c>，renamewin.cpp:79-458）：
/// 两个 tab ——「文件名」做加/删前缀、加/删后缀、文件名转小写/大写；
/// 「扩展名」把某种后缀批量改成目标后缀（可只处理指定旧后缀）。
/// 两页都带「处理子目录」勾选与目录选择，规则与 ND2 一致：
/// 操作只作用于「基本名」（去扩展名后的部分），改扩展名不碰没有后缀的文件。
/// </summary>
public sealed class RenameWindow : Window
{
    /// <summary>目录输入框</summary>
    private readonly TextBox _dirBox = new() { Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
    /// <summary>目录选择按钮旁边的进度/结果提示</summary>
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0), FontSize = 12 };

    // ---- 文件名 tab 的六个单选 + 对应输入框 ----
    /// <summary>加前缀</summary>
    private readonly RadioButton _addPrefix = new() { Content = "增加前缀", GroupName = "fnop" };
    /// <summary>删前缀</summary>
    private readonly RadioButton _delPrefix = new() { Content = "删除前缀", GroupName = "fnop" };
    /// <summary>加后缀（拼接在基本名末尾、扩展名之前）</summary>
    private readonly RadioButton _addSuffix = new() { Content = "增加后缀", GroupName = "fnop" };
    /// <summary>删后缀</summary>
    private readonly RadioButton _delSuffix = new() { Content = "删除后缀", GroupName = "fnop" };
    /// <summary>基本名转小写</summary>
    private readonly RadioButton _toLower = new() { Content = "文件名转小写", GroupName = "fnop" };
    /// <summary>基本名转大写</summary>
    private readonly RadioButton _toUpper = new() { Content = "文件名转大写", GroupName = "fnop" };
    /// <summary>加前缀文本</summary>
    private readonly TextBox _addPrefixBox = new() { Width = 200 };
    /// <summary>删前缀文本</summary>
    private readonly TextBox _delPrefixBox = new() { Width = 200 };
    /// <summary>加后缀文本</summary>
    private readonly TextBox _addSuffixBox = new() { Width = 200 };
    /// <summary>删后缀文本</summary>
    private readonly TextBox _delSuffixBox = new() { Width = 200 };

    // ---- 扩展名 tab ----
    /// <summary>目标扩展名输入框（可带点也可不带）</summary>
    private readonly TextBox _destExtBox = new() { Width = 200 };
    /// <summary>待处理的旧后缀筛选下拉（0=全部文件；其余为具体后缀；末项「自定义…」）</summary>
    private readonly ComboBox _extFilter = new() { Width = 200 };
    /// <summary>下拉里可选的常见后缀（不含「全部文件」「自定义…」）</summary>
    private static readonly string[] CommonExts =
        { ".txt", ".c", ".h", ".cpp", ".hpp", ".cs", ".java", ".py", ".js", ".json", ".xml", ".md", ".html", ".css", ".ini", ".log" };

    /// <summary>文件名 tab 的「处理子目录」</summary>
    private readonly CheckBox _fnChildDirs = new() { Content = "处理子目录" };
    /// <summary>扩展名 tab 的「处理子目录」</summary>
    private readonly CheckBox _extChildDirs = new() { Content = "处理子目录" };

    /// <summary>
    /// 构造窗口：顶部目录行 + 两个 tab + 底部状态提示；默认目录取当前文档所在目录。
    /// </summary>
    /// <param name="initialDir">初始目录（可为空）</param>
    public RenameWindow(string? initialDir)
    {
        // Esc 关闭（ND2 对所有工具窗统一 registerEscKeyShort，如 ccnotepad.cpp:9071/8428）
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; }
        };

        Title = "目录批量重命名";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        var foreground = Application.Current.Resources["TextBrush"] as Brush;

        if (!string.IsNullOrEmpty(initialDir)) _dirBox.Text = initialDir;

        // 目录行
        var dirRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var pick = new Button { Content = "选择目录…", Padding = new Thickness(10, 2, 10, 2) };
        pick.Click += (_, _) => PickDirectory();
        DockPanel.SetDock(pick, Dock.Right);
        dirRow.Children.Add(pick);
        dirRow.Children.Add(new TextBlock { Text = "目录：", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Width = 44 });
        dirRow.Children.Add(_dirBox);

        // TabControl：文件名 / 改扩展名
        var tabs = new TabControl();
        tabs.Items.Add(BuildNameTab(foreground));
        tabs.Items.Add(BuildExtTab(foreground));

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(dirRow, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(dirRow);
        root.Children.Add(_status);
        root.Children.Add(tabs);
        Content = root;
    }

    /// <summary>造一行「单选 + 文案 + 输入框」的组合，供文件名 tab 使用。</summary>
    private static StackPanel MakeRadioRow(RadioButton radio, TextBox box, Brush foreground)
    {
        radio.Foreground = foreground;
        radio.Margin = new Thickness(0, 0, 8, 0);
        radio.MinWidth = 110;
        box.Foreground = foreground;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(radio);
        row.Children.Add(box);
        return row;
    }

    /// <summary>搭「文件名」页：六个操作单选 + 对应输入框 + 子目录勾选 + 开始按钮。</summary>
    private TabItem BuildNameTab(Brush foreground)
    {
        var panel = new StackPanel { Margin = new Thickness(10) };
        panel.Children.Add(MakeRadioRow(_addPrefix, _addPrefixBox, foreground));
        panel.Children.Add(MakeRadioRow(_delPrefix, _delPrefixBox, foreground));
        panel.Children.Add(MakeRadioRow(_addSuffix, _addSuffixBox, foreground));
        panel.Children.Add(MakeRadioRow(_delSuffix, _delSuffixBox, foreground));
        panel.Children.Add(MakeRadioRow(_toLower, new TextBox { Visibility = Visibility.Collapsed }, foreground));
        panel.Children.Add(MakeRadioRow(_toUpper, new TextBox { Visibility = Visibility.Collapsed }, foreground));
        _fnChildDirs.Foreground = foreground;
        _fnChildDirs.Margin = new Thickness(0, 6, 0, 8);
        panel.Children.Add(_fnChildDirs);
        var start = new Button { Content = "开始", Width = 80, HorizontalAlignment = HorizontalAlignment.Right };
        start.Click += (_, _) => StartFileName();
        panel.Children.Add(start);
        _addPrefix.IsChecked = true;
        return new TabItem { Header = "文件名", Content = panel };
    }

    /// <summary>搭「改扩展名」页：目标后缀 + 旧后缀筛选 + 子目录勾选 + 开始按钮。</summary>
    private TabItem BuildExtTab(Brush foreground)
    {
        var panel = new StackPanel { Margin = new Thickness(10) };

        var destRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        destRow.Children.Add(new TextBlock { Text = "目标后缀：", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Width = 80 });
        _destExtBox.Foreground = foreground;
        destRow.Children.Add(_destExtBox);
        panel.Children.Add(destRow);

        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        filterRow.Children.Add(new TextBlock { Text = "待处理后缀：", Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Width = 80 });
        var options = new List<string> { "全部文件" };
        options.AddRange(CommonExts);
        options.Add("自定义…");
        _extFilter.ItemsSource = options;
        _extFilter.SelectedIndex = 0;
        _extFilter.SelectionChanged += (_, _) =>
        {
            if (_extFilter.SelectedIndex != options.Count - 1) return;
            var text = Prompt.ShowInputDialog(this, "自定义后缀", "输入要处理的旧后缀（如 .bak）", ".bak");
            if (!string.IsNullOrWhiteSpace(text))
            {
                var list = options.ToList();
                list.Insert(options.Count - 1, text.Trim());
                options = list;
                _extFilter.ItemsSource = options;
                _extFilter.SelectedIndex = options.IndexOf(text.Trim());
            }
            else
            {
                _extFilter.SelectedIndex = 0;
            }
        };
        _extFilter.Foreground = foreground;
        filterRow.Children.Add(_extFilter);
        panel.Children.Add(filterRow);

        _extChildDirs.Foreground = foreground;
        _extChildDirs.Margin = new Thickness(0, 6, 0, 8);
        panel.Children.Add(_extChildDirs);
        var start = new Button { Content = "开始", Width = 80, HorizontalAlignment = HorizontalAlignment.Right };
        start.Click += (_, _) => StartExtChange();
        panel.Children.Add(start);
        return new TabItem { Header = "改扩展名", Content = panel };
    }

    /// <summary>弹目录选择框并回填。</summary>
    private void PickDirectory()
    {
        using var dlg = new FolderDialog { Description = "选择要批量重命名的目录", UseDescriptionForTitle = true };
        if (Directory.Exists(_dirBox.Text)) dlg.SelectedPath = _dirBox.Text;
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            _dirBox.Text = dlg.SelectedPath;
    }

    /// <summary>枚举目录（可选包含子目录）下的全部文件。</summary>
    /// <param name="dir">根目录</param>
    /// <param name="childDirs">是否递归子目录</param>
    /// <returns>文件完整路径序列</returns>
    private static IEnumerable<string> EnumerateFiles(string dir, bool childDirs)
    {
        var option = childDirs ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        try { return Directory.EnumerateFiles(dir, "*", option).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>
    /// 「文件名」页开始：按选中的那一种操作对基本名做变换后重命名，统计处理数与失败数。
    /// 核对 ND2 语义：前缀/后缀删除都要求「基本名不等于要删的串」；变换后名字没变的不计入。
    /// </summary>
    private void StartFileName()
    {
        string dir = _dirBox.Text.Trim();
        if (dir.Length == 0)
        {
            MessageBox.Show(this, "请先选择目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int type;
        string fix;
        if (_addPrefix.IsChecked == true) { type = 0; fix = _addPrefixBox.Text; if (fix.Length == 0) { Warn("请输入要添加的前缀"); return; } }
        else if (_delPrefix.IsChecked == true) { type = 1; fix = _delPrefixBox.Text; if (fix.Length == 0) { Warn("请输入要删除的前缀"); return; } }
        else if (_addSuffix.IsChecked == true) { type = 2; fix = _addSuffixBox.Text; if (fix.Length == 0) { Warn("请输入要添加的后缀"); return; } }
        else if (_delSuffix.IsChecked == true) { type = 3; fix = _delSuffixBox.Text; if (fix.Length == 0) { Warn("请输入要删除的后缀"); return; } }
        else if (_toLower.IsChecked == true) { type = 4; fix = string.Empty; }
        else if (_toUpper.IsChecked == true) { type = 5; fix = string.Empty; }
        else { Warn("请先选择一个操作。"); return; }

        int touched = 0, failed = 0;
        foreach (var oldPath in EnumerateFiles(dir, _fnChildDirs.IsChecked == true))
        {
            string folder = Path.GetDirectoryName(oldPath) ?? dir;
            string baseName = Path.GetFileNameWithoutExtension(oldPath);
            string ext = Path.GetExtension(oldPath);   // 含点，空串表示无扩展名

            string? newBase = type switch
            {
                0 => fix + baseName,
                1 => baseName.StartsWith(fix, StringComparison.Ordinal) && baseName != fix ? baseName.Substring(fix.Length) : null,
                2 => baseName + fix,
                3 => baseName.EndsWith(fix, StringComparison.Ordinal) && baseName != fix ? baseName.Substring(0, baseName.Length - fix.Length) : null,
                4 => baseName.ToLowerInvariant(),
                5 => baseName.ToUpperInvariant(),
                _ => null,
            };
            if (newBase == null) continue;
            string newPath = Path.Combine(folder, newBase + ext);
            if (newPath == oldPath) continue;

            try
            {
                File.Move(oldPath, newPath);
                touched++;
            }
            catch
            {
                failed++;
                touched++;
            }
        }
        string summary = $"处理完成，共处理 {touched} 个文件，失败 {failed} 个";
        _status.Text = summary;
        MessageBox.Show(this, summary, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>
    /// 「改扩展名」页开始：把每个（命中后缀筛选的）有扩展名文件的后缀换成目标后缀。
    /// 没有扩展名的文件不动（ND2 getNewName 直接返回空）；目标后缀去掉开头的点。
    /// </summary>
    private void StartExtChange()
    {
        string dir = _dirBox.Text.Trim();
        string destExt = _destExtBox.Text.Trim();
        if (dir.Length == 0 || destExt.Length == 0)
        {
            MessageBox.Show(this, "请选择目录并输入目标后缀。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (destExt.StartsWith('.')) destExt = destExt.Substring(1);

        string? filterExt = _extFilter.SelectedIndex > 0 ? _extFilter.SelectedItem as string : null;
        if (filterExt != null && filterExt.StartsWith('.')) filterExt = filterExt.Substring(1);

        int touched = 0, failed = 0;
        foreach (var oldPath in EnumerateFiles(dir, _extChildDirs.IsChecked == true))
        {
            string oldExt = Path.GetExtension(oldPath);
            if (oldExt.Length == 0) continue;                         // 没有后缀名不改
            if (!string.IsNullOrEmpty(filterExt) &&
                !oldExt.TrimStart('.').Equals(filterExt, StringComparison.Ordinal)) continue;

            string newPath = oldPath.Substring(0, oldPath.Length - oldExt.Length) + "." + destExt;
            if (newPath == oldPath) continue;
            try
            {
                File.Move(oldPath, newPath);
            }
            catch
            {
                failed++;
            }
            touched++;
        }
        string summary = $"处理完成，共处理 {touched} 个文件，失败 {failed} 个";
        _status.Text = summary;
        MessageBox.Show(this, summary, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>统一的警告提示。</summary>
    private void Warn(string text)
        => MessageBox.Show(this, text, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
}
