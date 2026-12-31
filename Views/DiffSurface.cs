using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LiteReader.Models;
using LiteReader.Services;

namespace LiteReader.Views;

/// <summary>两列共用一份行索引和视口，滚动时只绘制可见行。</summary>
public sealed class DiffSurface : Control
{
    private static readonly Typeface Mono = new(EditorSurface.MonoFont);
    private static readonly IBrush Removed = Brush.Parse("#30E45F66");
    private static readonly IBrush Added = Brush.Parse("#3023AE79");
    private static readonly IBrush StrongRemoved = Brush.Parse("#56E45F66");
    private static readonly IBrush StrongAdded = Brush.Parse("#5A23AE79");
    private static readonly IBrush Active = Brush.Parse("#759DC4FF");
    internal LineDiff? Diff { get; set; }
    internal int First { get; set; }
    internal int Current { get; set; } = -1;
    internal bool Reverse { get; set; }
    internal double Offset { get; set; }
    internal double RowHeight => Math.Ceiling(EditorSettings.FontSize * 1.62);
    internal double Gutter => 34 + Math.Max(3, (Diff?.Rows.Count ?? 0).ToString().Length) * EditorSettings.FontSize * 0.65;
    internal int Page => Math.Max(1, (int)(Bounds.Height / RowHeight));
    internal double ContentWidth => (Diff?.MaxColumns ?? 0) * Math.Ceiling(EditorSettings.FontSize * 0.65) + 28;

    private static FormattedText Format(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, EditorSettings.FontSize, brush);

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        // 透明填充保证空白区域也能收滚轮事件。
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Diff is not { } diff) return;
        double width = Math.Floor(Bounds.Width / 2), height = RowHeight, gutter = Gutter;
        IBrush body = ThemeService.ShellBrush("EditorForeground", Colors.Gray);
        IBrush edge = ThemeService.ShellBrush("EditorSelection", Colors.Gray);
        IBrush background = ThemeService.ShellBrush("EditorGutterBackground", Colors.Gray);
        IBrush lineNumber = ThemeService.ShellBrush("EditorGutterForeground", Colors.Gray);
        var activePen = new Pen(Active);
        for (int index = First; index < Math.Min(diff.Rows.Count, First + Page + 1); index++)
        {
            var row = diff.Rows[index];
            double top = (index - First) * height;
            string? a = row.Left < 0 ? null : diff.Left[row.Left].Replace("\t", "    ");
            string? b = row.Right < 0 ? null : diff.Right[row.Right].Replace("\t", "    ");
            var (prefix, suffix) = row.Changed && a != null && b != null
                ? LineDiff.CommonEdges(a, b) : (0, 0);
            Paint(0, Reverse ? row.Right : row.Left, Reverse ? b : a, true);
            Paint(width, Reverse ? row.Left : row.Right, Reverse ? a : b, false);
            if (Current == index) ctx.DrawRectangle(null, activePen, new Rect(0.5, top + 0.5, width * 2 - 1, height - 1));

            void Paint(double x, int line, string? value, bool left)
            {
                ctx.FillRectangle(background, new Rect(x, top, gutter, height));
                if (value == null)
                {
                    ctx.FillRectangle(background, new Rect(x + gutter, top, Math.Max(0, width - gutter), height));
                    return;
                }
                if (row.Changed) ctx.FillRectangle(left ? Removed : Added, new Rect(x, top, width, height));
                var number = Format((line + 1).ToString(CultureInfo.InvariantCulture), row.Changed ? body : lineNumber);
                double y = top + (height - number.Height) / 2;
                ctx.DrawText(number, new Point(x + gutter - number.Width - 23, y));
                if (row.Changed) ctx.DrawText(Format(left ? "−" : "+", body), new Point(x + gutter - 16, y));
                using (ctx.PushClip(new Rect(x + gutter, top, Math.Max(0, width - gutter), height)))
                {
                    double at = x + gutter + 10 - Offset;
                    if (row.Changed && a != null && b != null)
                    {
                        double start = prefix == 0 ? 0 : Format(value[..prefix], body).WidthIncludingTrailingWhitespace;
                        int size = value.Length - suffix - prefix;
                        double span = size == 0 ? 2 : Format(value.Substring(prefix, size), body).WidthIncludingTrailingWhitespace;
                        ctx.FillRectangle(left ? StrongRemoved : StrongAdded, new Rect(at + start, top + 1, span, height - 2));
                    }
                    if (value.Length > 0) ctx.DrawText(Format(value, body), new Point(at, y));
                }
            }
        }
        ctx.FillRectangle(edge, new Rect(width, 0, 1, Bounds.Height));
    }
}
