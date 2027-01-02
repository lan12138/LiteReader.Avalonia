// Avalonia 原生 Markdown 编辑区。绘制、选区、输入法和鼠标命中共用 TextLayout。
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.Utilities;
using LiteReader.Models;
using LiteReader.Services;
using MD.Markdown;
using MD.Models;

namespace LiteReader.Views;

public sealed partial class MarkdownSurface : Control
{
    private static readonly FontFamily UiFont = new(
        "Segoe UI, Microsoft YaHei, PingFang SC, Noto Sans CJK SC, Segoe UI Emoji, sans-serif");
    private static readonly FontFamily CodeFont = new(
        "Consolas, Menlo, DejaVu Sans Mono, JetBrains Mono, Microsoft YaHei, monospace");
    private const double OverviewWidth = 13;
    private const double QuoteStep = 20;
    private const double ListStep = 26;

    public static readonly StyledProperty<DocumentModel?> DocumentProperty =
        AvaloniaProperty.Register<MarkdownSurface, DocumentModel?>(nameof(Document));
    public static readonly StyledProperty<double> PreviewOffsetProperty =
        AvaloniaProperty.Register<MarkdownSurface, double>(nameof(PreviewOffset), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<int> CaretOffsetProperty =
        AvaloniaProperty.Register<MarkdownSurface, int>(nameof(CaretOffset), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<int> AnchorOffsetProperty =
        AvaloniaProperty.Register<MarkdownSurface, int>(nameof(AnchorOffset), defaultBindingMode: BindingMode.TwoWay);

    public DocumentModel? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }
    public double PreviewOffset
    {
        get => GetValue(PreviewOffsetProperty);
        set => SetCurrentValue(PreviewOffsetProperty, value);
    }
    public int CaretOffset
    {
        get => GetValue(CaretOffsetProperty);
        set => SetCurrentValue(CaretOffsetProperty, value);
    }
    public int AnchorOffset
    {
        get => GetValue(AnchorOffsetProperty);
        set => SetCurrentValue(AnchorOffsetProperty, value);
    }
    public MdDocument? ParsedDocument => _buffer?.Parsed;
    public double TotalHeight { get; private set; }

    private sealed class Box(MarkdownField field, int row, double x, double width)
    {
        internal readonly MarkdownField Field = field;
        internal readonly int RowIndex = row;
        internal readonly double X = x;
        internal readonly double Width = width;
        internal TextLayout? Layout;
        internal double Height;
    }

    private sealed class Row(int first, int last, double indent, double top, double bottom)
    {
        internal readonly int First = first, Last = last;
        internal readonly double Indent = indent, Top = top, Bottom = bottom;
        internal double Y, Height;
        internal double End => Y + Height;
    }

    private readonly List<Row> _rows = [];
    private readonly List<Box> _boxes = [];
    private MarkdownBuffer? _buffer;
    private DocumentModel? _observed;
    private bool _dirty = true, _reveal, _settingSelection, _attached;
    private double? _pendingOffset;
    private double _left, _right, _width, _size;
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(530) };
    private readonly InputClient _ime;
    private bool _caretOn;

    static MarkdownSurface()
    {
        FocusableProperty.OverrideDefaultValue<MarkdownSurface>(true);
        ClipToBoundsProperty.OverrideDefaultValue<MarkdownSurface>(true);
        AffectsRender<MarkdownSurface>(DocumentProperty, PreviewOffsetProperty, CaretOffsetProperty, AnchorOffsetProperty);
    }

    public MarkdownSurface()
    {
        _ime = new InputClient(this);
        TextInputMethodClientRequested += (_, e) => e.Client = _ime;
        _blink.Tick += (_, _) => { _caretOn = !_caretOn; InvalidateVisual(); };
        Cursor = new Cursor(StandardCursorType.Ibeam);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        EditorSettings.Changed += ResetStyle;
        if (ThemeService.Current is { } themes) themes.Changed += ResetStyle;
        Observe();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        EditorSettings.Changed -= ResetStyle;
        if (ThemeService.Current is { } themes) themes.Changed -= ResetStyle;
        _blink.Stop();
        Observe();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty || change.Property == IsVisibleProperty)
            Observe();
        else if (change.Property == CaretOffsetProperty && !_settingSelection && IsVisible && _buffer != null)
            _reveal = true;
        else if (change.Property == PreviewOffsetProperty)
        {
            _pendingOffset = null;
            if (IsFocused) _ime?.Moved();
        }
        else if (change.Property == BoundsProperty)
            InvalidateVisual();
    }

    private void Observe()
    {
        if (_observed != null) _observed.Changed -= OnDocumentChanged;
        _observed = _attached && IsVisible ? Document : null;
        if (_observed != null) _observed.Changed += OnDocumentChanged;
        _buffer = null;
        _pendingOffset = null;
        _reveal = false;
        _preedit = null;
        ClearImages();
        ResetStyle();
    }

    private void OnDocumentChanged()
    {
        if (ReferenceEquals(Document?.Text, _buffer?.Raw)) return;
        _pendingOffset = null;
        _dirty = true;
        InvalidateVisual();
    }

    private void ResetStyle()
    {
        _pendingOffset = null;
        foreach (var b in _boxes) b.Layout?.Dispose();
        _boxes.Clear();
        _rows.Clear();
        _dirty = true;
        InvalidateVisual();
    }

    private IBrush Brush(string key) => ThemeService.ShellBrush(key, Colors.Gray);

    private double FontSizeFor(MarkdownField f) => f.Block switch
    {
        HeadingBlock h => _size * (h.Level switch { 1 => 1.88, 2 => 1.48, 3 => 1.26, 4 => 1.13, _ => 1.0 }),
        CodeBlock or HtmlBlock => _size * .94,
        TableBlock => _size * .96,
        _ => _size
    };

    private TextLayout MakeLayout(Box box)
    {
        var f = box.Field;
        bool header = f.IsCell && ((TableBlock)f.Block!).Rows[f.Row].IsHeader;
        bool bold = header || f.Block is HeadingBlock;
        bool mono = f.IsCode || f.Literal;
        double fs = FontSizeFor(f);
        var fg = Brush("EditorForeground");
        var alignment = f.IsCell ? ((TableBlock)f.Block!).Columns[f.Column].Alignment switch
        {
            CellAlignment.Center => TextAlignment.Center,
            CellAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        } : TextAlignment.Left;
        List<ValueSpan<TextRunProperties>>? styles = null;
        if (f.IsCode && f.Block is CodeBlock code)
        {
            int position = 0;
            foreach (var token in MD.Markdown.SyntaxHighlighter.Highlight(f.Text, code.Language))
            {
                string? key = token.Kind switch
                {
                    SyntaxTokenKind.Keyword => "TokKeyword",
                    SyntaxTokenKind.Type => "TokType",
                    SyntaxTokenKind.String => "TokString",
                    SyntaxTokenKind.Number => "TokNumber",
                    SyntaxTokenKind.Comment => "TokComment",
                    SyntaxTokenKind.Function => "TokPreproc",
                    _ => null
                };
                if (key != null && token.Text.Length != 0)
                    (styles ??= []).Add(new(position, token.Text.Length,
                        new GenericTextRunProperties(new Typeface(CodeFont), fs, foregroundBrush: Brush(key))));
                position += token.Text.Length;
            }
        }
        foreach (var run in f.Fragment.View.Runs)
        {
            var ink = run.Style;
            bool link = ink.HasFlag(Ink.Link), literal = ink.HasFlag(Ink.Code);
            bool sub = ink.HasFlag(Ink.Sub), sup = ink.HasFlag(Ink.Sup);
            var face = new Typeface(literal ? CodeFont : UiFont,
                ink.HasFlag(Ink.Italic) ? FontStyle.Italic : FontStyle.Normal,
                bold || ink.HasFlag(Ink.Bold) ? FontWeight.Bold : FontWeight.Normal);
            var props = new GenericTextRunProperties(face, fs * (sup || sub ? .79 : 1),
                ink.HasFlag(Ink.Strike) ? TextDecorations.Strikethrough :
                link || ink.HasFlag(Ink.Underline) ? TextDecorations.Underline : null,
                link ? Brush("TokPreproc") : literal ? Brush("TokNumber") : fg,
                baselineAlignment: sub ? BaselineAlignment.Subscript : sup ? BaselineAlignment.Superscript : BaselineAlignment.Baseline);
            (styles ??= []).Add(new(run.Start, run.Length, props));
        }
        return new TextLayout(f.Text, new Typeface(mono ? CodeFont : UiFont, weight: bold ? FontWeight.Bold : FontWeight.Normal),
            fs, fg, textAlignment: alignment, textWrapping: TextWrapping.Wrap,
            maxWidth: Math.Max(1, box.Width), lineHeight: Math.Ceiling(fs * (mono || bold ? 1.55 : 1.74)),
            textStyleOverrides: styles);
    }

    private MarkdownBuffer? EnsureLayout()
    {
        if (Document is not { } doc || !IsVisible) return null;
        if (!_dirty && _width == Bounds.Width && ReferenceEquals(doc.Text, _buffer?.Raw))
            return _buffer;
        if (!ReferenceEquals(doc.Text, _buffer?.Raw))
        {
            _buffer = new MarkdownBuffer(doc.Text, doc.FilePath);
            // Render 完成后再刷新侧栏，避免布局过程中改动控件树。
            if (DataContext is ViewModels.DocumentTabViewModel tab)
                Dispatcher.UIThread.Post(() =>
                {
                    if (_buffer != null && DataContext == tab && Document == doc)
                    {
                        tab.UpdateOutline(_buffer.Parsed.Outline);
                        if (_buffer.Warning != null) Report(_buffer.Warning);
                    }
                });
        }
        var buffer = _buffer!;
        _width = Bounds.Width;
        _size = EditorSettings.FontSize + 2;
        _left = Math.Max(24, (Bounds.Width - OverviewWidth - Math.Max(920, 64 * _size)) / 2);
        _right = Math.Max(_left + 32, Bounds.Width - _left - OverviewWidth);
        var old = _boxes.ToArray();
        _rows.Clear();
        _boxes.Clear();
        double y = 16;
        for (int i = 0; i < buffer.Fields.Count;)
        {
            var f = buffer.Fields[i];
            int last = i;
            if (f.IsCell)
                while (last + 1 < buffer.Fields.Count && buffer.Fields[last + 1].Row == f.Row
                    && buffer.Fields[last + 1].Block == f.Block) last++;
            double indent = Math.Min(_right - 32, _left + f.QuoteDepth * QuoteStep + f.ListDepth * ListStep);
            double top = 2, bottom = f.ListDepth > 0 || f.QuoteDepth > 0 ? 3 : 9, pad = 0;
            double cellWidth = _right - indent;
            if (f.IsCell && f.Block is TableBlock t)
            {
                cellWidth /= t.Columns.Count;
                top = bottom = 6;
                pad = Math.Min(9, cellWidth / 6);
            }
            else if (f.Block is HeadingBlock)
            {
                top = i == 0 ? 1 : 14;
                bottom = 13;
            }
            else if (f.Block is CodeBlock or HtmlBlock)
            {
                top = f.IsCode ? 32 : 10;
                bottom = 16;
                pad = 14;
            }
            else if (f.Block?.FootnoteLabel != null) pad = 26;
            var row = new Row(i, last, indent, top, bottom) { Y = y };
            for (int j = i; j <= last; j++)
            {
                var field = buffer.Fields[j];
                var box = new Box(field, _rows.Count, indent + Math.Max(0, field.Column) * cellWidth + pad,
                    Math.Max(1, cellWidth - 2 * pad));
                _boxes.Add(box);
                if (j < old.Length && old[j].Width == box.Width && CanReuse(old[j].Field, field))
                {
                    box.Layout = old[j].Layout;
                    box.Height = old[j].Height;
                    old[j].Layout = null;
                }
            }
            _rows.Add(row);
            MeasureRow(row, buffer.Fields.Count <= 512 || (y >= PreviewOffset - Bounds.Height && y < PreviewOffset + 2 * Bounds.Height));
            y = row.End;
            i = last + 1;
        }
        foreach (var b in old) b.Layout?.Dispose();
        TotalHeight = y + 56;
        _dirty = false;
        return buffer;
    }

    private static bool CanReuse(MarkdownField a, MarkdownField b)
    {
        if (a.Text != b.Text || a.Block?.GetType() != b.Block?.GetType() || a.IsCell || b.IsCell
            || a.IsCode != b.IsCode || a.Literal != b.Literal) return false;
        if (a.Block is HeadingBlock ha && b.Block is HeadingBlock hb && ha.Level != hb.Level) return false;
        if (a.Block is CodeBlock ca && b.Block is CodeBlock cb && ca.Language != cb.Language) return false;
        return a.Fragment.View.Runs.SequenceEqual(b.Fragment.View.Runs);
    }

    private void MeasureRow(Row row, bool exact)
    {
        double height = 0;
        for (int i = row.First; i <= row.Last; i++)
        {
            var box = _boxes[i];
            if (exact) box.Layout ??= MakeLayout(box);
            if (box.Layout != null)
                box.Height = Math.Max(_size * 1.4, box.Layout.Height);
            else if (box.Height == 0)
                box.Height = Math.Ceiling(FontSizeFor(box.Field) * 1.7)
                    * Math.Max(1 + box.Field.Text.AsSpan().Count('\n'),
                        Math.Ceiling(box.Field.Text.Length * _size * .72 / box.Width));
            if (box.Field.Block is ImageBlock img && ImageFor(img, exact) is { } bitmap)
                box.Height = ImageSize(box, bitmap).Height + 6 + box.Height;
            height = Math.Max(height, box.Height);
        }
        row.Height = height + row.Top + row.Bottom;
    }

    // 长文档只为视口附近的段落创建布局。实测高度替换估计值时只平移后面的行。
    private void MeasureVisible(int first, int last)
    {
        double delta = 0;
        for (int i = first; i < _rows.Count; i++)
        {
            var row = _rows[i];
            row.Y += delta;
            if (i >= last)
            {
                if (delta == 0) break;
                continue;
            }
            if (_boxes[row.First].Layout != null) continue;
            double old = row.Height;
            MeasureRow(row, true);
            delta += row.Height - old;
        }
        TotalHeight += delta;
    }

    private int RowAt(double y)
    {
        int lo = 0, hi = _rows.Count;
        while (lo < hi)
        {
            int m = (lo + hi) >> 1;
            if (_rows[m].End <= y) lo = m + 1; else hi = m;
        }
        return Math.Min(lo, _rows.Count - 1);
    }

    private Point Origin(Box b)
    {
        var row = _rows[b.RowIndex];
        return new Point(b.X, row.Y + row.Top - ViewOffset +
            (b.Field.Block is ImageBlock ? Math.Max(0, b.Height - (b.Layout?.Height ?? 0)) : 0));
    }

    private double ClampOffset(double value) => Math.Clamp(value, 0, Math.Max(0, TotalHeight - Bounds.Height));

    // PreviewOffset 是双向绑定的 AffectsRender 属性。绘制和命中使用同一份可见坐标，
    // 只有输入事件或本帧结束后的回调可以回写标签。图片未就绪时保留原来的阅读位置。
    private double ViewOffset => ClampOffset(_pendingOffset ?? PreviewOffset);

    private void QueueScroll(double value)
    {
        double target = ClampOffset(value);
        if (Math.Abs(target - PreviewOffset) <= .01)
        {
            _pendingOffset = null;
            return;
        }
        bool posted = _pendingOffset.HasValue;
        _pendingOffset = target;
        if (posted) return;
        var buffer = _buffer;
        Dispatcher.UIThread.Post(() =>
        {
            if (_buffer != buffer || _pendingOffset is not { } offset) return;
            _pendingOffset = null;
            if (_attached && IsVisible && !_dirty && Document == _observed)
                Scroll(offset);
        });
    }

    private void Scroll(double value)
    {
        _pendingOffset = null;
        double target = ClampOffset(value);
        if (Math.Abs(target - PreviewOffset) > .01) PreviewOffset = target;
    }

    internal void SyncVisiblePosition()
    {
        if (EnsureLayout() is not { } buffer || CaretOffset != AnchorOffset) return;
        var caret = CaretRect();
        if (caret.Bottom >= 0 && caret.Top < Bounds.Height) return;
        var (current, index) = Hit(new Point(_left, 2));
        Move(buffer.ToRaw(current.Field.Source(index)), reveal: false);
    }

    public void ScrollToBlock(int blockIndex)
    {
        if (EnsureLayout() is not { } buffer) return;
        var box = _boxes.FirstOrDefault(b => b.Field.Block != null && b.Field.BlockIndex == blockIndex);
        if (box == null) return;
        Move(buffer.ToRaw(box.Field.Source(0)), reveal: false);
        Scroll(_rows[box.RowIndex].Y - 14);
    }
}
