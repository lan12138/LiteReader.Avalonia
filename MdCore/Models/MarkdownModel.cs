// -----------------------------------------------------------------------------
//  MD MD - 跨平台 Markdown 阅读器
//  文件：Models/MarkdownModel.cs
//  说明：与渲染层解耦的 Markdown 文档领域模型（Block / Inline 两层）。
//        解析阶段只产出本模型，渲染阶段再映射为原生控件，便于：
//          1) 万行文档的虚拟化渲染（只渲染可视区域的 Block）
//          2) 主题热切换（只重建控件，不重新解析）
//  作者：MD
//  创建：2026-09-21
//  修改：2026-09-21  初版
// -----------------------------------------------------------------------------

namespace MD.Models;

/// <summary>块级元素基类。</summary>
public abstract class MdBlock
{
    // LF 规一化源码中的可编辑区间。投影不保留 Markdig 树。
    internal MD.Markdown.MarkdownFragment? Fragment { get; set; }
    internal string? FootnoteLabel { get; set; }
    internal int FootnoteNumber { get; set; }

    /// <summary>在文档扁平化序列中的索引（用于虚拟化、目录跳转、进度计算）。</summary>
    public int Index { get; set; }

    /// <summary>源代码中的起始行（从 1 开始），YAML Front Matter 之后的正文行号。</summary>
    public int SourceLine { get; set; }

    /// <summary>源代码中的结束行（从 1 开始，含），0 表示未知。与 <see cref="SourceLine"/>构成行号切片区间，供块级点选编辑定位/替换源码。</summary>
    public int SourceEndLine { get; set; }

    /// <summary>嵌套深度（列表 / 引用内部），用于渲染缩进。</summary>
    public int Depth { get; set; }
}

/// <summary>标题块。</summary>
public sealed class HeadingBlock : MdBlock
{
    /// <summary>标题级别（1–6，对应 # 到 ######）。</summary>
    public int Level { get; init; } = 1;
    /// <summary>标题纯文本（已去掉行内标记），用于目录与搜索。</summary>
    public string Text { get; init; } = string.Empty;
    /// <summary>标题锚点（目录跳转用的片段标识）。</summary>
    public string Anchor { get; init; } = string.Empty;
    /// <summary>标题行内元素序列（保留加粗等行内格式，供渲染）。</summary>
    public IReadOnlyList<InlineNode> Inlines { get; init; } = Array.Empty<InlineNode>();
}

/// <summary>段落块。</summary>
public sealed class ParagraphBlock : MdBlock
{
    /// <summary>段落的行内元素序列。</summary>
    public IReadOnlyList<InlineNode> Inlines { get; init; } = Array.Empty<InlineNode>();
}

/// <summary>引用块（可嵌套任意块）。</summary>
public sealed class QuoteBlock : MdBlock
{
    /// <summary>引用内部的子块序列（可再嵌套引用/列表等）。</summary>
    public IReadOnlyList<MdBlock> Children { get; init; } = Array.Empty<MdBlock>();
}

/// <summary>列表块。</summary>
public sealed class ListBlock : MdBlock
{
    /// <summary>是否为有序列表（false 为无序列表）。</summary>
    public bool IsOrdered { get; init; }
    /// <summary>有序列表的起始序号（无序列表忽略）。</summary>
    public int Start { get; init; } = 1;
    /// <summary>列表项序列。</summary>
    public IReadOnlyList<ListItemNode> Items { get; init; } = Array.Empty<ListItemNode>();
}

/// <summary>列表项。</summary>
public sealed class ListItemNode
{
    /// <summary>项目符号或序号文本，例如 "•" / "3." / "☑"。</summary>
    public string Marker { get; init; } = "•";

    /// <summary>是否为任务列表项。</summary>
    public bool IsTask { get; init; }

    /// <summary>任务是否勾选。</summary>
    public bool IsChecked { get; init; }

    /// <summary>列表项源码起始行（1 起始），0 未知。用于阶段 4 的勾选等结构直改定位。</summary>
    public int SourceLine { get; set; }

    /// <summary>列表项源码结束行（1 起始，含），0 未知。</summary>
    public int SourceEndLine { get; set; }

    /// <summary>列表项内部的子块序列（支持段落、嵌套列表等）。</summary>
    public IReadOnlyList<MdBlock> Children { get; init; } = Array.Empty<MdBlock>();
}

/// <summary>代码块。</summary>
public sealed class CodeBlock : MdBlock
{
    internal bool IsFenced { get; init; }
    internal bool IsClosed { get; init; }

    /// <summary>围栏信息串中的语言标识（如 "csharp"），用于语法高亮。</summary>
    public string Language { get; init; } = string.Empty;
    /// <summary>代码正文（不含围栏行）。</summary>
    public string Code { get; init; } = string.Empty;
    /// <summary>围栏上的完整信息串（可含语言以外的附加参数），null 表示无。</summary>
    public string? Info { get; init; }
}

/// <summary>分割线。</summary>
public sealed class ThematicBreakBlock : MdBlock
{
}

/// <summary>表格。</summary>
public sealed class TableBlock : MdBlock
{
    /// <summary>列定义（含对齐方式），顺序与单元格列序一致。</summary>
    public IReadOnlyList<TableColumn> Columns { get; init; } = Array.Empty<TableColumn>();
    /// <summary>表格行序列（含表头行）。</summary>
    public IReadOnlyList<TableRow> Rows { get; init; } = Array.Empty<TableRow>();
}

/// <summary>表格列定义。</summary>
public sealed class TableColumn
{
    /// <summary>列对齐方式（由分隔行的冒号位置决定）。</summary>
    public CellAlignment Alignment { get; init; } = CellAlignment.Left;
}

/// <summary>表格行。</summary>
public sealed class TableRow
{
    internal IReadOnlyList<MD.Markdown.MarkdownFragment?> Fragments { get; init; } = [];

    /// <summary>是否为表头行。</summary>
    public bool IsHeader { get; init; }
    /// <summary>行内单元格序列，每个单元格是一段行内元素。</summary>
    public IReadOnlyList<IReadOnlyList<InlineNode>> Cells { get; init; } =
        Array.Empty<IReadOnlyList<InlineNode>>();

    /// <summary>行源码起始行（1 起始），0 未知。用于阶段 4 表格单元格直改定位。</summary>
    public int SourceLine { get; set; }

    /// <summary>行源码结束行（1 起始，含），0 未知。</summary>
    public int SourceEndLine { get; set; }
}

/// <summary>HTML 原块（不做 HTML 渲染，按等宽文本降级展示）。</summary>
public sealed class HtmlBlock : MdBlock
{
    /// <summary>HTML 原文。</summary>
    public string Html { get; init; } = string.Empty;
}

/// <summary>图片块（单独成段的图片）。</summary>
public sealed class ImageBlock : MdBlock
{
    /// <summary>图片地址（可能是相对路径）。</summary>
    public string Url { get; init; } = string.Empty;
    /// <summary>替代文本（图片加载失败时显示，也用于无障碍）。</summary>
    public string Alt { get; init; } = string.Empty;
}

/// <summary>
/// 文本对齐方式（表格用）。
/// 故意不叫 TextAlignment：那会与 Microsoft.Maui.TextAlignment 在使用方造成二义性。
/// </summary>
public enum CellAlignment
{
    /// <summary>左对齐。</summary>
    Left,
    /// <summary>居中对齐。</summary>
    Center,
    /// <summary>右对齐。</summary>
    Right,
}

// ---------------------------------------------------------------------------
// 行内元素
// ---------------------------------------------------------------------------

/// <summary>行内元素基类。</summary>
public abstract class InlineNode
{
}

/// <summary>纯文本行内节点。</summary>
public sealed class TextNode : InlineNode
{
    /// <summary>文本内容。</summary>
    public string Text { get; init; } = string.Empty;
}

/// <summary>强调类行内节点（加粗/斜体/删除线/上下标/标记/插入等样式组合）。</summary>
public sealed class EmphasisNode : InlineNode
{
    /// <summary>是否加粗。</summary>
    public bool Bold { get; init; }
    /// <summary>是否斜体。</summary>
    public bool Italic { get; init; }
    /// <summary>是否删除线。</summary>
    public bool Strike { get; init; }
    /// <summary>是否下标。</summary>
    public bool IsSub { get; init; }
    /// <summary>是否上标。</summary>
    public bool IsSup { get; init; }
    /// <summary>是否高亮标记（==mark==）。</summary>
    public bool IsMark { get; init; }
    /// <summary>是否插入线（++insert++）。</summary>
    public bool IsInserted { get; init; }
    /// <summary>被强调的子行内元素序列。</summary>
    public IReadOnlyList<InlineNode> Children { get; init; } = Array.Empty<InlineNode>();
}

/// <summary>行内代码节点。</summary>
public sealed class CodeNode : InlineNode
{
    /// <summary>代码文本（不含反引号）。</summary>
    public string Text { get; init; } = string.Empty;
}

/// <summary>链接节点。</summary>
public sealed class LinkNode : InlineNode
{
    /// <summary>链接地址。</summary>
    public string Url { get; init; } = string.Empty;
    /// <summary>链接标题（引号内提示文本），null 表示无。</summary>
    public string? Title { get; init; }
    /// <summary>是否为自动链接（&lt;http://...&gt; 形式）。</summary>
    public bool IsAutoLink { get; init; }
    /// <summary>链接文本的子行内元素序列。</summary>
    public IReadOnlyList<InlineNode> Children { get; init; } = Array.Empty<InlineNode>();
}

/// <summary>行内图片节点。</summary>
public sealed class ImageNode : InlineNode
{
    /// <summary>图片地址（可能是相对路径）。</summary>
    public string Url { get; init; } = string.Empty;
    /// <summary>替代文本。</summary>
    public string Alt { get; init; } = string.Empty;
    /// <summary>图片标题（悬停提示），null 表示无。</summary>
    public string? Title { get; init; }
}

/// <summary>硬换行节点（行尾两个空格或反斜杠产生的换行）。</summary>
public sealed class LineBreakNode : InlineNode
{
}

/// <summary>行内 HTML 原文节点（不渲染，按纯文本降级展示）。</summary>
public sealed class RawHtmlInlineNode : InlineNode
{
    /// <summary>HTML 原文。</summary>
    public string Html { get; init; } = string.Empty;
}

// ---------------------------------------------------------------------------
// 文档 / 大纲
// ---------------------------------------------------------------------------

/// <summary>解析完成的 Markdown 文档（模型层输出，供渲染与大纲使用）。</summary>
public sealed class MdDocument
{
    /// <summary>文档源文件完整路径。</summary>
    public string FilePath { get; init; } = string.Empty;
    /// <summary>显示名称（通常为文件名，用于标签页标题）。</summary>
    public string DisplayName { get; init; } = string.Empty;
    /// <summary>文档顶层块序列。</summary>
    public IReadOnlyList<MdBlock> Blocks { get; init; } = Array.Empty<MdBlock>();
    /// <summary>标题大纲（供目录面板跳转）。</summary>
    public IReadOnlyList<OutlineNode> Outline { get; init; } = Array.Empty<OutlineNode>();
    /// <summary>YAML Front Matter 原文（不含 --- 分隔行），null 表示没有。</summary>
    public string? FrontMatter { get; init; }
    /// <summary>源码总行数。</summary>
    public int SourceLineCount { get; init; }
    /// <summary>字数统计。</summary>
    public int WordCount { get; init; }
    /// <summary>字符数统计。</summary>
    public int CharCount { get; init; }
    /// <summary>解析耗时（性能诊断用）。</summary>
    public TimeSpan ParseTime { get; init; }

    /// <summary>源码路径 → 块索引（用于按标题锚点跳转）。</summary>
    public IReadOnlyDictionary<string, int> AnchorIndex { get; init; } =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>大纲节点（目录面板的一行）。</summary>
public sealed class OutlineNode
{
    /// <summary>标题级别（1–6）。</summary>
    public int Level { get; init; }
    /// <summary>标题纯文本。</summary>
    public string Text { get; init; } = string.Empty;
    /// <summary>标题锚点。</summary>
    public string Anchor { get; init; } = string.Empty;

    /// <summary>对应的块索引（CollectionView 的 item index）。</summary>
    public int BlockIndex { get; set; }

    /// <summary>源码行号。</summary>
    public int SourceLine { get; init; }

    /// <summary>在目录中的缩进层级（已压缩跳级）。</summary>
    public int Indent { get; init; }

    public string DisplayText => new string(' ', Indent * 3) + Text;

    public override string ToString() => $"{new string('#', Math.Clamp(Level, 1, 6))} {Text}";
}
