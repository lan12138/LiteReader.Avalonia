// MD · 块容器继续负责徽标、缩进、引用竖线、代码围栏和单元格，文本仅编辑容器内的内容。
using System.Text.RegularExpressions;
using MD.Models;

namespace MD.Markdown;

/// <summary>可编辑叶节点在顶层块中的相对行号。上方插入行时不需要重新绑定。</summary>
internal readonly record struct TextPart(int First, int Last, int Column, bool Heading, bool Code)
{
    internal static TextPart For(MdBlock root, MdBlock leaf, int row = -1, int col = -1)
    {
        int first = leaf.SourceLine, last = leaf.SourceEndLine;
        if (leaf is TableBlock table && row >= 0)
            first = last = table.Rows[row].SourceLine;
        return new(first - root.SourceLine + 1, last - root.SourceLine + 1, col,
            leaf is HeadingBlock, leaf is CodeBlock);
    }

    /// <summary>只在可验证的原文区间内写入，不重新拼接其他 Markdown 内容。</summary>
    internal (int Start, int End)? Locate(string source, int[] lines, bool nested)
    {
        if (First < 1 || Last < First || Last > lines.Length) return null;
        var (a, b) = SourceMap.LineRange(source, First, Last, lines);
        if (Code)
        {
            var fence = CodeFence.Find(source, lines, this);
            return fence is { } f ? (f.Start, f.End) : null;
        }
        if (Column >= 0)
        {
            while (a < b && source[a] == ' ') a++;
            if (a < b && source[a] == '|') a++;
            int n = 0;
            for (int i = a; i <= b; i++)
            {
                if (i < b && source[i] == '\\') { i++; continue; }
                if (i < b && source[i] != '|') continue;
                if (n++ == Column)
                {
                    while (a < i && source[a] is ' ' or '\t') a++;
                    while (i > a && source[i - 1] is ' ' or '\t') i--;
                    return (a, i);
                }
                a = i + 1;
            }
            return null;
        }
        if (nested)
        {
            var marker = Regex.Match(source[a..b], @"^[ \t]*(?:(?:>[ \t]*|(?:[-*+]|\d{1,9}[.)])[ \t]+(?:\[[ xX]\][ \t]+)?))*");
            a += marker.Length;
        }
        if (Heading)
        {
            string h = source[a..b];
            var prefix = Regex.Match(h, @"^ {0,3}#{1,6}(?:[ \t]+|$)");
            if (prefix.Success)
            {
                a += prefix.Length;
                b -= Regex.Match(source[a..b], @"[ \t]+#+[ \t]*$").Length;
            }
            else if (Last > First)
                b = lines[Last - 1] - 1;
        }
        return a <= b ? (a, b) : null;
    }
}

/// <summary>分离围栏、容器前缀和代码。原样保留语言、附加参数、缩进和末尾空行。</summary>
internal readonly record struct CodeFence(int Start, int End, int Open, int Close, int Width, string Prefix)
{
    internal static CodeFence? Find(string source, int[] lines, TextPart part)
    {
        if (part.First < 1 || part.Last < part.First || part.Last > lines.Length) return null;
        var (a, b) = SourceMap.LineRange(source, part.First, part.Last, lines);
        var opening = source[a..(part.First == part.Last ? b : lines[part.First] - 1)];
        var match = Regex.Match(opening, @"^(?<prefix>[ \t>]*(?:(?:[-+*]|\d+[.)])[ \t]+)?)(?<mark>~{3,}|\x60{3,})");
        if (!match.Success)
        {
            // 无围栏的缩进代码块只隐藏结构缩进。
            if (opening.StartsWith("    ")) return new(a, b, -1, -1, 0, "    ");
            if (opening.StartsWith('\t')) return new(a, b, -1, -1, 0, "\t");
            return null;
        }
        var mark = match.Groups["mark"];
        var prefix = Regex.Replace(match.Groups["prefix"].Value, @"[^>\t]", " ");
        int first = part.First == part.Last ? b : lines[part.First];
        int last = lines[part.Last - 1];
        var tail = source[last..b];
        int indent = 0;
        while (indent < tail.Length && tail[indent] is ' ' or '\t' or '>') indent++;
        var close = tail.AsSpan(indent).TrimEnd();
        bool closed = first <= last && close.Length >= mark.Length &&
            close.IndexOfAnyExcept(mark.Value[0]) < 0;
        int end = closed ? Math.Max(first, last - 1) : b;
        return new(first, end, a + mark.Index, closed ? last + indent : -1, mark.Length, prefix);
    }

    internal string Read(string source)
    {
        string body = source[Start..End];
        string prefix = Prefix;
        return prefix == "" ? body : string.Join('\n', body.Split('\n').Select(line =>
            line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..] : line));
    }

    internal (int Start, int End, string Text) Write(string source, string code)
    {
        string body = code;
        if (Prefix != "" && code.Length > 0)
            body = Prefix + code.Replace("\n", "\n" + Prefix);
        if (Start == End && body.Length > 0 && (Start == 0 || source[Start - 1] != '\n'))
            body = "\n" + body;
        if (Start == End && body.Length > 0 && Close >= 0 && source[Start] != '\n') body += "\n";

        if (Open < 0) return (Start, End, body);

        // 粘贴示例代码时可能含独立的闭栏。同步加长外层围栏，防止其后的正文被吞掉。
        int width = Width;
        foreach (var line in code.Split('\n'))
        {
            var trimmed = line.AsSpan().Trim();
            if (trimmed.Length >= width && trimmed.IndexOfAnyExcept(source[Open]) < 0)
                width = trimmed.Length + 1;
        }
        if (width == Width) return (Start, End, body);
        var extra = new string(source[Open], width - Width);
        return (Open, Close < 0 ? End : Close, extra + source[Open..Start] + body +
            (Close < 0 ? "" : source[End..Close] + extra));
    }
}

/// <summary>在同一份源码快照上按从后向前的顺序合并多处输入。</summary>
internal static class BlockText
{
    internal static string Merge(string source, IEnumerable<(int Start, int End, string Text)> edits)
    {
        int limit = source.Length;
        foreach (var (first, end, text) in edits.OrderByDescending(e => e.Start))
        {
            if (first < 0 || first > end || end > limit)
                throw new InvalidOperationException("编辑区间重叠，已保留原文和草稿。");
            source = string.Concat(source.AsSpan(0, first), text, source.AsSpan(end));
            limit = first;
        }
        return source;
    }

    /// <summary>求出内容未变的前、后缀。中间增删行不会让其后的每一项都触发替换。</summary>
    internal static (int Start, int OldEnd, int NewEnd) Difference(
        IReadOnlyList<MdBlock> oldBlocks, string before, int[] oldLines,
        IReadOnlyList<MdBlock> newBlocks, string after, int[] newLines)
    {
        bool Same(int a, int b)
        {
            var old = oldBlocks[a];
            var next = newBlocks[b];
            if (old.GetType() != next.GetType() || old.SourceLine <= 0 || next.SourceLine <= 0 ||
                old.Depth != next.Depth || old.SourceEndLine - old.SourceLine != next.SourceEndLine - next.SourceLine)
                return false;
            var x = SourceMap.LineRange(before, old.SourceLine, old.SourceEndLine, oldLines);
            var y = SourceMap.LineRange(after, next.SourceLine, next.SourceEndLine, newLines);
            return before.AsSpan(x.Start, x.End - x.Start).SequenceEqual(after.AsSpan(y.Start, y.End - y.Start));
        }
        int first = 0, left = oldBlocks.Count, right = newBlocks.Count;
        while (first < left && first < right && Same(first, first)) first++;
        while (left > first && right > first && Same(left - 1, right - 1)) { left--; right--; }
        return (first, left, right);
    }

    /// <summary>复用已挂载的控件时，事件闭包中的子项也要同步行号。</summary>
    internal static void Shift(MdBlock block, int delta)
    {
        if (delta == 0) return;
        block.SourceLine += delta;
        block.SourceEndLine += delta;
        if (block is ListBlock list)
            foreach (var item in list.Items)
            {
                item.SourceLine += delta;
                item.SourceEndLine += delta;
                foreach (var child in item.Children) Shift(child, delta);
            }
        if (block is QuoteBlock quote)
            foreach (var child in quote.Children) Shift(child, delta);
        if (block is TableBlock table)
            foreach (var row in table.Rows)
            {
                row.SourceLine += delta;
                row.SourceEndLine += delta;
            }
    }
}
