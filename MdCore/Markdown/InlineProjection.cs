// 视图、点击命中和回写共用一份 UTF-16 投影。源码坐标以当前片段为原点。
using Markdig;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using System.Text;

namespace MD.Markdown;

[Flags]
internal enum Ink { Normal = 0, Bold = 1, Italic = 2, Strike = 4, Code = 8, Link = 16, Mark = 32, Underline = 64, Sub = 128, Sup = 256 }

internal readonly record struct InkRun(int Start, int Length, Ink Style, string? Url);

/// <summary>Start、End 是整份 LF 源码中的半开区间。标记、缩进和表格分隔符在区间外。</summary>
internal sealed record MarkdownFragment(int Start, InlineProjection View)
{
    public int End => Start + View.Source.Length;
    public int Display(int offset) => View.ToDisplay(offset - Start);
    public int Source(int index) => Start + View.ToSource(index);
}

internal sealed class InlineProjection
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation().UseEmphasisExtras().UseMathematics().Build();

    private readonly record struct Pair(int Open, int First, int After, int End, Ink Style, string? Url = null);
    private readonly record struct Substitution(int End, string Text, Ink Style, string? Url);
    private readonly List<Pair> _pairs = [];
    private Dictionary<int, Substitution>? _changes;
    private int[]? _starts, _ends;
    internal string Source { get; }
    internal string Text { get; private set; }
    internal List<InkRun> Runs { get; } = [];

    internal InlineProjection(string source, bool literal = false)
    {
        Source = Text = source;
        if (literal || source.Length == 0) return;
        var tree = Markdig.Markdown.Parse("x " + source, Pipeline);
        foreach (var node in tree)
            if (node is LeafBlock { Inline: { } inline }) Visit(inline, 2);
        Build();
    }

    // 复用正文解析树，保留引用式链接、脚注和行首语义，避免逐段再解析。
    internal InlineProjection(string source, ContainerInline? inline, int start)
    {
        Source = Text = source;
        if (inline is null) return;
        Visit(inline, start);
        Build();
    }

    internal static InlineProjection Code(string source, string prefix)
    {
        var view = new InlineProjection(source, literal: true);
        if (prefix.Length == 0) return view;
        int start = 0;
        while (start < source.Length)
        {
            if (source.AsSpan(start).StartsWith(prefix, StringComparison.Ordinal))
                view.Change(start, start + prefix.Length, "");
            int next = source.IndexOf('\n', start);
            if (next < 0) break;
            start = next + 1;
        }
        view.Build();
        return view;
    }

    private void Change(int start, int end, string text, Ink ink = Ink.Normal, string? url = null)
    {
        if (start < 0 || start >= end || end > Source.Length) return;
        (_changes ??= [])[start] = new(end, text, ink, url);
    }

    private void Visit(ContainerInline container, int origin)
    {
        Stack<(string Tag, int Start, int End, Ink Ink)>? html = null;
        foreach (var child in container)
        {
            int a = child.Span.Start - origin, b = child.Span.End + 1 - origin;
            // 表格的首尾 LiteralInline.Span 包含被裁掉的边缘空格。
            if (child is LiteralInline)
            {
                a = Math.Max(0, a);
                b = Math.Min(Source.Length, b);
            }
            if (a < 0 || b > Source.Length || a >= b) continue;
            switch (child)
            {
                case EmphasisInline em:
                    int n = em.DelimiterCount;
                    if (n > 0 && b - a > n * 2 && Source[a] == em.DelimiterChar && Source[b - 1] == em.DelimiterChar)
                        _pairs.Add(new(a, a + n, b - n, b, em.DelimiterChar switch
                        {
                            '~' => n == 1 ? Ink.Sub : Ink.Strike,
                            '=' => Ink.Mark, '+' => Ink.Underline, '^' => Ink.Sup,
                            _ => n == 1 ? Ink.Italic : n == 2 ? Ink.Bold : Ink.Bold | Ink.Italic
                        }));
                    break;
                case CodeInline or MathInline:
                    int count = 1;
                    while (a + count < b && Source[a + count] == Source[a]) count++;
                    if (b - a > count * 2 && Source[b - 1] == Source[a])
                    {
                        int left = a + count, right = b - count;
                        if (child is CodeInline && Source[left] == ' ' && Source[right - 1] == ' '
                            && !Source.AsSpan(left, right - left).Trim().IsEmpty)
                        { left++; right--; }
                        _pairs.Add(new(a, left, right, b, Ink.Code));
                    }
                    break;
                case LinkInline link:
                    int close = (link.LastChild?.Span.End ?? -1) + 1 - origin;
                    int open = a + (link.IsImage ? 2 : 1);
                    if (Source[a] is '[' or '!' && close > open && close < b && Source[close] == ']')
                        _pairs.Add(new(a, open, close, b, Ink.Link, link.Url));
                    else if (link.IsAutoLink)
                        _pairs.Add(new(a, a, b, b, Ink.Link, link.Url));
                    break;
                case AutolinkInline auto:
                    if (Source[a] == '<' && Source[b - 1] == '>' && b > a + 2)
                        _pairs.Add(new(a, a + 1, b - 1, b, Ink.Link, auto.Url));
                    break;
                case HtmlEntityInline entity:
                    Change(a, b, entity.Transcoded.ToString());
                    break;
                case HtmlInline tag:
                    string name = tag.Tag.Trim('<', '>', ' ', '/').ToLowerInvariant();
                    if (name == "br") { Change(a, b, "\n"); break; }
                    Ink style = name switch
                    {
                        "b" or "strong" => Ink.Bold, "i" or "em" => Ink.Italic, "kbd" or "code" => Ink.Code,
                        "mark" => Ink.Mark, "del" or "s" => Ink.Strike, "u" or "ins" => Ink.Underline,
                        "sup" => Ink.Sup, "sub" => Ink.Sub, _ => Ink.Normal
                    };
                    if (style == Ink.Normal) break;
                    if (!tag.Tag.StartsWith("</", StringComparison.Ordinal))
                        (html ??= new()).Push((name, a, b, style));
                    else if (html is { Count: > 0 } && html.Peek().Tag == name)
                    {
                        var leftTag = html.Pop();
                        if (leftTag.End < a) _pairs.Add(new(leftTag.Start, leftTag.End, a, b, leftTag.Ink));
                    }
                    break;
                case FootnoteLink { IsBackLink: false } note:
                    Change(a, b, $"[{note.Footnote.Order}]", Ink.Sup | Ink.Link, "#" + note.Footnote.Label);
                    break;
                case LiteralInline literal:
                    if (Source[a] == '\\' && b > a + 1 && literal.Content.Length > 0 && literal.Content.CurrentChar == Source[a + 1])
                        Change(a, a + 2, Source[a + 1].ToString());
                    else if (literal is Markdig.Extensions.Emoji.EmojiInline)
                        Change(a, b, literal.Content.ToString());
                    break;
                case LineBreakInline lineBreak:
                    // 引用与列表的续行前缀属于容器。把它们和源换行一起映射为一个可删除的换行。
                    int next = (child.NextSibling?.Span.Start ?? -1) - origin;
                    if (next >= b && next <= Source.Length && Source.AsSpan(b, next - b).IndexOfAnyExcept(' ', '\t', '>') < 0)
                        b = next;
                    if (Source[a] == '\n' && lineBreak.IsHard && a >= 2 && Source[a-1] == ' ' && Source[a-2] == ' ')
                        a -= 2;
                    Change(a, b, "\n");
                    break;
            }
            if (child is ContainerInline nested) Visit(nested, origin);
        }
    }

    private void Build()
    {
        if (_pairs.Count == 0 && _changes is null) return;
        _pairs.Sort((x, y) => (x.End - x.Open).CompareTo(y.End - y.Open));
        var hidden = new bool[Source.Length];
        var style = new Ink[Source.Length];
        var urls = new string?[Source.Length];
        foreach (var p in _pairs)
        {
            Array.Fill(hidden, true, p.Open, p.First - p.Open);
            Array.Fill(hidden, true, p.After, p.End - p.After);
            for (int i = p.First; i < p.After; i++)
            {
                style[i] |= p.Style;
                if (p.Url != null) urls[i] = p.Url;
            }
        }
        var shown = new StringBuilder(Source.Length);
        var starts = new List<int>(Source.Length);
        var ends = new List<int>(Source.Length);
        for (int i = 0; i < Source.Length;)
        {
            if (hidden[i]) { i++; continue; }
            int before = shown.Length, end = i + 1;
            Ink ink = style[i];
            string? url = urls[i];
            if (_changes != null && _changes.TryGetValue(i, out var change))
            {
                end = change.End;
                shown.Append(change.Text);
                ink |= change.Style;
                url = change.Url ?? url;
            }
            else shown.Append(Source[i]);
            int length = shown.Length - before;
            if (length > 0 && ink != Ink.Normal)
            {
                if (Runs.Count > 0 && Runs[^1] is var r && r.Style == ink && r.Url == url && r.Start + r.Length == before)
                    Runs[^1] = r with { Length = r.Length + length };
                else Runs.Add(new InkRun(before, length, ink, url));
            }
            for (int j = 0; j < length; j++) { starts.Add(i); ends.Add(end); }
            i = end;
        }
        Text = shown.ToString();
        _starts = starts.ToArray();
        _ends = ends.ToArray();
        _changes = null;
    }

    internal int ToDisplay(int source)
    {
        source = Math.Clamp(source, 0, Source.Length);
        if (_ends == null) return source;
        int lo = 0, hi = _ends.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_ends[mid] <= source) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    internal int ToSource(int index)
    {
        index = Math.Clamp(index, 0, Text.Length);
        if (index == Text.Length) return Source.Length;
        return _starts?[index] ?? index;
    }

    private int EndOf(int index) => _ends?[index - 1] ?? index;

    // 以实际选区定位；重复文本不能用公共前后缀推测用户删了哪一次。
    internal LineEdit Edit(int a, int b, string insert)
    {
        a = Math.Clamp(a, 0, Text.Length);
        b = Math.Clamp(b, a, Text.Length);
        int start = ToSource(a);
        if (a == b) return new(start, start, insert);
        int end = EndOf(b);
        foreach (var p in _pairs)
        {
            if (start <= p.First && end >= p.After && (insert.Length == 0 || start < p.First || end > p.After))
            {
                start = Math.Min(start, p.Open);
                end = Math.Max(end, p.End);
            }
        }
        // 跨样式删除时配平选区左右仍有内容的定界符。普通编辑不会改写任何无关标记。
        string suffix = "";
        foreach (var p in _pairs.OrderBy(p => p.Open))
        {
            if (p.Open < start && p.After >= start && p.End <= end) suffix = Source[p.After..p.End] + suffix;
            if (p.Open >= start && p.First <= end && p.End > end) suffix += Source[p.Open..p.First];
        }
        return new(start, end, insert + suffix);
    }

    // 段落中间按 Enter 时，左右两段都应有完整的样式或链接。
    internal LineEdit Split(int index, string separator)
    {
        int point = index == 0 ? 0 : ToSource(index);
        string close = "", open = "";
        foreach (var pair in _pairs)
        {
            if (point == pair.First) point = pair.Open;
            if (point <= pair.First || point >= pair.After) continue;
            close += Source[pair.After..pair.End];
            open = Source[pair.Open..pair.First] + open;
        }
        return new(point, point, close + separator + open);
    }

    internal string Rewrite(string value)
    {
        if (value == Text) return Source;
        int a = 0, suffix = 0;
        while (a < value.Length && a < Text.Length && value[a] == Text[a]) a++;
        while (suffix < value.Length - a && suffix < Text.Length - a && value[^(suffix + 1)] == Text[^(suffix + 1)]) suffix++;
        var edit = Edit(a, Text.Length - suffix, value[a..(value.Length - suffix)]);
        return Source.Remove(edit.Start, edit.End - edit.Start).Insert(edit.Start, edit.Text);
    }

    internal string Toggle(int anchor, int length, string marker, string? closing = null)
    {
        int a = Math.Clamp(anchor, 0, Text.Length), b = Math.Clamp(a + length, a, Text.Length);
        if (a == b) return Source;
        int start = ToSource(a), end = EndOf(b);
        foreach (var p in _pairs)
        {
            if (start == p.First && end == p.After && Source[p.Open..p.First] == marker)
                return Source.Remove(p.After, p.End - p.After).Remove(p.Open, p.First - p.Open);
            if (start <= p.First && end >= p.After)
            {
                start = Math.Min(start, p.Open);
                end = Math.Max(end, p.End);
            }
            else if ((start < p.First && end > p.First) || (end > p.After && start < p.After))
                return Source;
        }
        return Source.Insert(end, closing ?? marker).Insert(start, marker);
    }
}
