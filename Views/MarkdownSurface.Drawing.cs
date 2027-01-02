using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LiteReader.Models;
using MD.Markdown;
using MD.Models;

namespace LiteReader.Views;

public sealed partial class MarkdownSurface
{
    private double ThumbHeight => Math.Min(Bounds.Height, Math.Max(28, Bounds.Height * Bounds.Height / Math.Max(1, TotalHeight)));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brush("EditorBackground"), new Rect(Bounds.Size));
        if (EnsureLayout() is not { } buffer || _rows.Count == 0) return;
        if (_reveal)
        {
            _reveal = false;
            RevealCaret();
        }
        int first = RowAt(ViewOffset);
        MeasureVisible(first, RowAt(ViewOffset + 1.5 * Bounds.Height) + 1);
        first = RowAt(ViewOffset);
        int start = buffer.ToSource(Math.Min(CaretOffset, AnchorOffset));
        int end = buffer.ToSource(Math.Max(CaretOffset, AnchorOffset));
        int current = buffer.IndexAt(buffer.ToSource(CaretOffset));
        for (int r = first; r < _rows.Count; r++)
        {
            Row row = _rows[r];
            double y = row.Y - ViewOffset;
            if (y > Bounds.Height) break;
            if (_boxes[row.First].Layout == null) MeasureVisible(r, r + 1);
            var field = _boxes[row.First].Field;
            DrawRow(context, field, row, y);
            for (int i = row.First; i <= row.Last; i++)
            {
                Box box = _boxes[i];
                var f = box.Field;
                if (f.Block is ThematicBreakBlock && !(i == current && IsFocused))
                {
                    context.FillRectangle(Brush("WindowBorder"), new Rect(box.X, y + row.Height / 2, box.Width, 2));
                    continue;
                }
                if (f.Block is ImageBlock img && ImageFor(img, true) is { } image)
                {
                    var size = ImageSize(box, image);
                    context.DrawImage(image, new Rect(new Point(box.X, y + row.Top), size));
                }

                var layout = box.Layout!;
                Point origin = Origin(box);
                using var clip = context.PushClip(new Rect(Math.Max(0, box.X - 3), y, box.Width + 6, row.Height));
                foreach (var run in f.Fragment.View.Runs)
                {
                    if (run.Style.HasFlag(Ink.Mark) || run.Style.HasFlag(Ink.Code))
                        Highlight(context, layout, origin, run.Start, run.Length,
                            Brush(run.Style.HasFlag(Ink.Mark) ? "EditorMarkBackground" : "EditorGutterBackground"), 3);
                }
                int a = f.Display(start), b = f.Display(end);
                if (a < b) Highlight(context, layout, origin, a, b - a, Brush("EditorSelection"), 0);
                if (layout.TextLines.Count < 80) layout.Draw(context, origin);
                else
                {
                    // 超长代码块只绘制可见行。
                    double lineY = origin.Y;
                    foreach (var line in layout.TextLines)
                    {
                        if (lineY > Bounds.Height) break;
                        if (lineY + line.Height >= 0) line.Draw(context, new Point(origin.X, lineY));
                        lineY += line.Height;
                    }
                }
            }
        }
        if (IsFocused && (_caretOn || _preedit != null) && (start == end || _preedit != null))
        {
            Rect caret = CaretRect();
            if (_preedit is { Length: > 0 } composing)
            {
                var ft = Label(composing, _size, "EditorForeground");
                context.FillRectangle(Brush("EditorBackground"), new Rect(caret.X, caret.Y, ft.WidthIncludingTrailingWhitespace + 3, caret.Height));
                context.DrawText(ft, caret.TopLeft);
                context.DrawLine(new Pen(Brush("TokPreproc")), caret.BottomLeft, new Point(caret.X + ft.Width, caret.Bottom));
            }
            else context.FillRectangle(Brush("EditorForeground"), caret);
        }

        double h = Bounds.Height;
        if (TotalHeight > h && h > 0)
        {
            double x = Bounds.Width - OverviewWidth;
            double top = ViewOffset * (h - ThumbHeight) / (TotalHeight - h);
            context.FillRectangle(Brush("EditorOverviewBackground"), new Rect(x, 0, OverviewWidth, h));
            context.DrawRectangle(Brush("EditorOverviewThumb"), null,
                new Rect(x + 2, top + 2, OverviewWidth - 4, Math.Max(1, ThumbHeight - 4)), 3, 3);
        }
        if (_imagesPending == 0) QueueScroll(ViewOffset);
    }

    private static void Highlight(DrawingContext context, TextLayout layout, Point origin,
        int start, int length, IBrush brush, double radius)
    {
        foreach (var rect in layout.HitTestTextRange(start, length))
        {
            double padding = radius == 0 ? 0 : 1;
            context.DrawRectangle(brush, null,
                new Rect(origin.X + rect.X - padding, origin.Y + rect.Y + 2,
                    rect.Width + 2 * padding, Math.Max(1, rect.Height - 4)), radius, radius);
        }
    }

    private FormattedText Label(string text, double fontSize, string key) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(UiFont),
            fontSize, Brush(key));

    private Rect TaskRect(Row row) => new(row.Indent - ListStep, row.Y - ViewOffset + row.Top + _size * .36, _size, _size);
    private Rect CopyRect(Row row) => new(_right - 56, row.Y - ViewOffset + 3, 56, 26);

    private void DrawRow(DrawingContext ctx, MarkdownField f, Row row, double y)
    {
        double x = row.Indent, w = _right - x;
        var accent = Brush("TokPreproc");
        var border = new Pen(Brush("WindowBorder"));
        if (f.QuoteDepth > 0)
        {
            ctx.FillRectangle(Brush("EditorCurrentLine"), new Rect(_left, y, _right - _left, row.Height));
            for (int i = 0; i < f.QuoteDepth && _left + i * QuoteStep < x; i++)
                ctx.FillRectangle(accent, new Rect(_left + i * QuoteStep, y, 3, row.Height));
        }
        if (f.Item is { IsTask: true } item)
        {
            Rect rect = TaskRect(row);
            ctx.DrawRectangle(item.IsChecked ? accent : null, new Pen(accent, 1.4), rect, 3, 3);
            if (item.IsChecked)
            {
                var tick = new Pen(Brush("EditorBackground"), 1.8);
                ctx.DrawLine(tick, rect.TopLeft + new Point(_size * .20, _size * .49), rect.TopLeft + new Point(_size * .43, _size * .73));
                ctx.DrawLine(tick, rect.TopLeft + new Point(_size * .43, _size * .73), rect.TopLeft + new Point(_size * .83, _size * .25));
            }
        }
        else if (f.Item is { } marker)
        {
            var label = Label(marker.Marker, _size, "TokPreproc");
            ctx.DrawText(label, new Point(x - label.Width - 10, y + row.Top + (_size * 1.74 - label.Height) / 2));
        }
        if (f.Block is { FootnoteLabel: not null, FootnoteNumber: var target })
        {
            ctx.DrawText(Label($"[{target}]", _size * .8, "TokPreproc"), new Point(x, y + row.Top + 3));
        }
        if (f.IsCell && f.Block is TableBlock table)
        {
            var area = new Rect(x, y, w, row.Height);
            if (table.Rows[f.Row].IsHeader || f.Row % 2 == 0)
                ctx.FillRectangle(Brush(table.Rows[f.Row].IsHeader ? "EditorGutterBackground" : "EditorCurrentLine"), area);
            ctx.DrawRectangle(null, border, area);
            for (int c = 1; c < table.Columns.Count; c++)
            {
                double cx = x + c * w / table.Columns.Count;
                ctx.DrawLine(border, new Point(cx, y), new Point(cx, y + row.Height));
            }
        }
        else if (f.Block is CodeBlock or HtmlBlock)
        {
            ctx.DrawRectangle(Brush("EditorGutterBackground"), border, new Rect(x, y, w, row.Height - 7), 6, 6);
            if (f.IsCode && f.Block is CodeBlock code)
            {
                string lang = code.Language.Length > 0 ? code.Language : "代码";
                using (ctx.PushClip(new Rect(x + 10, y, Math.Max(0, w - 72), 28)))
                    ctx.DrawText(Label(lang, 12, "TokPreproc"), new Point(x + 14, y + 7));
                ctx.DrawText(Label("复制", 12, "EditorForeground"), CopyRect(row).TopLeft + new Point(14, 4));
            }
        }
        else if (f.Block is HeadingBlock { Level: <= 2 })
            ctx.DrawLine(border, new Point(x, y + row.Height - 8), new Point(_right, y + row.Height - 8));
        if (Document?.CharCount == 0 && !IsFocused)
            ctx.DrawText(Label("单击此处开始编辑 Markdown", _size, "TokComment"), new Point(x, y + 4));
    }

    private Rect CaretRect()
    {
        if (_buffer == null || _boxes.Count == 0) return default;
        int source = _buffer.ToSource(CaretOffset);
        Box box = _boxes[_buffer.IndexAt(source)];
        if (box.Layout == null) MeasureVisible(box.RowIndex, box.RowIndex + 1);
        var rect = box.Layout!.HitTestTextPosition(box.Field.Display(source));
        var origin = Origin(box);
        return new Rect(origin.X + rect.X, origin.Y + rect.Y + 2, 1.5, Math.Max(_size, rect.Height - 4));
    }

    private void RevealCaret()
    {
        // 首段是图片时，文字插入点位于图片下方；回到文档开头应先看到图片顶部。
        if (CaretOffset == 0) { QueueScroll(0); return; }
        var rect = CaretRect();
        if (rect.Y < 8) QueueScroll(ViewOffset + rect.Y - 18);
        else if (rect.Bottom > Bounds.Height - 12) QueueScroll(ViewOffset + rect.Bottom - Bounds.Height + 24);
    }

    private (Box Box, int Index) Hit(Point point)
    {
        int r = RowAt(point.Y + ViewOffset);
        var row = _rows[r];
        if (_boxes[row.First].Layout == null) MeasureVisible(r, r + 1);
        int i = row.First;
        while (i < row.Last && point.X > (_boxes[i].X + _boxes[i].Width + _boxes[i + 1].X) / 2) i++;
        Box box = _boxes[i];
        var origin = Origin(box);
        var hit = box.Layout!.HitTestPoint(new Point(point.X - origin.X, point.Y - origin.Y));
        return (box, Math.Clamp(hit.TextPosition, 0, box.Field.Text.Length));
    }
}
