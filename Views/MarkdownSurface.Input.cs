using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Media;
using LiteReader.Models;
using LiteReader.ViewModels;
using MD.Markdown;
using MD.Models;

namespace LiteReader.Views;

public sealed partial class MarkdownSurface
{
    private bool _overviewDragging, _selecting;
    private string? _preedit;
    private double? _desiredX;
    private int SelStart => Math.Min(CaretOffset, AnchorOffset);
    private int SelEnd => Math.Max(CaretOffset, AnchorOffset);

    private sealed class InputClient(MarkdownSurface owner) : TextInputMethodClient
    {
        public override Visual TextViewVisual => owner;
        public override bool SupportsPreedit => true;
        public override bool SupportsSurroundingText => false;
        public override string SurroundingText => "";
        public override Rect CursorRectangle =>
            owner.EnsureLayout() == null ? default : owner.CaretRect();
        public override TextSelection Selection { get => default; set { } }
        public override void SetPreeditText(string? text) => SetPreeditText(text, null);
        public override void SetPreeditText(string? text, int? cursorPos)
        {
            // 组字只叠加显示，不触发重新解析、撤销步骤或文件写入。
            owner._preedit = string.IsNullOrEmpty(text) ? null : text;
            owner.InvalidateVisual();
        }
        internal void Moved() => RaiseCursorRectangleChanged();
        internal void Reset() => RequestReset();
    }

    private MainWindowViewModel? WindowModel =>
        (TopLevel.GetTopLevel(this) as Window)?.DataContext as MainWindowViewModel;

    private void Report(string message)
    {
        if (WindowModel is { } vm) vm.StatusText = message;
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        _caretOn = true;
        _blink.Start();
        InvalidateVisual();
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _blink.Stop();
        _preedit = null;
        _caretOn = false;
        InvalidateVisual();
    }

    internal void Select(int anchor, int caret, bool reveal = true)
    {
        int count = Document?.CharCount ?? 0;
        _settingSelection = true;
        try
        {
            AnchorOffset = Math.Clamp(anchor, 0, count);
            CaretOffset = Math.Clamp(caret, 0, count);
        }
        finally { _settingSelection = false; }
        _desiredX = null;
        _reveal = reveal;
        _caretOn = true;
        InvalidateVisual();
        _ime.Moved();
    }

    private void Move(int raw, bool extend = false, bool reveal = true) =>
        Select(extend ? AnchorOffset : raw, raw, reveal);

    internal void RevealSelection()
    {
        _reveal = true;
        InvalidateVisual();
    }

    private void Apply(MarkdownBuffer buffer, MarkdownChange? change)
    {
        if (Document == null) return;
        if (change is not { } edit)
        {
            Report("此处涉及 Markdown 结构，可用 Ctrl+E 编辑源码");
            return;
        }
        int caret = buffer.Apply(Document, edit);
        Move(caret);
    }

    internal void Insert(string value)
    {
        if (EnsureLayout() is not { } buffer) return;
        Apply(buffer, buffer.Insert(buffer.ToSource(SelStart), buffer.ToSource(SelEnd), value));
    }

    private void History(bool undo)
    {
        if (Document == null) return;
        int result = undo ? Document.Undo() : Document.Redo();
        if (result >= 0) Move(result);
    }

    internal void Format(string marker, string? closing = null)
    {
        if (EnsureLayout() is not { } m || Document == null) return;
        int start = m.ToSource(SelStart), end = m.ToSource(SelEnd);
        if (start == end) { Report("请先选择需要设置格式的文字"); return; }
        int index = m.IndexAt(start);
        var f = m.Fields[index];
        var edit = m.Format(start, end, marker, closing);
        if (edit == null) { Report("请在同一段正文内选择文字，可用 Ctrl+E 直接编辑标记"); return; }
        int a = f.Display(start), b = f.Display(end);
        Document.BreakUndoCoalescing();
        Apply(m, edit);
        Document.BreakUndoCoalescing();
        if (EnsureLayout() is { } next && index < next.Fields.Count)
        {
            var after = next.Fields[index];
            Select(next.ToRaw(after.Source(a)), next.ToRaw(after.Source(b)));
        }
    }

    private async Task InsertLinkAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || EnsureLayout() is not { } buffer
            || Document is not { } doc) return;
        int a = SelStart, b = SelEnd;
        var field = buffer.At(buffer.ToSource(a));
        if (!field.CanFormat || buffer.ToSource(b) > field.End) return;
        var address = new TextBox { Text = "https://", Watermark = "网址、相对路径或 #标题" };
        var confirm = new Button { Content = "插入", IsDefault = true };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var dialog = new Window
        {
            Title = "插入链接", Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 12,
                Children = { address, new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, confirm }
                }}
            }
        };
        confirm.Click += (_, _) => dialog.Close(address.Text);
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => { address.Focus(); address.SelectAll(); };
        string? link = await dialog.ShowDialog<string?>(owner);
        if (doc != Document || doc.Text != buffer.Raw || a != SelStart || b != SelEnd || string.IsNullOrWhiteSpace(link)) return;
        link = link.Trim().Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29").Replace("|", "%7C");
        if (a == b) Insert($"[链接]({link})");
        else Format("[", $"]({link})");
        Focus();
    }

    private async Task CopyAsync(bool cut, string? code = null)
    {
        if (Document is not { } doc || EnsureLayout() is not { } m || TopLevel.GetTopLevel(this)?.Clipboard is not { } clip) return;
        int a = SelStart, b = SelEnd;
        if (a == b && code == null) return;
        int start = m.ToSource(a), end = m.ToSource(b);
        var builder = new StringBuilder();
        if (code == null)
        {
            MarkdownField? prev = null;
            int last = m.IndexAt(end);
            for (int i = m.IndexAt(start); i <= last; i++)
            {
                var field = m.Fields[i];
                if (prev != null) builder.Append(field.IsCell && prev.Block == field.Block && prev.Row == field.Row ? "\t" : doc.NewLine);
                int left = field.Display(start), right = field.Display(end);
                builder.Append(field.Text.AsSpan(left, right - left));
                prev = field;
            }
        }
        try { await clip.SetTextAsync(code ?? builder.ToString()); }
        catch { Report("无法写入剪贴板"); return; }
        if (cut && doc == Document && ReferenceEquals(m.Raw, doc.Text) && SelStart == a && SelEnd == b) Insert("");
        if (code != null) Report("已复制代码");
    }

    internal async Task PasteAsync()
    {
        if (Document is not { } doc || TopLevel.GetTopLevel(this)?.Clipboard is not { } clip) return;
        int a = SelStart, b = SelEnd, version = doc.Version;
        string? text;
        try { text = await clip.TryGetTextAsync(); }
        catch { Report("无法读取剪贴板"); return; }
        if (doc == Document && version == doc.Version && a == SelStart && b == SelEnd && !string.IsNullOrEmpty(text))
            Insert(text);
    }

    internal bool RunCommand(Key key)
    {
        switch (key)
        {
            case Key.A: Select(0, Document?.CharCount ?? 0); break;
            case Key.C: _ = CopyAsync(false); break;
            case Key.X: _ = CopyAsync(true); break;
            case Key.V: _ = PasteAsync(); break;
            case Key.Z: History(true); break;
            case Key.Y: History(false); break;
            case Key.B: Format("**"); break;
            case Key.I: Format("*"); break;
            case Key.K: _ = InsertLinkAsync(); break;
            case Key.Oem3: Format("`"); break;
            default: return false;
        }
        return true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || string.IsNullOrEmpty(e.Text) || e.Text.Any(c => char.IsControl(c))) return;
        _preedit = null;
        Insert(e.Text);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _preedit != null) return;
        e.Handled = HandleKey(e.Key, e.KeyModifiers);
    }

    internal bool HandleKey(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (EnsureLayout() is not { } m) return false;
        bool cmd = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);
        if (modifiers.HasFlag(KeyModifiers.Alt)) return false;
        if (cmd && RunCommand(key == Key.Z && shift ? Key.Y : key)) return true;
        int start = m.ToSource(SelStart), end = m.ToSource(SelEnd);
        int caret = m.ToSource(CaretOffset);
        int index = m.IndexAt(caret);
        var field = m.Fields[index];
        int pos = field.Display(caret);
        switch (key)
        {
            case Key.Enter when cmd && m.LeaveBlock(caret) is { } exit:
                Apply(m, exit);
                break;
            case Key.Escape:
            case Key.Enter when cmd:
                Move(CaretOffset);
                Document?.BreakUndoCoalescing();
                break;
            case Key.Enter:
                Apply(m, m.Enter(start, end, shift));
                break;
            case Key.Tab:
                if (field.IsCell)
                {
                    int next = index + (shift ? -1 : 1);
                    if ((uint)next < m.Fields.Count && m.Fields[next].Block == field.Block)
                        Move(m.ToRaw(m.Fields[next].Source(0)));
                }
                else Apply(m, m.Indent(start, end, shift));
                break;
            case Key.Back:
            case Key.Delete:
                Apply(m, m.Delete(start, end, key == Key.Back));
                break;
            case Key.Left:
            case Key.Right:
            {
                bool back = key == Key.Left;
                if (!shift && start != end) { Move(back ? SelStart : SelEnd); break; }
                int next = field.Step(pos, back);
                if (cmd)
                    while (next > 0 && next < field.Text.Length && char.IsLetterOrDigit(field.Text[next - 1])
                        && char.IsLetterOrDigit(field.Text[next]))
                        next += back ? -1 : 1;
                if (next == pos)
                {
                    int other = index + (back ? -1 : 1);
                    if ((uint)other >= m.Fields.Count) break;
                    field = m.Fields[other];
                    next = back ? field.Text.Length : 0;
                }
                Move(m.ToRaw(field.Source(next)), shift);
                break;
            }
            case Key.Home:
            case Key.End:
            {
                bool home = key == Key.Home;
                if (cmd) Move(home ? 0 : m.Raw.Length, shift);
                else
                {
                    Rect rect = CaretRect();
                    var box = _boxes[index];
                    var hit = Hit(new Point(home ? box.X : box.X + box.Width - .1, rect.Center.Y));
                    Move(m.ToRaw(hit.Box.Field.Source(hit.Index)), shift);
                }
                break;
            }
            case Key.Up:
            case Key.Down:
            case Key.PageUp:
            case Key.PageDown:
            {
                var rect = CaretRect();
                double x = _desiredX ?? rect.X;
                bool up = key is Key.Up or Key.PageUp;
                bool page = key is Key.PageUp or Key.PageDown;
                double y = rect.Center.Y + (up ? -1 : 1) * (page ? Math.Max(24, Bounds.Height - 50) : rect.Height + 4);
                var hit = Hit(new Point(x, y));
                if (hit.Box.Field == field && hit.Index == pos)
                {
                    int row = _boxes[index].RowIndex + (up ? -1 : 1);
                    if ((uint)row < _rows.Count)
                        hit = Hit(new Point(x, (up ? _rows[row].End - _rows[row].Bottom - 2 : _rows[row].Y + _rows[row].Top + 2) - PreviewOffset));
                }
                Move(m.ToRaw(hit.Box.Field.Source(hit.Index)), shift);
                _desiredX = x;
                break;
            }
            default: return false;
        }
        return true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            Services.EditorSettings.FontSize += Math.Sign(e.Delta.Y);
        else Scroll(PreviewOffset - e.Delta.Y * 72);
        e.Handled = true;
    }

    private void DragOverview(double y) => Scroll((TotalHeight - Bounds.Height)
        * (y - ThumbHeight / 2) / Math.Max(1, Bounds.Height - ThumbHeight));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || EnsureLayout() == null) return;
        Focus();
        if (_preedit != null) _ime.Reset();
        var point = e.GetPosition(this);
        if (point.X >= Bounds.Width - OverviewWidth && TotalHeight > Bounds.Height)
        {
            _overviewDragging = true;
            DragOverview(point.Y);
        }
        else _selecting = Click(point, e.KeyModifiers, e.ClickCount);
        if (_selecting || _overviewDragging) e.Pointer.Capture(this);
        e.Handled = true;
    }

    internal bool Click(Point p, KeyModifiers keys, int clicks)
    {
        if (EnsureLayout() is not { } m) return false;
        var (box, index) = Hit(p);
        var row = _rows[box.RowIndex];
        var field = box.Field;
        if (field.Item?.IsTask == true && TaskRect(row).Inflate(4).Contains(p))
        {
            Apply(m, m.ToggleTask(field));
            return false;
        }
        if (field.IsCode && CopyRect(row).Contains(p))
        {
            _ = CopyAsync(false, field.Text);
            return false;
        }
        if ((keys & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            foreach (var run in field.Fragment.View.Runs)
                if (run.Url is { Length: > 0 } url && index >= run.Start && index <= run.Start + run.Length)
                { FollowLink(m, url); return false; }
        }
        Document?.BreakUndoCoalescing();
        if (clicks >= 3)
            Select(m.ToRaw(field.Source(0)), m.ToRaw(field.End), false);
        else if (clicks == 2 && field.Text.Length > 0)
        {
            int a = Math.Min(index, field.Text.Length - 1), b = a;
            while (a > 0 && char.IsLetterOrDigit(field.Text[a - 1])) a--;
            while (b < field.Text.Length && char.IsLetterOrDigit(field.Text[b])) b++;
            if (b == a) b = MarkdownBuffer.Step(field.Text, a, false);
            Select(m.ToRaw(field.Source(a)), m.ToRaw(field.Source(b)), false);
        }
        else Move(m.ToRaw(field.Source(index)), keys.HasFlag(KeyModifiers.Shift), false);
        return clicks == 1;
    }

    private void FollowLink(MarkdownBuffer buffer, string url)
    {
        try
        {
            if (url.StartsWith('#'))
            {
                string id = Uri.UnescapeDataString(url[1..]);
                if (buffer.Parsed.AnchorIndex.TryGetValue(id, out int block)) ScrollToBlock(block);
                else if (buffer.Fields.FirstOrDefault(f => f.Block?.FootnoteLabel == id) is { } note) ScrollToBlock(note.BlockIndex);
                else Report("未找到文档内的标题或脚注");
            }
            else if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            else if (Document?.FilePath is { } file && Path.GetDirectoryName(file) is { } folder)
            {
                string path = Path.GetFullPath(Uri.UnescapeDataString(url.Split('#')[0]), folder);
                if (DocumentModel.IsMarkdownPath(path) && !path.StartsWith(@"\\", StringComparison.Ordinal))
                    WindowModel?.OpenFile(path);
                else Report("仅支持 Markdown 文件、文档锚点和 HTTP(S) 链接");
            }
        }
        catch (Exception ex) { Report("无法打开链接：" + ex.Message); }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_overviewDragging) DragOverview(p.Y);
        else if (_selecting && EnsureLayout() is { } m)
        {
            if (p.Y < 0 || p.Y > Bounds.Height) Scroll(PreviewOffset + Math.Clamp(p.Y, -35, 0) + Math.Clamp(p.Y - Bounds.Height, 0, 35));
            var hit = Hit(p);
            Move(m.ToRaw(hit.Box.Field.Source(hit.Index)), true, false);
        }
        else return;
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_overviewDragging && !_selecting) return;
        _overviewDragging = _selecting = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _overviewDragging = _selecting = false;
        base.OnPointerCaptureLost(e);
    }
}
