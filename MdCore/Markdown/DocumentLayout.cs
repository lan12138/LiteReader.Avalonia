using MD.Models;

namespace MD.Markdown;

/// <summary>小文档预取轻量排版。单个表格或嵌套列表可能包含数千个独立控件，不能只按顶层块数判断。</summary>
internal static class DocumentLayout
{
    // 普通正文和目录只预取上下各一屏。包含高表格或多行列表时需留出
    // 更大范围，避免 WinUI 在有较大高度差的缓存边界上反复装卸同一项。
    internal static int CacheLength(IReadOnlyList<MdBlock> blocks, int length, int lines)
    {
        if (CanPrefetch(blocks, length, lines)) return 48;
        foreach (var block in blocks)
            if (block is TableBlock or ListBlock or QuoteBlock or CodeBlock &&
                block.SourceEndLine - block.SourceLine >= 5) return 8;
        return 2;
    }

    internal static bool CanPrefetch(IReadOnlyList<MdBlock> blocks, int length, int lines)
    {
        if (blocks.Count > 96 || length > 32768 || lines > 400) return false;
        int left = 256;
        return Fits(blocks);

        bool Fits(IReadOnlyList<MdBlock> group)
        {
            foreach (var block in group)
            {
                if (--left < 0) return false;
                switch (block)
                {
                    case ImageBlock: return false;
                    case TableBlock table:
                        if (table.Rows.Count > left / Math.Max(1, table.Columns.Count)) return false;
                        left -= table.Rows.Count * table.Columns.Count;
                        break;
                    case QuoteBlock quote:
                        if (!Fits(quote.Children)) return false;
                        break;
                    case ListBlock list:
                        foreach (var item in list.Items)
                            if (--left < 0 || !Fits(item.Children)) return false;
                        break;
                }
            }
            return true;
        }
    }
}
