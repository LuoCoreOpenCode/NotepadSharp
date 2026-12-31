using System.Windows;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using MessageBox = System.Windows.MessageBox;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace NotepadSharp.Views;

/// <summary>
/// 进度提示窗（对应 ND2 的 <c>ProgressWin</c>，progresswin.cpp / progresswin.ui）：
/// 一行可更新的说明文字 + 进度条 + 「取消」按钮。
/// 目录查找/替换用它显示「load dir file in progress…」「发现 N 个目录 …」等实时信息，
/// 点取消后 <see cref="IsCancel"/> 变真，调用方的遍历循环据此中止。
/// </summary>
public sealed class ProgressWindow : Window
{
    /// <summary>说明文字（Info 写入，对应 ND2 ProgressWin::info）</summary>
    private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    /// <summary>进度条</summary>
    private readonly ProgressBar _bar = new() { Height = 16, Margin = new Thickness(0, 0, 0, 10) };
    /// <summary>是否已被用户取消</summary>
    public bool IsCancel { get; private set; }

    /// <summary>
    /// 构造进度窗：初始说明文字由调用方给出。
    /// </summary>
    /// <param name="initialInfo">首行说明（ND2 的 info(...)）</param>
    public ProgressWindow(string initialInfo)
    {
        Title = "请等待";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.ToolWindow;
        Background = Application.Current.Resources["PanelBackground"] as Brush;
        var foreground = Application.Current.Resources["TextBrush"] as Brush;

        _info.Text = initialInfo;
        _info.Foreground = foreground;
        _bar.Minimum = 0;
        _bar.Maximum = 1;

        var cancel = new Button { Content = "取消", Width = 76, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        cancel.Click += (_, _) => SetCancel();

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(_info);
        panel.Children.Add(_bar);
        panel.Children.Add(cancel);
        Content = panel;
    }

    /// <summary>更新说明文字（ND2 ProgressWin::info）</summary>
    /// <param name="text">要显示的新说明</param>
    public void Info(string text)
    {
        _info.Text = text;
        Pump();
    }

    /// <summary>设置总步数（ND2 setTotalSteps）</summary>
    /// <param name="steps">总步数；0 会夹成 1 防止除零</param>
    public void SetTotalSteps(int steps)
    {
        _bar.Maximum = Math.Max(1, steps);
        Pump();
    }

    /// <summary>进度前进一格（ND2 moveStep）</summary>
    public void MoveStep()
    {
        if (_bar.Value < _bar.Maximum) _bar.Value += 1;
        Pump();
    }

    /// <summary>标记为已取消（ND2 setCancel）</summary>
    public void SetCancel() => IsCancel = true;

    /// <summary>让界面把队列里的重绘/点击处理掉（等价 ND2 的 QCoreApplication::processEvents）</summary>
    private static void Pump()
    {
        try
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                new Action(() => { }), System.Windows.Threading.DispatcherPriority.Background);
        }
        catch
        {
            // 窗口正在关闭时忽略
        }
    }
}
