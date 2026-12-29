// ============================================================
//  MD — Markdown 源映射（Source Map）
//  路径：src/Markdown/SourceMap.cs
//
//  修改：2026-11-29  初建（所见即所得编辑 · 阶段 1）
//
//  职责：把 MdBlock 的 SourceLine/SourceEndLine（1 起始行号）与
//  原始文档源码互相定位，支持按块切片与按块替换，是「块级点选编辑」
//  的行号级基础。
//
//  设计要点：
//    · 用行号而非字符偏移：解析前 MarkdownParser.NormalizeNewLines
//      会把 CRLF 折成 LF，Markdig 的字符偏移对不上含 CRLF 的原文，
//      而行号对换行风格免疫。
//    · 所有切片/替换都直接操作原始文本（保留 CRLF/CR/LF 混合原样）；
//      替换文本统一成原文档的主导换行风格（复用 TextFileFormat），
//      编码/BOM/换行三元组保真仍由保存链路的 TextFileFormat.Encode 承担。
//    · 零 UI 依赖、零 Markdig 依赖，测试工程可直接链接本文件。
// ============================================================

using MD.Models;

namespace MD.Markdown;

/// <summary>行号级源映射：块 ↔ 源码行区间的切片与替换。</summary>
public static class SourceMap
{
    /// <summary>
    /// 统计每行首个字符在文本中的偏移（0 基行号）。
    /// 支持 CRLF / LF / CR 三种行终止；末行无行终止也算一行。
    /// </summary>
    public static int[] BuildLineStarts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                starts.Add(i + 1);
            }
            else if (c == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return starts.ToArray();
    }

    /// <summary>字符偏移落在哪一行（0 基）。负值钳制到 0，超出末尾钳制到最后一行。</summary>
    public static int LineOfOffset(int[] lineStarts, int offset)
    {
        ArgumentNullException.ThrowIfNull(lineStarts);
        if (lineStarts.Length == 0)
            return 0;
        if (offset < 0)
            offset = 0;

        int lo = 0, hi = lineStarts.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (lineStarts[mid] <= offset)
                lo = mid;
            else
                hi = mid - 1;
        }
        return lo;
    }

    /// <summary>一次建索引，多块比较复用。行区间为 1 起始，末尾换行不属于正文。</summary>
    internal static (int Start, int End) LineRange(string text, int startLine, int endLine, int[]? starts = null)
    {
        starts ??= BuildLineStarts(text);
        int first = Math.Clamp(startLine - 1, 0, starts.Length - 1);
        int last = Math.Clamp(endLine - 1, first, starts.Length - 1);
        int end = last + 1 == starts.Length ? text.Length : starts[last + 1];
        if (end > starts[last] && text[end - 1] == '\n') end--;
        if (end > starts[last] && text[end - 1] == '\r') end--;
        return (starts[first], end);
    }

    /// <summary>比较两个块的真实源文本，不为每块重新扫描全文或产生临时字符串。</summary>
    internal static bool SameBlock(MdBlock a, string oldText, int[] oldStarts,
                                   MdBlock b, string newText, int[] newStarts)
    {
        if (a.GetType() != b.GetType() || a.Depth != b.Depth || a.SourceLine <= 0
            || a.SourceLine != b.SourceLine || a.SourceEndLine != b.SourceEndLine
            || (a is HeadingBlock h && b is HeadingBlock k && (h.Level != k.Level || h.Anchor != k.Anchor)))
            return false;
        var x = LineRange(oldText, a.SourceLine, a.SourceEndLine, oldStarts);
        var y = LineRange(newText, b.SourceLine, b.SourceEndLine, newStarts);
        return oldText.AsSpan(x.Start, x.End - x.Start).SequenceEqual(newText.AsSpan(y.Start, y.End - y.Start));
    }

    /// <summary>取某块的源码（按行区间切片，不含块尾行终止符）。未知行号返回空串。</summary>
    public static string GetBlockSource(string text, MdBlock block)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(block);
        return GetLineRangeSource(text, block.SourceLine, block.SourceEndLine);
    }

    /// <summary>取行号区间 [startLine, endLine]（均 1 起始、含）的源码，不含行终止符。</summary>
    public static string GetLineRangeSource(string text, int startLine, int endLine)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (startLine <= 0 || endLine < startLine)
            return string.Empty;

        var (s, e) = LineRange(text, startLine, endLine);
        return text.Substring(s, e - s);
    }

    /// <summary>
    /// 把某块的源码整块替换为 replacement（块级点选编辑的提交入口）。
    /// replacement 的换行统一成原文档主导换行风格，尾部换行会被裁掉（块与块
    /// 之间的空行分隔不属于块源码）。行号未知时原样返回。
    /// </summary>
    public static string ReplaceBlockSource(string text, MdBlock block, string? replacement)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(block);
        return ReplaceLineRangeSource(text, block.SourceLine, block.SourceEndLine, replacement);
    }

    /// <summary>替换行号区间 [startLine, endLine]（均 1 起始、含）的源码。</summary>
    public static string ReplaceLineRangeSource(string text, int startLine, int endLine, string? replacement)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (startLine <= 0 || endLine < startLine)
            return text;

        var (s, e) = LineRange(text, startLine, endLine);
        string newLine = TextFileFormat.DetectNewLine(text);
        string normalized = TextFileFormat.NormalizeNewLines(replacement ?? string.Empty, newLine)
                                         .TrimEnd('\r', '\n');
        return string.Concat(text.AsSpan(0, s), normalized, text.AsSpan(e));
    }

    /// <summary>文本总行数（1 起始计数语义下的行号上限）。空文本为 0。</summary>
    public static int CountLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
            return 0;
        return BuildLineStarts(text).Length;
    }
}
