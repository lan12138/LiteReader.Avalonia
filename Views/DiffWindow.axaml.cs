using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LiteReader.Models;
using LiteReader.ViewModels;

namespace LiteReader.Views;

public partial class DiffWindow : Window
{
    private readonly CancellationTokenSource _stop = new();
    private int _at;
    internal LineDiff? Comparison => Surface.Diff;

    public DiffWindow()
    {
        InitializeComponent();
        Previous.IsEnabled = Next.IsEnabled = Swap.IsEnabled = false;
        Surface.SizeChanged += (_, _) => ResizeViewport();
        Vertical.ValueChanged += (_, _) => Refresh();
        Horizontal.ValueChanged += (_, _) => Refresh();
        Surface.PointerWheelChanged += (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Horizontal.Value -= e.Delta.Y * 60;
            else
            {
                Vertical.Value -= e.Delta.Y * 3;
                Horizontal.Value -= e.Delta.X * 60;
            }
            e.Handled = true;
        };
        AddHandler(KeyDownEvent, OnNavigation, RoutingStrategies.Tunnel);
        Closed += (_, _) => { _stop.Cancel(); _stop.Dispose(); };
    }

    internal void Compare(MainWindow owner, DocumentTabViewModel left, DocumentTabViewModel right)
    {
        // 先在 UI 线程取不可变快照，后台比较期间不调用 DocumentModel。
        string a = left.Document.Text, b = right.Document.Text;
        LeftTitle.Text = owner.DiffLabel(left);
        RightTitle.Text = owner.DiffLabel(right);
        ToolTip.SetTip(LeftTitle, left.Document.FilePath);
        ToolTip.SetTip(RightTitle, right.Document.FilePath);
        Width = Math.Clamp(owner.Bounds.Width - 24, 680, 1600);
        Height = Math.Clamp(owner.Bounds.Height - 32, 350, 1080);
        var token = _stop.Token;
        _ = ShowDialog(owner);
        _ = LoadAsync(a, b, token);
    }

    private async Task LoadAsync(string a, string b, CancellationToken token)
    {
        try
        {
            var diff = await Task.Run(() => new LineDiff(a, b, token), token);
            if (token.IsCancellationRequested) return;
            Surface.Diff = diff;
            Swap.IsEnabled = true;
            Previous.IsEnabled = Next.IsEnabled = diff.Changes.Count > 1;
            ResizeViewport();
            Navigate(0);
            Surface.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Summary.Text = "无法完成对比";
            Message.Text = ex.Message;
        }
    }

    private void ResizeViewport()
    {
        if (Comparison is not { } diff) return;
        Vertical.ViewportSize = Surface.Page;
        Vertical.LargeChange = Math.Max(1, Surface.Page - 2);
        Vertical.Maximum = Math.Max(0, diff.Rows.Count - Surface.Page);
        Horizontal.ViewportSize = Math.Max(0, Surface.Bounds.Width / 2 - Surface.Gutter);
        Horizontal.Maximum = Math.Max(0, Surface.ContentWidth - Horizontal.ViewportSize);
        Vertical.IsVisible = Vertical.Maximum > 0;
        Horizontal.IsVisible = Horizontal.Maximum > 0;
        Refresh();
    }

    private void Refresh()
    {
        Surface.First = (int)Vertical.Value;
        Surface.Offset = Horizontal.Value;
        Surface.InvalidateVisual();
    }

    private void Navigate(int step)
    {
        if (Comparison is not { } diff) return;
        int count = diff.Changes.Count;
        if (count == 0) Summary.Text = "内容相同";
        else
        {
            _at = (_at + step + count) % count;
            Surface.Current = diff.Changes[_at];
            Vertical.Value = Math.Max(0, Surface.Current - Math.Min(5, Surface.Page / 4));
            Summary.Text = $"第 {_at + 1} / {count} 处差异";
        }
        Minus.Text = $"− {(Surface.Reverse ? diff.Added : diff.Removed)}";
        Plus.Text = $"+ {(Surface.Reverse ? diff.Removed : diff.Added)}";
        Refresh();
    }

    private void OnNavigation(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.F7: Navigate(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1); break;
            case Key.Up: Vertical.Value--; break;
            case Key.Down: Vertical.Value++; break;
            case Key.PageUp: Vertical.Value -= Vertical.LargeChange; break;
            case Key.PageDown: Vertical.Value += Vertical.LargeChange; break;
            case Key.Home: Vertical.Value = 0; break;
            case Key.End: Vertical.Value = Vertical.Maximum; break;
            case Key.Left: Horizontal.Value -= 40; break;
            case Key.Right: Horizontal.Value += 40; break;
            default: return;
        }
        e.Handled = true;
    }

    private void PreviousClick(object? sender, RoutedEventArgs e) => Navigate(-1);
    private void NextClick(object? sender, RoutedEventArgs e) => Navigate(1);
    private void CloseClick(object? sender, RoutedEventArgs e) => Close();
    private void SwapClick(object? sender, RoutedEventArgs e)
    {
        (LeftTitle.Text, RightTitle.Text) = (RightTitle.Text, LeftTitle.Text);
        var tip = ToolTip.GetTip(LeftTitle);
        ToolTip.SetTip(LeftTitle, ToolTip.GetTip(RightTitle));
        ToolTip.SetTip(RightTitle, tip);
        Surface.Reverse = !Surface.Reverse;
        Navigate(0);
    }
}
