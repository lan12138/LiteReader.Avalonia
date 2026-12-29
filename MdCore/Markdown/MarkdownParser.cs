// -----------------------------------------------------------------------------
//  MD - 跨平台 Markdown 阅读器
//  文件：Markdown/MarkdownParser.cs
//  说明：Markdown -> 领域模型 的单向转换。
//        · 语法分析交给 Markdig（与 CommonMark 高度一致，速度快）
//        · 输出 MD.Models 中的 Block/Inline 模型，渲染层完全原生（不用 WebView）
//        · 同时产出扁平块索引与大纲（目录），供虚拟化渲染与跳转使用
//
//  ⚠ 命名约定：本文件同时引用 Markdig 与本项目的类型，而两边存在大量同名类型
//    （HeadingBlock / ParagraphBlock / ListBlock / CodeBlock / …）。
//    为避免 CS0104 二义性，Markdig 侧的类型**一律走 Md* 别名**，
//    并且不 `using Markdig.Syntax;`。新增代码请沿用这一约定。
//
//  ⚠ 特别注意：Markdig 的「块基类」别名**不能**叫 MdBlock，
//    因为本项目模型里已经有一个 MD.Models.MdBlock，而 using 别名的优先级
//    高于 using 命名空间导入的类型 —— 撞名会让整份文件的 MdBlock 全部
//    指向 Markdig 的 Block，引发一串 CS0029 / CS1061 / CS8121。
//    故 Markdig 基类别名固定为 MdSourceBlock。未被占用的 Md* 别名可继续使用。
//
//  作者：MD
//  创建：2026-09-21
//  修改：2026-09-21  初版
//  修改：2026-09-21  改为 Markdig 类型别名化，消除与领域模型的命名冲突
//  修改：2026-09-21  MdBlock 别名与领域模型撞名 → 更名为 MdSourceBlock
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax.Inlines;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.TaskLists;
using MD.Models;

// ---- Markdig 块级类型别名（避免与 MD.Models 同名类型冲突） ----
// MdSourceBlock = 语法树节点基类；项目模型基类 MdBlock 保持原名不动。
using MdSourceBlock = Markdig.Syntax.Block;
using MdContainerBlock = Markdig.Syntax.ContainerBlock;
using MdLeafBlock = Markdig.Syntax.LeafBlock;
using MdBlankLineBlock = Markdig.Syntax.BlankLineBlock;
using MdHeadingBlock = Markdig.Syntax.HeadingBlock;
using MdParagraphBlock = Markdig.Syntax.ParagraphBlock;
using MdQuoteBlock = Markdig.Syntax.QuoteBlock;
using MdListBlock = Markdig.Syntax.ListBlock;
using MdListItemBlock = Markdig.Syntax.ListItemBlock;
using MdCodeBlock = Markdig.Syntax.CodeBlock;
using MdFencedCodeBlock = Markdig.Syntax.FencedCodeBlock;
using MdThematicBreakBlock = Markdig.Syntax.ThematicBreakBlock;
using MdHtmlBlock = Markdig.Syntax.HtmlBlock;
using MdYamlFrontMatterBlock = Markdig.Extensions.Yaml.YamlFrontMatterBlock;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableColumnAlign = Markdig.Extensions.Tables.TableColumnAlign;

namespace MD.Markdown;

/// <summary>解析选项。</summary>
public sealed class ParseOptions
{
    /// <summary>是否解析 YAML Front Matter。</summary>
    public bool FrontMatter { get; init; } = true;

    /// <summary>是否启用脚注 / 定义列表 / 任务列表等 GFM 扩展。</summary>
    public bool Extensions { get; init; } = true;

    /// <summary>默认选项（开 Front Matter、开扩展）。</summary>
    public static readonly ParseOptions Default = new();
}

/// <summary>Markdown 解析器（线程安全，可复用）。</summary>
public sealed class MarkdownParser
{
    /// <summary>完整扩展管线（Advanced + 表格/强调扩展/脚注/定义列表/自动链接/Front Matter/Emoji）。</summary>
    private readonly MarkdownPipeline _full;
    /// <summary>精简管线（仅管道表格），供关闭扩展时使用。</summary>
    private readonly MarkdownPipeline _basic;

    /// <summary>构造解析器，预构建完整/精简两条 Markdig 管线（含精确源位置）。</summary>
    public MarkdownParser()
    {
        _full = new MarkdownPipelineBuilder()
            .UsePreciseSourceLocation()
            .UseAdvancedExtensions()
            .UsePipeTables()
            .UseGridTables()
            .UseEmphasisExtras()
            .UseTaskLists()
            .UseAutoIdentifiers()
            .UseFootnotes()
            .UseDefinitionLists()
            .UseAutoLinks()
            .UseYamlFrontMatter()
            .UseEmojiAndSmiley()
            .Build();

        _basic = new MarkdownPipelineBuilder()
            .UsePreciseSourceLocation()
            .UsePipeTables()
            .Build();
    }

    /// <summary>
    /// 把 Markdown 源码解析为文档模型。
    /// </summary>
    /// <param name="markdown">Markdown 源码（CRLF/CR 会先折算成 LF 再解析）。</param>
    /// <param name="filePath">文档文件路径（空则显示名用「未命名」）。</param>
    /// <param name="options">解析选项；null 取 <see cref="ParseOptions.Default"/>。</param>
    /// <returns>解析出的文档模型（块序列、大纲、字数统计、锚点索引、耗时）。</returns>
    public MdDocument Parse(string markdown, string filePath, ParseOptions? options = null)
    {
        options ??= ParseOptions.Default;
        var sw = Stopwatch.StartNew();

        markdown ??= string.Empty;
        markdown = NormalizeNewLines(markdown);

        var pipeline = options.Extensions ? _full : _basic;
        var doc = Markdig.Markdown.Parse(markdown, pipeline);

        var builder = new BlockBuilder(markdown);
        string? frontMatter = null;

        foreach (var block in doc)
        {
            if (block is MdYamlFrontMatterBlock yaml)
            {
                // Front Matter 不进入正文渲染，仅作为元数据保留
                frontMatter = yaml.Lines.ToString()?.Trim() ?? string.Empty;
                continue;
            }

            builder.ConvertBlock(block, 0);
        }

        var blocks = builder.Finish();

        int words = 0, chars = 0;
        foreach (var b in blocks)
            CountText(b, ref words, ref chars);

        var outline = BuildOutline(blocks);

        var anchorIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in blocks)
        {
            if (b is HeadingBlock h && !string.IsNullOrEmpty(h.Anchor))
                anchorIndex.TryAdd(h.Anchor, h.Index);
        }

        var name = string.IsNullOrEmpty(filePath) ? "未命名" : Path.GetFileName(filePath);

        return new MdDocument
        {
            FilePath = filePath,
            DisplayName = name,
            Blocks = blocks,
            Outline = outline,
            FrontMatter = frontMatter,
            SourceLineCount = markdown.Length == 0 ? 0 : CountLines(markdown),
            WordCount = words,
            CharCount = chars,
            ParseTime = sw.Elapsed,
            AnchorIndex = anchorIndex,
        };
    }

    /// <summary>
    /// 统计行数（按 '\n' 计数，调用前文本已规一化为 LF）。
    /// </summary>
    /// <param name="text">已规一化的文本。</param>
    /// <returns>总行数（至少为 1）。</returns>
    private static int CountLines(string text)
    {
        int n = 1;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') n++;
        return n;
    }

    /// <summary>
    /// 把 CRLF/CR 折算成 LF（解析前规一化，行号对换行风格免疫）。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <returns>仅用 \n 换行的文本；无 \r 时原样返回。</returns>
    internal static string NormalizeNewLines(string text)
    {
        if (text.IndexOf('\r') < 0)
            return text;

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    continue;
                sb.Append('\n');
            }
            else
            {
                sb.Append(text[i]);
            }
        }
        return sb.ToString();
    }

    // -----------------------------------------------------------------------
    // 大纲
    // -----------------------------------------------------------------------

    /// <summary>
    /// 由扁平块序列构建标题大纲（缩进层级按最小级别压缩跳级）。
    /// </summary>
    /// <param name="blocks">文档块序列。</param>
    /// <returns>大纲节点序列（仅含标题块）。</returns>
    private static IReadOnlyList<OutlineNode> BuildOutline(IReadOnlyList<MdBlock> blocks)
    {
        var list = new List<OutlineNode>();

        int minLevel = 7;
        foreach (var b in blocks)
            if (b is HeadingBlock h && h.Level < minLevel)
                minLevel = h.Level;
        if (minLevel > 6)
            minLevel = 1;

        foreach (var b in blocks)
        {
            if (b is not HeadingBlock h)
                continue;

            list.Add(new OutlineNode
            {
                Level = h.Level,
                Text = string.IsNullOrWhiteSpace(h.Text) ? "(空标题)" : h.Text,
                Anchor = h.Anchor,
                BlockIndex = h.Index,
                SourceLine = h.SourceLine,
                Indent = Math.Max(0, h.Level - minLevel),
            });
        }

        return list;
    }

    // -----------------------------------------------------------------------
    // 统计
    // -----------------------------------------------------------------------

    /// <summary>
    /// 递归统计一个块的字数/字符数（代码、引用、列表、表格都计入）。
    /// </summary>
    /// <param name="block">待统计的块。</param>
    /// <param name="words">累计字数（引用传递）。</param>
    /// <param name="chars">累计字符数（引用传递）。</param>
    private static void CountText(MdBlock block, ref int words, ref int chars)
    {
        switch (block)
        {
            case HeadingBlock h:
                CountInlines(h.Inlines, ref words, ref chars);
                break;
            case ParagraphBlock p:
                CountInlines(p.Inlines, ref words, ref chars);
                break;
            case CodeBlock c:
                chars += c.Code.Length;
                words += CountLatinWords(c.Code);
                break;
            case QuoteBlock q:
                foreach (var child in q.Children)
                    CountText(child, ref words, ref chars);
                break;
            case ListBlock l:
                foreach (var item in l.Items)
                    foreach (var child in item.Children)
                        CountText(child, ref words, ref chars);
                break;
            case TableBlock t:
                foreach (var row in t.Rows)
                    foreach (var cell in row.Cells)
                        CountInlines(cell, ref words, ref chars);
                break;
            case HtmlBlock html:
                chars += html.Html.Length;
                break;
        }
    }

    /// <summary>
    /// 统计一段行内元素的字数/字符数（先收集纯文本，再 CJK+拉丁分别计词）。
    /// </summary>
    /// <param name="nodes">行内元素序列。</param>
    /// <param name="words">累计字数（引用传递）。</param>
    /// <param name="chars">累计字符数（引用传递）。</param>
    private static void CountInlines(IReadOnlyList<InlineNode> nodes, ref int words, ref int chars)
    {
        var sb = new StringBuilder();
        CollectText(nodes, sb);
        var text = sb.ToString();
        chars += text.Length;
        words += CountCjk(text) + CountLatinWords(text);
    }

    /// <summary>
    /// 统计 CJK 字符个数（含兼容汉字与全角符号，每个字符计 1 字）。
    /// </summary>
    /// <param name="text">待统计文本。</param>
    /// <returns>CJK 字符个数。</returns>
    internal static int CountCjk(string text)
    {
        int n = 0;
        foreach (var ch in text)
        {
            if ((ch >= 0x2E80 && ch <= 0x9FFF) ||
                (ch >= 0xF900 && ch <= 0xFAFF) ||
                (ch >= 0xFF00 && ch <= 0xFFEF))
                n++;
        }
        return n;
    }

    /// <summary>
    /// 统计拉丁词个数（连续的字母/数字算一个词）。
    /// </summary>
    /// <param name="text">待统计文本。</param>
    /// <returns>拉丁单词个数。</returns>
    internal static int CountLatinWords(string text)
    {
        int n = 0;
        bool inWord = false;
        foreach (var ch in text)
        {
            bool isWord = char.IsLetterOrDigit(ch) && ch < 0x2E80;
            if (isWord && !inWord)
                n++;
            inWord = isWord;
        }
        return n;
    }

    /// <summary>
    /// 把行内元素收集为纯文本（图片取 Alt、换行折为空格、嵌套递归展开）。
    /// </summary>
    /// <param name="nodes">行内元素序列。</param>
    /// <param name="sb">文本收集缓冲。</param>
    internal static void CollectText(IReadOnlyList<InlineNode> nodes, StringBuilder sb)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TextNode t: sb.Append(t.Text); break;
                case CodeNode c: sb.Append(c.Text); break;
                case LineBreakNode: sb.Append(' '); break;
                case ImageNode i: sb.Append(i.Alt); break;
                case EmphasisNode e: CollectText(e.Children, sb); break;
                case LinkNode l: CollectText(l.Children, sb); break;
            }
        }
    }

    // =======================================================================
    // 内部：Markdig AST -> 领域模型
    // =======================================================================

    /// <summary>Markdig AST → 领域模型的转换器：逐块转换并回填源行区间。</summary>
    private sealed class BlockBuilder
    {
        /// <summary>已转换的扁平块序列。</summary>
        private readonly List<MdBlock> _blocks = new();
        /// <summary>已用过的标题锚点（保证锚点唯一）。</summary>
        private readonly HashSet<string> _usedAnchors = new(StringComparer.OrdinalIgnoreCase);

        // 规一化文本（LF）的行起点表：把 Markdig 的 Span 偏移换算成行号。
        // 行号对换行风格免疫，可安全用在未规一化的原始文本上（见 SourceMap）。
        /// <summary>规一化文本（LF）的行起点表，用于 Span 偏移 → 行号换算。</summary>
        private readonly int[] _lineStarts;
        private readonly string _source;

        /// <summary>构造转换器。</summary>
        public BlockBuilder(string source)
        {
            _source = source;
            _lineStarts = SourceMap.BuildLineStarts(source);
        }

        private MarkdownFragment? Fragment(int start, int end, ContainerInline? inline, bool trim = false)
        {
            if (start < 0 || end < start || end > _source.Length) return null;
            if (trim || inline?.FirstChild is TaskList)
            {
                if (inline?.FirstChild is TaskList task) start = Math.Min(end, task.Span.End + 1);
                while (start < end && _source[start] is ' ' or '\t') start++;
                if (trim) while (end > start && _source[end - 1] is ' ' or '\t') end--;
            }
            return new(start, new InlineProjection(_source[start..end], inline, start));
        }

        /// <summary>
        /// 给转换结果回填源行区间（1 起始，含）。以 Markdig 的 Span 为准：
        /// 起始行用 block.Line，结束行由 Span.End 偏移换算（Markdig 的
        /// Span.End 是闭区间尾字符位置）。
        /// </summary>
        private T Map<T>(T result, MdSourceBlock src) where T : MdBlock
        {
            // Setext 的 Line 指向下划线，标题正文起点在 Span.Start。
            result.SourceLine = src is MdHeadingBlock { IsSetext: true }
                ? SourceMap.LineOfOffset(_lineStarts, src.Span.Start) + 1 : src.Line + 1;
            result.SourceEndLine = SourceMap.LineOfOffset(_lineStarts, Math.Max(src.Span.Start, src.Span.End)) + 1;
            // 未闭合的围栏有时仅把开头一行计入 Span，正文仍保存在 Lines 中。
            if (src is MdFencedCodeBlock fence && fence.Lines.Count > 0)
                result.SourceEndLine = Math.Max(result.SourceEndLine,
                    Math.Min(_lineStarts.Length, result.SourceLine + fence.Lines.Count));
            if (src is MdLeafBlock leaf && result is ParagraphBlock or HeadingBlock or ImageBlock)
            {
                int start = src.Span.Start;
                int end = SourceMap.LineRange(_source, result.SourceLine, result.SourceEndLine, _lineStarts).End;
                if (src is MdHeadingBlock h)
                {
                    if (h.IsSetext && result.SourceEndLine > result.SourceLine)
                        end = _lineStarts[result.SourceEndLine - 1] - 1;
                    else
                    {
                        while (start < end && _source[start] == '#') start++;
                        while (start < end && _source[start] is ' ' or '\t') start++;
                        int visibleEnd = Math.Max(start, h.Span.End + 1);
                        if (visibleEnd < end && !_source.AsSpan(visibleEnd, end - visibleEnd).Trim().IsEmpty)
                            end = visibleEnd;
                    }
                }
                result.Fragment = Fragment(start, end, leaf.Inline);
            }
            return result;
        }

        /// <summary>给列表项 / 表格行一类子节点回填源行区间。</summary>
        private void MapRange(MdSourceBlock src, out int startLine, out int endLine)
        {
            startLine = src.Line + 1;
            endLine = SourceMap.LineOfOffset(_lineStarts, Math.Max(src.Span.Start, src.Span.End)) + 1;
        }

        /// <summary>
        /// 收尾：给全部块回填扁平索引，返回最终块序列。
        /// </summary>
        /// <returns>带 Index 的块序列。</returns>
        public IReadOnlyList<MdBlock> Finish()
        {
            for (int i = 0; i < _blocks.Count; i++)
                _blocks[i].Index = i;
            return _blocks;
        }

        /// <summary>
        /// 转换一个顶层块并入列（容器块在内部递归展开）。
        /// </summary>
        /// <param name="block">Markdig 块节点。</param>
        /// <param name="depth">嵌套深度（顶层 0）。</param>
        public void ConvertBlock(MdSourceBlock block, int depth)
        {
            foreach (var converted in Convert(block, depth))
                _blocks.Add(converted);
        }

        /// <summary>
        /// 按 Markdig 节点类型分派转换（标题/段落/列表/引用/表格/代码/HTML/数学块…）。
        /// </summary>
        /// <param name="block">Markdig 块节点。</param>
        /// <param name="depth">嵌套深度。</param>
        /// <returns>转换出的 0..n 个领域块。</returns>
        private IEnumerable<MdBlock> Convert(MdSourceBlock block, int depth)
        {
            switch (block)
            {
                case MdHeadingBlock heading:
                {
                    var inlines = ConvertInlines(heading.Inline);
                    var text = PlainText(inlines);
                    yield return Map(new HeadingBlock
                    {
                        Level = Math.Clamp(heading.Level, 1, 6),
                        Text = text,
                        Anchor = UniqueAnchor(text),
                        Inlines = inlines,
                        Depth = depth,
                        SourceLine = heading.Line + 1,
                    }, heading);
                    break;
                }

                case MdParagraphBlock para:
                {
                    // 整段只有一张图片 → 提升为图片块，便于大图展示
                    if (TryExtractSingleImage(para, out var imageUrl, out var alt))
                    {
                        yield return Map(new ImageBlock
                        {
                            Url = imageUrl,
                            Alt = alt,
                            Depth = depth,
                            SourceLine = para.Line + 1,
                        }, para);
                        break;
                    }

                    var inlines = ConvertInlines(para.Inline);
                    yield return Map(new ParagraphBlock
                    {
                        Inlines = inlines,
                        Depth = depth,
                        SourceLine = para.Line + 1,
                    }, para);
                    break;
                }

                case MdListBlock list:
                    yield return Map(ConvertList(list, depth), list);
                    break;

                case MdQuoteBlock quote:
                {
                    var children = new List<MdBlock>();
                    foreach (var child in quote)
                        children.AddRange(Convert(child, depth + 1));

                    yield return Map(new QuoteBlock
                    {
                        Children = children,
                        Depth = depth,
                        SourceLine = quote.Line + 1,
                    }, quote);
                    break;
                }

                case MdTable table:
                    yield return Map(ConvertTable(table, depth), table);
                    break;

                case MdThematicBreakBlock hr:
                    yield return Map(new ThematicBreakBlock { Depth = depth, SourceLine = hr.Line + 1 }, hr);
                    break;

                case MdCodeBlock code:
                {
                    var info = (code as MdFencedCodeBlock)?.Info ?? string.Empty;
                    yield return Map(new CodeBlock
                    {
                        IsFenced = code is MdFencedCodeBlock,
                        IsClosed = code is MdFencedCodeBlock { ClosingFencedCharCount: > 0 },
                        Language = code is MathBlock ? "math" : ExtractLanguage(info),
                        Info = info,
                        Code = code.Lines.ToString()?.TrimEnd('\n') ?? string.Empty,
                        Depth = depth,
                        SourceLine = code.Line + 1,
                    }, code);
                    break;
                }

                case Footnote note:
                {
                    bool first = true;
                    foreach (var child in note)
                    foreach (var converted in Convert(child, depth))
                    {
                        if (first)
                        {
                            converted.FootnoteLabel = note.Label;
                            converted.FootnoteNumber = note.Order;
                        }
                        first = false;
                        yield return converted;
                    }
                    break;
                }

                case MdHtmlBlock html:
                {
                    var text = html.Lines.ToString()?.TrimEnd('\n') ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(text))
                        yield break;

                    yield return Map(new HtmlBlock
                    {
                        Html = text,
                        Depth = depth,
                        SourceLine = html.Line + 1,
                    }, html);
                    break;
                }

                case MdBlankLineBlock:
                    yield break;

                // 兜底：容器块递归展开，叶子块降级为段落
                case MdContainerBlock container:
                {
                    foreach (var child in container)
                        foreach (var c in Convert(child, depth))
                            yield return c;
                    break;
                }

                case MdLeafBlock leaf when leaf.Inline is not null:
                {
                    var inlines = ConvertInlines(leaf.Inline);
                    if (inlines.Count == 0)
                        yield break;

                    yield return Map(new ParagraphBlock
                    {
                        Inlines = inlines,
                        Depth = depth,
                        SourceLine = leaf.Line + 1,
                    }, leaf);
                    break;
                }

                case MdLeafBlock leaf:
                {
                    var text = leaf.Lines.ToString()?.TrimEnd('\n') ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(text))
                        yield break;

                    yield return Map(new ParagraphBlock
                    {
                        Inlines = new[] { new TextNode { Text = text } },
                        Depth = depth,
                        SourceLine = leaf.Line + 1,
                    }, leaf);
                    break;
                }
            }
        }

        /// <summary>
        /// 转换列表块：识别任务勾选、生成项目符号/序号标记，逐项递归转换。
        /// </summary>
        /// <param name="list">Markdig 列表块。</param>
        /// <param name="depth">嵌套深度。</param>
        /// <returns>领域模型列表块。</returns>
        private MdBlock ConvertList(MdListBlock list, int depth)
        {
            var items = new List<ListItemNode>(list.Count);

            // 注意：Markdig 的 OrderedStart 是字符串（保留原始写法，如 "3"）
            int counter = 1;
            if (list.IsOrdered && !string.IsNullOrWhiteSpace(list.OrderedStart) &&
                int.TryParse(list.OrderedStart, out var parsed))
                counter = parsed;

            int start = counter;
            foreach (var child in list)
            {
                if (child is not MdListItemBlock li)
                    continue;

                var children = new List<MdBlock>();
                foreach (var sub in li)
                    children.AddRange(Convert(sub, depth + 1));

                DetectTask(li, out bool isTask, out bool isChecked);

                string marker;
                if (isTask)
                    marker = isChecked ? "☑" : "☐";
                else if (list.IsOrdered)
                    marker = counter + ".";
                else
                    marker = depth % 2 == 0 ? "•" : "◦";

                if (list.IsOrdered)
                    counter++;

                MapRange(li, out int itemLine, out int itemEndLine);
                items.Add(new ListItemNode
                {
                    Marker = marker,
                    IsTask = isTask,
                    IsChecked = isChecked,
                    Children = children,
                    SourceLine = itemLine,
                    SourceEndLine = itemEndLine,
                });
            }

            return new ListBlock
            {
                IsOrdered = list.IsOrdered,
                Start = start,
                Items = items,
                Depth = depth,
                SourceLine = list.Line + 1,
            };
        }

        /// <summary>
        /// 转换表格块：列对齐、单元格行内元素、行号区间；无表头时把首行提升为表头。
        /// </summary>
        /// <param name="table">Markdig 表格块。</param>
        /// <param name="depth">嵌套深度。</param>
        /// <returns>领域模型表格块。</returns>
        private TableBlock ConvertTable(MdTable table, int depth)
        {
            var columns = new List<TableColumn>();
            if (table.ColumnDefinitions is not null)
            {
                foreach (var def in table.ColumnDefinitions)
                {
                    columns.Add(new TableColumn
                    {
                        Alignment = def.Alignment switch
                        {
                            MdTableColumnAlign.Center => CellAlignment.Center,
                            MdTableColumnAlign.Right => CellAlignment.Right,
                            _ => CellAlignment.Left,
                        },
                    });
                }
            }

            // Markdig 0.41 会把行尾的管道符额外计为一个列定义。实际行节点才是列数依据。
            int actual = table.OfType<MdTableRow>().Select(r => r.Count).DefaultIfEmpty().Max();
            if (actual > 0 && columns.Count > actual) columns.RemoveRange(actual, columns.Count - actual);
            var rows = new List<TableRow>();

            foreach (var child in table)
            {
                if (child is not MdTableRow row)
                    continue;

                MapRange(row, out int rowLine, out int rowEndLine);
                // 只包含连续竖线的整行在解析树中没有行号，先验证实际行再赋予可编辑位置。
                if (row.Span.Length == 0 && rows.Count > 0)
                    rowLine = rowEndLine = rows[^1].SourceLine + (rows[^1].IsHeader ? 2 : 1);
                var (lineStart, lineEnd) = SourceMap.LineRange(_source, rowLine, rowEndLine, _lineStarts);
                int cursor = lineStart;
                while (cursor < lineEnd && _source[cursor] is ' ' or '>' or '\t') cursor++;
                if (cursor < lineEnd && _source[cursor] == '|') cursor++;

                var cells = new List<IReadOnlyList<InlineNode>>();
                var fragments = new List<MarkdownFragment?>();
                foreach (var cellObj in row)
                {
                    if (cellObj is not MdTableCell cell)
                        continue;

                    // TableCell 是容器块，内容通常在它内部的第一个段落里
                    var container = FirstInlineContainer(cell);
                    cells.Add(ConvertInlines(container));
                    // 按解析器的真实区间定位，行内代码里的管道符不分列。虚拟补齐的空格没有可写区间。
                    if (cell.Span.Start >= lineStart && cell.Span.End < lineEnd && cell.Span.Length > 0 && cell.Line == row.Line)
                    {
                        fragments.Add(Fragment(cell.Span.Start, cell.Span.End + 1, container, trim: true));
                        cursor = cell.Span.End + 2;
                    }
                    else if (cursor < lineEnd && _source[cursor] == '|' && cursor > lineStart && _source[cursor - 1] == '|')
                    {
                        fragments.Add(Fragment(cursor, cursor, null));
                        cursor++;
                    }
                    else fragments.Add(null);
                }

                int colCount = Math.Max(columns.Count, cells.Count);
                while (columns.Count < colCount)
                    columns.Add(new TableColumn());
                while (cells.Count < colCount)
                    cells.Add(Array.Empty<InlineNode>());

                rows.Add(new TableRow
                {
                    IsHeader = row.IsHeader,
                    Cells = cells,
                    Fragments = fragments,
                    SourceLine = rowLine,
                    SourceEndLine = rowEndLine,
                });
            }

            // 若全表无表头（网格表常见），把第一行标记为表头
            if (rows.Count > 0 && !rows.Any(r => r.IsHeader))
            {
                rows[0] = new TableRow
                {
                    IsHeader = true,
                    Cells = rows[0].Cells,
                    Fragments = rows[0].Fragments,
                    SourceLine = rows[0].SourceLine,
                    SourceEndLine = rows[0].SourceEndLine,
                };
            }

            return new TableBlock
            {
                Columns = columns,
                Rows = rows,
                Depth = depth,
                SourceLine = table.Line + 1,
            };
        }

        /// <summary>
        /// 取表格单元格内第一个行内容器（内容通常在内部第一个段落里）。
        /// </summary>
        /// <param name="cell">Markdig 表格单元格。</param>
        /// <returns>行内容器；单元格为空时返回 null。</returns>
        private static ContainerInline? FirstInlineContainer(MdTableCell cell)
        {
            foreach (var block in cell)
            {
                if (block is MdParagraphBlock p)
                    return p.Inline;
                if (block is MdLeafBlock leaf && leaf.Inline is not null)
                    return leaf.Inline;
            }
            return null;
        }

        /// <summary>
        /// 判断段落是否「只有一张图片」（忽略换行），是则提取地址与 Alt。
        /// </summary>
        /// <param name="para">Markdig 段落块。</param>
        /// <param name="url">输出：图片地址。</param>
        /// <param name="alt">输出：替代文本。</param>
        /// <returns>true 表示已提取为独立图片块。</returns>
        private static bool TryExtractSingleImage(MdParagraphBlock para, out string url, out string alt)
        {
            url = string.Empty;
            alt = string.Empty;

            if (para.Inline is null)
                return false;

            LinkInline? onlyImage = null;
            foreach (var inline in para.Inline)
            {
                if (inline is LineBreakInline)
                    continue;
                if (inline is LinkInline { IsImage: true } img && onlyImage is null)
                {
                    onlyImage = img;
                    continue;
                }
                return false;
            }

            if (onlyImage is null)
                return false;

            url = onlyImage.Url ?? string.Empty;
            alt = InlineText(onlyImage);
            return !string.IsNullOrEmpty(url);
        }

        /// <summary>生成唯一锚点（重复标题追加 -1 / -2 …）。</summary>
        private string UniqueAnchor(string text)
        {
            var slug = Slugify(text);
            if (_usedAnchors.Add(slug))
                return slug;

            for (int i = 1; i < 1000; i++)
            {
                var candidate = $"{slug}-{i}";
                if (_usedAnchors.Add(candidate))
                    return candidate;
            }
            return slug + "-x";
        }

        // ---------------- 行内 ----------------

        /// <summary>
        /// 转换一行内容器为行内元素序列。
        /// </summary>
        /// <param name="container">Markdig 行内容器；null 返回空序列。</param>
        /// <returns>领域模型行内元素序列。</returns>
        public static IReadOnlyList<InlineNode> ConvertInlines(ContainerInline? container)
        {
            if (container is null)
                return Array.Empty<InlineNode>();

            // 不用 container.Count：Markdig 的 Count 来自 LINQ 扩展方法而非属性，
            // 直接当参数传给 Math.Max 会被当成「方法组」，故按经验值预分配。
            var list = new List<InlineNode>(8);
            foreach (var inline in container)
                ConvertInline(inline, list);
            return list;
        }

        /// <summary>
        /// 转换嵌套行内容器（小容量预分配版，供强调/链接子节点使用）。
        /// </summary>
        /// <param name="container">Markdig 行内容器。</param>
        /// <returns>领域模型行内元素序列。</returns>
        private static IReadOnlyList<InlineNode> ConvertInlinesFrom(ContainerInline container)
        {
            var list = new List<InlineNode>(4);
            foreach (var inline in container)
                ConvertInline(inline, list);
            return list;
        }

        /// <summary>
        /// 转换单个行内节点（文本/行内代码/强调/链接/图片/换行/HTML/实体/数学公式）。
        /// </summary>
        /// <param name="inline">Markdig 行内节点。</param>
        /// <param name="output">输出列表（追加写入）。</param>
        private static void ConvertInline(Inline inline, List<InlineNode> output)
        {
            switch (inline)
            {
                case LiteralInline lit:
                {
                    var text = lit.Content.ToString();
                    if (text.Length > 0)
                        output.Add(new TextNode { Text = text });
                    break;
                }

                case CodeInline code:
                    output.Add(new CodeNode { Text = code.Content ?? string.Empty });
                    break;

                case EmphasisInline emphasis:
                {
                    var children = ConvertInlinesFrom(emphasis);
                    if (children.Count == 0)
                        children = new InlineNode[] { new TextNode { Text = string.Empty } };

                    bool bold = false, italic = false, strike = false;
                    bool sub = false, sup = false, mark = false, inserted = false;

                    switch (emphasis.DelimiterChar)
                    {
                        case '*':
                        case '_':
                            if (emphasis.DelimiterCount >= 2) bold = true;
                            else italic = true;
                            break;
                        case '~':
                            if (emphasis.DelimiterCount >= 2) strike = true;
                            else sub = true;
                            break;
                        case '=':
                            mark = true;
                            break;
                        case '+':
                            inserted = true;
                            break;
                        case '^':
                            sup = true;
                            break;
                        default:
                            bold = emphasis.DelimiterCount >= 2;
                            italic = !bold;
                            break;
                    }

                    output.Add(new EmphasisNode
                    {
                        Bold = bold,
                        Italic = italic,
                        Strike = strike,
                        IsSub = sub,
                        IsSup = sup,
                        IsMark = mark,
                        IsInserted = inserted,
                        Children = children,
                    });
                    break;
                }

                case LinkInline link when link.IsImage:
                    output.Add(new ImageNode
                    {
                        Url = link.Url ?? string.Empty,
                        Alt = InlineText(link),
                        Title = link.Title,
                    });
                    break;

                case LinkInline link:
                    output.Add(new LinkNode
                    {
                        Url = link.Url ?? string.Empty,
                        Title = link.Title,
                        IsAutoLink = link.IsAutoLink,
                        Children = ConvertInlinesFrom(link),
                    });
                    break;

                case AutolinkInline autolink:
                {
                    var url = autolink.Url ?? string.Empty;
                    output.Add(new LinkNode
                    {
                        Url = url,
                        IsAutoLink = true,
                        Children = new InlineNode[] { new TextNode { Text = url } },
                    });
                    break;
                }

                case LineBreakInline:
                    output.Add(new LineBreakNode());
                    break;

                case HtmlInline html:
                {
                    var tag = html.Tag ?? string.Empty;
                    if (tag.Equals("<br>", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("<br/>", StringComparison.OrdinalIgnoreCase) ||
                        tag.Equals("<br />", StringComparison.OrdinalIgnoreCase))
                        output.Add(new LineBreakNode());
                    else
                        output.Add(new RawHtmlInlineNode { Html = tag });
                    break;
                }

                case HtmlEntityInline entity:
                    output.Add(new TextNode { Text = entity.Transcoded.ToString() });
                    break;

                case MathInline math:
                    output.Add(new CodeNode { Text = math.Content.ToString() });
                    break;

                case AbbreviationInline abbreviation:
                    output.Add(new TextNode { Text = abbreviation.Abbreviation.Label ?? string.Empty });
                    break;

                case FootnoteLink { IsBackLink: false } note:
                    output.Add(new LinkNode
                    {
                        Url = "#" + note.Footnote.Label,
                        Children = [new TextNode { Text = $"[{note.Footnote.Order}]" }]
                    });
                    break;

                case ContainerInline nested:
                {
                    var children = ConvertInlinesFrom(nested);
                    if (children.Count == 1)
                        output.Add(children[0]);
                    else if (children.Count > 1)
                        output.Add(new EmphasisNode { Children = children });
                    break;
                }
            }
        }

        /// <summary>
        /// 提取行内容器的纯文本（用于图片 Alt / 标题纯文本）。
        /// </summary>
        /// <param name="container">Markdig 行内容器。</param>
        /// <returns>纯文本。</returns>
        private static string InlineText(ContainerInline container)
        {
            var sb = new StringBuilder();
            AppendPlain(container, sb);
            return sb.ToString();
        }

        /// <summary>
        /// 递归追加字面/行内代码文本到缓冲（容器继续下钻）。
        /// </summary>
        /// <param name="container">Markdig 行内容器。</param>
        /// <param name="sb">文本收集缓冲。</param>
        private static void AppendPlain(ContainerInline container, StringBuilder sb)
        {
            foreach (var child in container)
            {
                switch (child)
                {
                    case LiteralInline lit: sb.Append(lit.Content.ToString()); break;
                    case CodeInline code: sb.Append(code.Content); break;
                    case ContainerInline c: AppendPlain(c, sb); break;
                }
            }
        }

        /// <summary>
        /// 任务列表标记：Markdig 把它作为列表项首段落的第一个行内元素。
        /// </summary>
        /// <param name="item">Markdig 列表项。</param>
        /// <param name="isTask">输出：是否任务项。</param>
        /// <param name="isChecked">输出：是否已勾选。</param>
        private static void DetectTask(MdListItemBlock item, out bool isTask, out bool isChecked)
        {
            isTask = false;
            isChecked = false;

            if (item.Count == 0)
                return;
            if (item[0] is not MdParagraphBlock para || para.Inline is null)
                return;

            if (para.Inline.FirstChild is TaskList task)
            {
                isTask = true;
                isChecked = task.Checked;
            }
        }
    }

    /// <summary>
    /// 从围栏信息串提取语言标识（取首个空白/冒号/花括号之前的词）。
    /// </summary>
    /// <param name="info">围栏信息串（可为空）。</param>
    /// <returns>语言标识；无则返回空串。</returns>
    internal static string ExtractLanguage(string? info)
    {
        if (string.IsNullOrWhiteSpace(info))
            return string.Empty;

        var span = info.Trim();
        int end = span.IndexOfAny(new[] { ' ', '\t', '{', ':' });
        if (end > 0)
            span = span[..end];
        return span;
    }

    /// <summary>
    /// 把行内元素序列收集为纯文本并去首尾空白（标题文本用）。
    /// </summary>
    /// <param name="nodes">行内元素序列。</param>
    /// <returns>纯文本。</returns>
    internal static string PlainText(IReadOnlyList<InlineNode> nodes)
    {
        var sb = new StringBuilder();
        CollectText(nodes, sb);
        return sb.ToString().Trim();
    }

    /// <summary>Slug 中不允许的字符（保留中英文数字与连字符）。</summary>
    private static readonly Regex NonSlug = new(@"[^\w\u4e00-\u9fff\-]+", RegexOptions.Compiled);

    /// <summary>
    /// 把标题文本转成锚点 slug（小写、非法字符折为连字符，空则回退 "section"）。
    /// </summary>
    /// <param name="text">标题文本。</param>
    /// <returns>锚点 slug。</returns>
    internal static string Slugify(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "section";

        var slug = NonSlug.Replace(text.Trim().ToLowerInvariant(), "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? "section" : slug;
    }
}
