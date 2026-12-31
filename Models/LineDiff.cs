namespace LiteReader.Models;

/// <summary>行号从 0 开始，-1 表示本侧留空以对齐另一侧。只处理快照，不触碰编辑器状态。</summary>
internal readonly record struct DiffRow(int Left, int Right, bool Changed);

internal sealed class LineDiff
{
    internal string[] Left { get; }
    internal string[] Right { get; }
    internal List<DiffRow> Rows { get; } = [];
    internal List<int> Changes { get; } = [];
    internal int Added { get; private set; }
    internal int Removed { get; private set; }
    internal int MaxColumns { get; private set; }

    private readonly CancellationToken _cancel;
    private int _left, _right;
    private long _remainingCells = 12_000_000;

    internal LineDiff(string left, string right, CancellationToken cancel = default)
    {
        _cancel = cancel;
        Left = Split(left);
        Right = Split(right);
        Match(0, Left.Length, 0, Right.Length, 0);
        Flush(Left.Length, Right.Length);
    }

    private string[] Split(string text)
    {
        if (text.Length == 0) return [];
        _cancel.ThrowIfCancellationRequested();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (string line in lines)
        {
            _cancel.ThrowIfCancellationRequested();
            int count = 0;
            foreach (char c in line) count += c == '\t' ? 4 : c >= 0x2e80 ? 2 : 1;
            MaxColumns = Math.Max(MaxColumns, count);
        }
        return lines;
    }

    private void Flush(int x, int y)
    {
        if (_left == x && _right == y) return;
        Changes.Add(Rows.Count);
        Removed += x - _left;
        Added += y - _right;
        while (_left < x || _right < y)
            Rows.Add(new(_left < x ? _left++ : -1, _right < y ? _right++ : -1, true));
    }

    private void Same(int x, int y)
    {
        if ((x & 1023) == 0) _cancel.ThrowIfCancellationRequested();
        Flush(x, y);
        Rows.Add(new(x, y, false));
        _left = x + 1;
        _right = y + 1;
    }

    private void Match(int x, int endX, int y, int endY, int depth)
    {
        _cancel.ThrowIfCancellationRequested();
        while (x < endX && y < endY && Left[x] == Right[y]) Same(x++, y++);
        int suffix = 0;
        while (x < endX && y < endY && Left[endX - 1] == Right[endY - 1])
        {
            suffix++;
            endX--;
            endY--;
        }
        if (x < endX && y < endY)
        {
            long cells = (long)(endX - x + 1) * (endY - y + 1);
            if (cells <= 1_500_000 && cells <= _remainingCells)
            {
                _remainingCells -= cells;
                MatchSmall(x, endX, y, endY);
            }
            else if (depth < 10)
            {
                // 大文件只在单调递增的公共行之间继续比较，禁止分配整份文件的平方矩阵。
                var anchors = Anchors(x, endX, y, endY);
                foreach (var (a, b) in anchors)
                {
                    Match(x, a, y, b, depth + 1);
                    Same(a, b);
                    x = a + 1;
                    y = b + 1;
                }
                if (anchors.Count > 0) Match(x, endX, y, endY, depth + 1);
            }
        }
        for (int i = 0; i < suffix; i++) Same(endX + i, endY + i);
    }

    private void MatchSmall(int x, int endX, int y, int endY)
    {
        int n = endX - x, m = endY - y, stride = m + 1;
        var lengths = new int[(n + 1) * stride];
        for (int a = n - 1; a >= 0; a--)
        {
            _cancel.ThrowIfCancellationRequested();
            for (int b = m - 1; b >= 0; b--)
            {
                int p = a * stride + b;
                lengths[p] = Left[x + a] == Right[y + b] ? 1 + lengths[p + stride + 1]
                    : Math.Max(lengths[p + stride], lengths[p + 1]);
            }
        }
        for (int a = 0, b = 0; a < n && b < m;)
        {
            int p = a * stride + b;
            if (Left[x + a] == Right[y + b]) Same(x + a++, y + b++);
            else if (lengths[p + stride] >= lengths[p + 1]) a++;
            else b++;
        }
    }

    private List<(int X, int Y)> Anchors(int x, int endX, int y, int endY)
    {
        // 优先用两边都只出现一次的行。重复代码块没有唯一行时按出现顺序取候选。
        var positions = new Dictionary<string, (int First, int Last)>(StringComparer.Ordinal);
        var next = new int[endY - y];
        Array.Fill(next, -1);
        for (int i = y; i < endY; i++)
        {
            if ((i & 1023) == 0) _cancel.ThrowIfCancellationRequested();
            if (!positions.TryGetValue(Right[i], out var item)) positions.Add(Right[i], (i, i));
            else
            {
                next[item.Last - y] = i;
                positions[Right[i]] = (item.First, i);
            }
        }
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = x; i < endX; i++)
        {
            if ((i & 1023) == 0) _cancel.ThrowIfCancellationRequested();
            counts[Left[i]] = counts.GetValueOrDefault(Left[i]) + 1;
        }
        bool unique = counts.Any(p => p.Value == 1 && positions.TryGetValue(p.Key, out var t) && t.First == t.Last);
        var tails = new List<int>();
        var links = new List<(int X, int Y, int Previous)>();
        for (int i = x; i < endX; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            string key = Left[i];
            if (!positions.TryGetValue(key, out var t) || t.First < 0) continue;
            if (unique && (counts[key] != 1 || t.First != t.Last)) continue;
            positions[key] = (next[t.First - y], t.Last);
            int lo = 0, hi = tails.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (links[tails[mid]].Y < t.First) lo = mid + 1;
                else hi = mid;
            }
            links.Add((i, t.First, lo == 0 ? -1 : tails[lo - 1]));
            if (lo == tails.Count) tails.Add(links.Count - 1);
            else tails[lo] = links.Count - 1;
        }
        var result = new List<(int, int)>(tails.Count);
        for (int i = tails.Count == 0 ? -1 : tails[^1]; i >= 0; i = links[i].Previous)
            result.Add((links[i].X, links[i].Y));
        result.Reverse();
        return result;
    }

    // 只强调两行中间发生变化的部分。前后缀在 Unicode 文本元素边界截断。
    internal static (int Start, int Suffix) CommonEdges(string a, string b)
    {
        var first = System.Globalization.StringInfo.ParseCombiningCharacters(a);
        var second = System.Globalization.StringInfo.ParseCombiningCharacters(b);
        int min = Math.Min(first.Length, second.Length);
        int prefix = 0, start = 0, suffix = 0;
        while (prefix < min)
        {
            int end = prefix + 1 == first.Length ? a.Length : first[prefix + 1];
            int other = prefix + 1 == second.Length ? b.Length : second[prefix + 1];
            if (end != other || !a.AsSpan(start, end - start).SequenceEqual(b.AsSpan(start, end - start))) break;
            start = end;
            prefix++;
        }
        for (int i = 1; i <= min - prefix; i++)
        {
            int length = a.Length - first[^i];
            if (length != b.Length - second[^i] ||
                !a.AsSpan(first[^i], length - suffix).SequenceEqual(b.AsSpan(second[^i], length - suffix))) break;
            suffix = length;
        }
        return (start, suffix);
    }
}
