using System.Globalization;
using System.Text;
using MD.Markdown;
using MD.Models;

namespace LiteReader.Models;

/// <summary>每个段落、代码区或表格单元格对应一个可定位的编辑片段。</summary>
internal sealed record MarkdownField(MarkdownFragment Fragment, MdBlock? Block, int BlockIndex,
    int QuoteDepth = 0, int ListDepth = 0, ListItemNode? Item = null, CodeFence? Fence = null,
    int Row = -1, int Column = -1, bool Literal = false)
{
    internal string Text => Fragment.View.Text;
    internal int Start => Fragment.Start;
    internal int End => Fragment.End;
    internal int Display(int source) => Fragment.Display(source);
    internal int Source(int index) => Fragment.Source(index);
    // 脚注序号等单个源码片段能投影出多个字形，方向键与删除键需要整体跨过。
    internal int Step(int index, bool backward)
    {
        int next = MarkdownBuffer.Step(Text, index, backward);
        while (next != index && next > 0 && next < Text.Length && Source(next) == Source(index))
            next = MarkdownBuffer.Step(Text, next, backward);
        return Display(Source(next));
    }

    internal bool IsCell => Column >= 0;
    internal bool IsCode => Fence != null;
    internal bool CanFormat => !Literal && !IsCode && Block is not (ImageBlock or ThematicBreakBlock);
}

internal readonly record struct MarkdownChange(LineEdit Edit, int Caret)
{
    internal MarkdownChange(LineEdit edit) : this(edit, edit.Start + edit.Text.Length) { }
}

/// <summary>
/// 编辑快照。解析器以 LF 为坐标系，两个编辑视图以磁盘原文为坐标系。
/// 每次操作只向同一个 DocumentModel 提交一段差异，不从显示文字重新序列化全文。
/// </summary>
internal sealed class MarkdownBuffer
{
    private static readonly MarkdownParser Parser = new();
    private readonly int[] _lines;
    private readonly int[] _rawLines;
    internal string Raw { get; }
    internal string Text { get; }
    internal MdDocument Parsed { get; }
    internal List<MarkdownField> Fields { get; } = [];
    internal string? Warning { get; }

    internal MarkdownBuffer(string text, string filePath)
    {
        Raw = text;
        Text = MarkdownParser.NormalizeNewLines(text);
        _lines = SourceMap.BuildLineStarts(Text);
        _rawLines = ReferenceEquals(Text, text) ? _lines : SourceMap.BuildLineStarts(text);
        try
        {
            Parsed = Parser.Parse(Text, filePath);
            foreach (var root in Parsed.Blocks)
                Emit(root, root.Index, 0, 0, null);
            // Markdig 把脚注定义集中到最后。按源位置排回去，保证选区、查找与编辑顺序一致。
            Fields.Sort((a, b) => a.Start.CompareTo(b.Start));
            IncludeBlankLines();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 少见的扩展语法解析失败时允许用户继续编辑原文。
            Warning = "Markdown 解析失败，已保留原文：" + ex.Message;
            Parsed = new MdDocument { FilePath = filePath };
            Fields.Clear();
            Fields.Add(new(Literal(0, Text.Length), null, 0, Literal: true));
        }
    }

    internal int ToRaw(int source) => ConvertOffset(source, _lines, _rawLines, Text.Length);
    internal int ToSource(int raw) => ConvertOffset(raw, _rawLines, _lines, Raw.Length);

    private static int ConvertOffset(int value, int[] from, int[] to, int length)
    {
        value = Math.Clamp(value, 0, length);
        if (from == to) return value;
        int i = SourceMap.LineOfOffset(from, value);
        int offset = value - from[i] + to[i];
        return i + 1 < to.Length ? Math.Min(offset, to[i + 1] - 1) : offset;
    }

    private MarkdownFragment Literal(int start, int end) =>
        new(start, new InlineProjection(Text[start..end], literal: true));

    private (int Start, int End) Lines(int first, int last) => SourceMap.LineRange(Text, first, last, _lines);

    private void Emit(MdBlock block, int index, int quotes, int lists, ListItemNode? marker)
    {
        (int a, int b) = Lines(block.SourceLine, block.SourceEndLine);
        switch (block)
        {
            case QuoteBlock quote:
                if (quote.Children.Count == 0 || quote.Children[^1].SourceEndLine < quote.SourceEndLine)
                    Fields.Add(new(Literal(b, b), block, index, quotes + 1, lists, marker));
                for (int i = 0; i < quote.Children.Count; i++)
                    Emit(quote.Children[i], index, quotes + 1, lists, i == 0 ? marker : null);
                break;
            case ListBlock list:
                foreach (var item in list.Items)
                {
                    if (item.Children.Count == 0)
                    {
                        int end = Lines(item.SourceLine, item.SourceLine).End;
                        Fields.Add(new(Literal(end, end), block, index, quotes, lists + 1, item));
                    }
                    for (int i = 0; i < item.Children.Count; i++)
                        Emit(item.Children[i], index, quotes, lists + 1, i == 0 ? item : null);
                }
                break;
            case TableBlock table when table.Rows.Count > 0 && table.Columns.Count > 0
                && table.Rows.All(row => row.SourceLine == row.SourceEndLine
                    && row.Fragments.Any(f => f != null)):
                for (int r = 0; r < table.Rows.Count; r++)
                {
                    var row = table.Rows[r];
                    for (int c = 0; c < row.Fragments.Count; c++)
                        if (row.Fragments[c] is { } fragment)
                            Fields.Add(new(fragment, table, index, quotes, lists, marker, Row: r, Column: c));
                }
                break;
            case CodeBlock code:
            {
                var fence = CodeFence.Find(Text, _lines, new TextPart(code.SourceLine, code.SourceEndLine, -1, false, true));
                if (code.IsFenced && !code.IsClosed && code.SourceEndLine > code.SourceLine)
                {
                    // 正在已有段落之间敲围栏时，还需允许在起始行输入语言名和 Enter。
                    int last = Lines(code.SourceLine, code.SourceLine).End;
                    Fields.Add(new(Literal(a, last), null, index, quotes, lists, marker, Literal: true));
                }
                if (fence is { } f && (!code.IsFenced || code.IsClosed || code.SourceEndLine > code.SourceLine))
                {
                    var view = InlineProjection.Code(Text[f.Start..f.End], f.Prefix);
                    Fields.Add(new(new(f.Start, view), code, index, quotes, lists, marker, f));
                }
                else
                    Fields.Add(new(Literal(a, b), code, index, quotes, lists, marker, Literal: true));
                break;
            }
            case ThematicBreakBlock:
                Fields.Add(new(Literal(a, b), block, index, quotes, lists, marker, Literal: true));
                break;
            default:
                Fields.Add(new(block.Fragment ?? Literal(a, b), block, index, quotes, lists, marker,
                    Literal: block.Fragment == null));
                break;
        }
    }

    private void IncludeBlankLines()
    {
        if (Fields.Count == 0)
        {
            Fields.Add(new(Literal(0, Text.Length), null, 0, Literal: Text.Trim().Length > 0));
            return;
        }
        // 一行空白是块间距，额外空行是可插入的段落。Enter 后即使没有 AST 节点，也始终有落点。
        var original = Fields.ToArray();
        Fields.Clear();
        int previousLine = 0;
        foreach (var field in original)
        {
            int first = field.IsCell && field.Block is TableBlock table ? table.Rows[field.Row].SourceLine
                : field.Block?.SourceLine ?? 0;
            for (int i = previousLine == 0 ? 1 : previousLine + 2; i < first - 1; i += 2)
                AddBlank(i, field.BlockIndex);
            Fields.Add(field);
            previousLine = Math.Max(previousLine, field.IsCell ? first : field.Block?.SourceEndLine ?? 0);
        }
        for (int i = previousLine + 2; i <= _lines.Length; i += 2)
            AddBlank(i, original[^1].BlockIndex);
        if (Text.EndsWith('\n') && Fields[^1].End < Text.Length && previousLine < _lines.Length)
            AddBlank(_lines.Length, original[^1].BlockIndex);
    }

    private void AddBlank(int line, int index)
    {
        var (a, b) = Lines(line, line);
        if (Text.AsSpan(a, b - a).Trim().IsEmpty)
            Fields.Add(new(Literal(a, b), null, index));
    }

    internal int IndexAt(int source)
    {
        int lo = 0, hi = Fields.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (Fields[mid].Start <= source) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return 0;
        if (lo < Fields.Count && source > Fields[lo - 1].End
            && Fields[lo].Start - source < source - Fields[lo - 1].End)
            return lo;
        return lo - 1;
    }

    internal MarkdownField At(int source) => Fields[IndexAt(source)];

    internal MarkdownChange? ToggleTask(MarkdownField field)
    {
        if (field.Item is not { IsTask: true } item) return null;
        var (a, b) = Lines(item.SourceLine, item.SourceLine);
        int box = Text.IndexOf('[', a, b - a);
        if (box < a || box + 2 >= b || Text[box + 2] != ']' || Text[box + 1] is not (' ' or 'x' or 'X'))
            return null;
        return new(new(box + 1, box + 2, item.IsChecked ? " " : "x"), field.Start);
    }

    internal MarkdownChange? Format(int start, int end, string marker, string? closing = null)
    {
        var field = At(start);
        if (!field.CanFormat || end > field.End || start == end) return null;
        int a = field.Display(start), b = field.Display(end);
        string result = field.Fragment.View.Toggle(a, b - a, marker, closing);
        if (result == field.Fragment.View.Source) return null;
        return new(new(field.Start, field.End, result));
    }

    internal MarkdownChange? Insert(int start, int end, string value)
    {
        value = TextFileFormat.ToLf(value);
        if (start == 0 && end == Text.Length && start != end)
            return new(new(0, end, value));
        var field = At(start);
        if (end > field.End && start != end)
        {
            var last = At(end);
            if (field.IsCell || last.IsCell || field.IsCode || last.IsCode || start < field.Start || end > last.End)
                return null;
            // 拒绝跨过视图中不可见的引用定义等内容。按 Ctrl+E 仍能完整编辑这些结构。
            int until = IndexAt(end);
            for (int i = IndexAt(start); i < until; i++)
            {
                int from = Fields[i].End, to = Fields[i + 1].Start;
                if (to < from) return null;
                var gap = Text.AsSpan(from, to - from);
                int newline = gap.LastIndexOf('\n');
                if (newline > 0 && !gap[..newline].Trim().IsEmpty) return null;
            }
            var left = field.Fragment.View.Edit(field.Display(start), field.Text.Length, "");
            var right = last.Fragment.View.Edit(0, last.Display(end), "");
            // 若只删除了两端样式的一部分，还要留下选区边缘的闭合标记和起始标记。
            string join = value + left.Text + field.Fragment.View.Source[left.End..]
                + last.Fragment.View.Source[..right.Start] + right.Text;
            return new(new(field.Start + left.Start, last.Start + right.End, join),
                field.Start + left.Start + value.Length);
        }
        int a = field.Display(start), b = field.Display(end);
        if (a == b && start != end) return null; // 查找命中了被隐藏的链接地址或块标记
        if (field.IsCode) return ChangeCode(field, new(a, b, value));
        if (field.IsCell) value = EscapeCell(value);
        var edit = field.Fragment.View.Edit(a, b, value);
        return new(new(field.Start + edit.Start, field.Start + edit.End, edit.Text),
            field.Start + edit.Start + value.Length);
    }

    internal static string EscapeCell(string value)
    {
        var builder = new StringBuilder(value.Length);
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '|' && slashes % 2 == 0) builder.Append('\\');
            if (c == '\n') builder.Append("<br>"); else builder.Append(c);
            slashes = c == '\\' ? slashes + 1 : 0;
        }
        return builder.ToString();
    }

    private MarkdownChange ChangeCode(MarkdownField field, LineEdit edit)
    {
        var fence = field.Fence!.Value;
        string code = field.Text.Remove(edit.Start, edit.End - edit.Start).Insert(edit.Start, edit.Text);
        var (a, b, body) = fence.Write(Text, code);
        int prefix = 0;
        if (a != field.Start)
        {
            int first = body.IndexOf('\n');
            prefix = first < 0 ? 0 : first + 1;
        }
        int position = edit.Start + edit.Text.Length;
        if (code.Length > 0 && fence.Prefix.Length != 0)
            prefix += (1 + code.AsSpan(0, position).Count('\n')) * fence.Prefix.Length;
        return new(new(a, b, body), a + prefix + position);
    }

    internal MarkdownChange? Enter(int start, int end, bool shift)
    {
        var field = At(start);
        int a = field.Display(start), b = field.Display(end);
        if (field.IsCell) return Insert(start, end, "\n");
        if (field.IsCode && end <= field.End)
            return ChangeCode(field, EditingRules.CodeIndent(field.Text, a, b, enter: true));
        if (start != end) return Insert(start, end, shift ? "\n" : "\n\n");
        if (field.Block is HeadingBlock heading && a == field.Text.Length)
        {
            int after = Lines(heading.SourceLine, heading.SourceEndLine).End;
            return new(new(after, after, shift ? "\n" : "\n\n"));
        }
        int line = SourceMap.LineOfOffset(_lines, start) + 1;
        var (first, last) = Lines(line, line);
        string raw = Text[first..last];
        if (!shift && start == last && EditingRules.ClosingFence(raw, raw.Length) is { } close)
            return new(new(start, start, "\n\n" + close), start + 1);
        if (!shift && EditingRules.Enter(raw, start - first, field.Literal) is { } edit)
        {
            if (edit.Start != edit.End)
                return new(new(first + edit.Start, first + edit.End, edit.Text.Length == 0 && first > 0 ? "\n" : edit.Text));
            var split = field.Fragment.View.Split(a, edit.Text);
            return new(new(field.Start + split.Start, field.Start + split.End, split.Text));
        }
        return Insert(start, end, "\n");
    }

    internal MarkdownChange? LeaveBlock(int caret)
    {
        var field = At(caret);
        if (field.Block is not (CodeBlock or TableBlock)) return null;
        int after = Lines(field.Block.SourceLine, field.Block.SourceEndLine).End;
        if (after >= Text.Length) return new(new(after, after, "\n\n"));
        int nextLine = SourceMap.LineOfOffset(_lines, after) + 2;
        var (start, end) = Lines(nextLine, nextLine);
        if (start == end && end == Text.Length) return new(new(start, start, ""), start);
        return new(new(after, after, "\n\n"));
    }

    internal MarkdownChange? Indent(int start, int end, bool unindent)
    {
        var f = At(start);
        if (f.IsCode && end <= f.End)
            return ChangeCode(f, EditingRules.CodeIndent(f.Text, f.Display(start), f.Display(end), false, unindent));
        if (f.IsCell || end > f.End) return null;
        int first = _lines[SourceMap.LineOfOffset(_lines, start)];
        if (f.ListDepth > 0 && !unindent)
            return new(new(first, first, "  "), start + 2);
        if (!unindent) return Insert(start, end, "    ");
        int n = 0;
        while (n < 2 && first + n < start && Text[first + n] == ' ') n++;
        return new(new(first, first + n, ""), start - n);
    }

    internal MarkdownChange? Delete(int start, int end, bool backward)
    {
        if (start != end) return Insert(start, end, "");
        int index = IndexAt(start);
        var f = Fields[index];
        int p = f.Display(start);
        int next = f.Step(p, backward);
        if (next != p)
            return Insert(f.Source(Math.Min(p, next)), f.Source(Math.Max(p, next)), "");
        if (f.IsCell || f.IsCode) return null;
        int first = _lines[SourceMap.LineOfOffset(_lines, f.Start)];
        if (backward && f.Start > first && (f.Item != null || f.QuoteDepth > 0 || f.Block is HeadingBlock))
            return new(new(first, f.Start, ""));
        int neighbor = index + (backward ? -1 : 1);
        if ((uint)neighbor >= Fields.Count) return null;
        var other = Fields[neighbor];
        if (other.IsCell || other.IsCode) return null;
        int a = backward ? other.End : f.End;
        int b = backward ? f.Start : other.Start;
        if (a > b || !Text.AsSpan(a, b - a).Trim().IsEmpty) return null;
        return new(new(a, b, ""));
    }

    internal static int Step(string text, int index, bool backward)
    {
        if (!backward)
            return index >= text.Length ? text.Length : index + StringInfo.GetNextTextElementLength(text, index);
        if (index <= 0) return 0;
        // 常用中英文无需为整段文字分配字素数组。
        char last = text[index - 1];
        if (last < 0x0300 || last is >= '\u4e00' and <= '\u9fff') return index - 1;
        int[] starts = StringInfo.ParseCombiningCharacters(text[..index]);
        return starts[^1];
    }

    internal int Apply(DocumentModel document, MarkdownChange change)
    {
        if (!ReferenceEquals(Raw, document.Text))
            throw new InvalidOperationException("文档已改变，请重新定位。");
        var (start, end, insert) = change.Edit;
        int caret = change.Caret;
        // 代码块与格式切换可能给出整个片段。缩小替换范围，原有的混合换行也不会被重写。
        int left = 0, right = 0;
        while (left < insert.Length && start + left < end && insert[left] == Text[start + left]) left++;
        while (right < insert.Length - left && end - right > start + left && insert[^(right + 1)] == Text[end - 1 - right]) right++;
        int before = ToRaw(start + left), after = ToRaw(end - right);
        string middle = insert[left..(insert.Length - right)];
        string raw = document.NewLine == "\n" ? middle : middle.Replace("\n", document.NewLine);
        int result = caret <= start + left ? ToRaw(caret)
            : caret >= start + insert.Length - right ? ToRaw(caret - insert.Length + end - start) + raw.Length - (after - before)
            : before + caret - start - left + (document.NewLine.Length - 1) * middle.AsSpan(0, caret - start - left).Count('\n');
        document.Replace(before, after - before, raw);
        return Math.Clamp(result, 0, document.CharCount);
    }
}
