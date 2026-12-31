// LiteReader · 文本查找。导航和计数统一采用从文首开始的非重叠匹配。
using System.Buffers;
using System.Text;

namespace LiteReader.Models;

public static class TextSearch
{
    public static int FindForward(string text, string query, int from, bool matchCase)
        => new MatchIndex(text, query, matchCase).Find(from, true).Offset;

    public static int FindBackward(string text, string query, int caret, bool matchCase)
        => new MatchIndex(text, query, matchCase).Find(caret, false).Offset;

    public static int CountAll(string text, string query, bool matchCase)
        => new MatchIndex(text, query, matchCase).Count;

    public static int OrdinalOf(string text, string query, int hit, bool matchCase)
    {
        var match = new MatchIndex(text, query, matchCase).Find(hit, true);
        return hit >= 0 && hit == match.Offset ? match.Ordinal : 0;
    }
}

/// <summary>
/// 对不可变文本快照建立稀疏索引。每个有命中的块只存首尾偏移和首项序号，
/// 即使全文每个字符都匹配也无需为每一项分配内存。导航只需二分和至多一块的扫描。
/// </summary>
internal sealed class MatchIndex
{
    private const int BlockSize = 16 * 1024;
    private readonly record struct Block(int First, int Last, int Ordinal);
    private readonly List<Block> _blocks = [];
    private readonly string _text;
    private readonly string _query;
    private readonly StringComparison _comparison;
    private readonly SearchValues<string>? _needle;
    private readonly bool _singleAsciiLetter;

    internal int Count { get; }

    internal MatchIndex(string text, string query, bool matchCase, CancellationToken token = default)
    {
        _text = text;
        _query = query;
        _comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.IsNullOrEmpty(query) || query.Length > text.Length) return;
        token.ThrowIfCancellationRequested();

        // 多字符查询复用预计算的搜索表。单个 ASCII 字母在纯 ASCII 块内一次找两种大小写。
        if (!matchCase && query.Length > 1) _needle = SearchValues.Create([query], _comparison);
        _singleAsciiLetter = !matchCase && query.Length == 1 && char.IsAsciiLetter(query[0]);
        int limit = text.Length - query.Length + 1;
        int pos = 0;
        while (pos < limit)
        {
            token.ThrowIfCancellationRequested();
            // 按命中起点分块，额外读取词长减一个字符，覆盖跨块的匹配。
            int stop = Math.Min(pos + BlockSize, limit);
            int end = stop + query.Length - 1;
            bool ascii = _singleAsciiLetter && Ascii.IsValid(text.AsSpan(pos, end - pos));
            int first = -1, last = -1, ordinal = Count + 1;
            while (pos < stop)
            {
                int offset = Next(text.AsSpan(pos, end - pos), ascii);
                if (offset < 0) { pos = stop; break; }
                last = pos + offset;
                if (first < 0) first = last;
                Count++;
                pos = last + query.Length;
            }
            if (first >= 0) _blocks.Add(new Block(first, last, ordinal));
        }
    }

    private int Next(ReadOnlySpan<char> text, bool ascii)
    {
        if (_needle is not null) return text.IndexOfAny(_needle);
        if (ascii) return text.IndexOfAny(char.ToUpperInvariant(_query[0]), char.ToLowerInvariant(_query[0]));
        return text.IndexOf(_query, _comparison);
    }

    /// <summary>光标位于当前命中的末尾。前进查找从光标开始，后退则跳过当前命中。</summary>
    internal (int Offset, int Ordinal) Find(int caret, bool forward)
    {
        if (Count == 0) return (-1, 0);
        int target = Math.Clamp(caret, 0, _text.Length) - (forward ? 0 : _query.Length + 1);
        int lo = 0, hi = _blocks.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_blocks[mid].Last < target) lo = mid + 1;
            else hi = mid;
        }
        if (lo == _blocks.Count) return forward ? (_blocks[0].First, 1) : (_blocks[^1].Last, Count);
        Block block = _blocks[lo];
        if (target <= block.First)
        {
            if (forward || target == block.First) return (block.First, block.Ordinal);
            return lo == 0 ? (_blocks[^1].Last, Count) : (_blocks[lo - 1].Last, block.Ordinal - 1);
        }

        int pos = block.First, ordinal = block.Ordinal;
        int end = block.Last + _query.Length;
        bool ascii = _singleAsciiLetter && Ascii.IsValid(_text.AsSpan(pos, end - pos));
        while (pos < target)
        {
            int start = pos + _query.Length;
            int next = start + Next(_text.AsSpan(start, end - start), ascii);
            if (!forward && next > target) break;
            pos = next;
            ordinal++;
        }
        return (pos, ordinal);
    }
}
