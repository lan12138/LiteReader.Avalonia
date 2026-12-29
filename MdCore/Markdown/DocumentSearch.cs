using MD.Models;

namespace MD.Markdown;

internal readonly record struct SearchHit(int Block, int Ordinal, int Offset);

/// <summary>按显示顺序遍历正文。源码编辑直接使用原文偏移，正文定位同一块内第几个匹配。</summary>
internal static class DocumentSearch
{
    internal static IEnumerable<int> Matches(string text, string query)
    {
        if (string.IsNullOrEmpty(query)) yield break;
        for (int i = 0; i <= text.Length - query.Length;)
        {
            int at = text.IndexOf(query, i, StringComparison.OrdinalIgnoreCase);
            if (at < 0) yield break;
            yield return at;
            i = at + query.Length;
        }
    }

    internal static List<SearchHit> Find(MdDocument document, string? source, string query)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrEmpty(query)) return hits;
        if (source != null)
        {
            foreach (int offset in Matches(source, query))
                hits.Add(new(-1, hits.Count, offset));
            return hits;
        }
        foreach (var block in document.Blocks)
        {
            int ordinal = 0;
            foreach (var part in Parts(block))
                foreach (int at in Matches(part, query))
                    hits.Add(new(block.Index, ordinal++, at));
        }
        return hits;
    }

    private static IEnumerable<string> Parts(MdBlock block)
    {
        switch (block)
        {
            case HeadingBlock h: yield return h.Text; break;
            case ParagraphBlock p: yield return MarkdownParser.PlainText(p.Inlines); break;
            case CodeBlock c: yield return c.Code; break;
            case HtmlBlock html: yield return html.Html; break;
            case TableBlock table:
                foreach (var row in table.Rows)
                    foreach (var cell in row.Cells)
                        yield return MarkdownParser.PlainText(cell);
                break;
            case QuoteBlock or ListBlock:
                var children = block is QuoteBlock quote ? quote.Children :
                    ((ListBlock)block).Items.SelectMany(i => i.Children);
                foreach (var child in children)
                    foreach (var text in Parts(child)) yield return text;
                break;
        }
    }
}
