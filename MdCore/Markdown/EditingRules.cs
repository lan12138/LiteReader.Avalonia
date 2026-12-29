// MD · 块内输入规则，坐标与 WinUI 文本范围一致（换行按一个字符计）。
using System.Text.RegularExpressions;

namespace MD.Markdown;

/// <summary>一次 Enter 操作需要替换的范围及 Markdown 文本。</summary>
internal readonly record struct LineEdit(int Start, int End, string Text);

/// <summary>纯文本输入规则，不依赖控件、焦点或剪贴板。</summary>
internal static class EditingRules
{
    private static readonly Regex Prefix = new(
        @"^(?<indent>[ \t]*(?:>[ \t]*)*)(?:(?:(?<bullet>[-+*])|(?<number>[0-9]{1,9})(?<dot>[.)]))[ \t]+(?<task>\[[ xX]\](?:[ \t]+|$))?)?",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>续写列表、任务和引用；空项结束列表。代码块和 Shift+Enter 沿用原生输入。</summary>
    internal static LineEdit? Enter(string text, int caret, bool verbatim)
    {
        if (verbatim || caret <= 0 || caret > text.Length)
            return null;
        int start = text.LastIndexOf('\n', caret - 1) + 1;
        int end = text.IndexOf('\n', caret);
        if (end < 0) end = text.Length;
        string line = text[start..end];
        if (line.Length > 8192 || line.TrimStart().StartsWith("~~~") || line.TrimStart().StartsWith("```"))
            return null;
        var m = Prefix.Match(line);
        string prefix = m.Groups["indent"].Value;
        bool list = m.Groups["bullet"].Success || m.Groups["number"].Success;
        if (!list && !prefix.Contains('>'))
            return string.IsNullOrWhiteSpace(line) ? null : new(caret, caret, "\n\n");
        if (caret < start + m.Length)
            return null;
        if (line.AsSpan(m.Length).Trim().IsEmpty)
            return new(start, end, prefix.Contains('>') ? (list ? prefix : prefix[..prefix.LastIndexOf('>')]) : "");
        if (!list) return new(caret, caret, "\n" + prefix);
        string marker = m.Groups["bullet"].Value;
        if (int.TryParse(m.Groups["number"].Value, out int n))
            marker = (n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + m.Groups["dot"].Value;
        return new(caret, caret, "\n" + m.Groups["indent"].Value + marker + (m.Groups["task"].Success ? " [ ] " : " "));
    }

    /// <summary>在独立的起始围栏后按 Enter，新建一个带匹配闭栏的空代码块。</summary>
    internal static string? ClosingFence(string text, int caret)
    {
        if (caret != text.Length) return null;
        int first = text.LastIndexOf('\n') + 1;
        var line = text.AsSpan(first);
        int n = 0;
        while (n < line.Length && line[n] == ' ') n++;
        if (n > 3 || n == line.Length || line[n] is not ('\x60' or '~')) return null;
        int end = n;
        while (end < line.Length && line[end] == line[n]) end++;
        if (end - n < 3 || line[end..].Contains('\x60')) return null;
        return line[..end].ToString();
    }

    /// <summary>代码区内 Enter 延续缩进，Tab 和 Shift+Tab 仅操作代码，不写 Markdown。</summary>
    internal static LineEdit CodeIndent(string text, int start, int end, bool enter, bool unindent = false)
    {
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);
        int first = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        if (enter)
        {
            int i = first;
            while (i < start && text[i] is ' ' or '\t') i++;
            string indent = text[first..i];
            if (text.AsSpan(first, start - first).TrimEnd() is [.., '{' or '[' or '(' or ':'])
                indent += indent.Contains('\t') ? "\t" : "    ";
            return new(start, end, "\n" + indent);
        }
        if (start == end && !unindent)
            return new(start, end, new string(' ', 4 - (start - first) % 4));
        int last = end > start && text[end - 1] == '\n' ? end - 1 : text.IndexOf('\n', end);
        if (last < 0) last = text.Length;
        static string Outdent(string line)
        {
            if (line.StartsWith('\t')) return line[1..];
            int n = 0;
            while (n < Math.Min(line.Length, 4) && line[n] == ' ') n++;
            return line[n..];
        }
        var lines = text[first..last].Split('\n');
        return new(first, last, string.Join('\n', lines.Select(s => unindent ? Outdent(s) : "    " + s)));
    }

    /// <summary>把当前行的前缀转换为标题级别，未匹配时为正文。</summary>
    internal static int Heading(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == '#') i++;
        return i is >= 1 and <= 6 && i < line.Length && line[i] == ' ' ? i : 0;
    }

    /// <summary>只取发生变动的整行，保持未变的前后段原生格式。</summary>
    internal static (int Start, int End) ChangedLines(string previous, string current)
    {
        int i = 0;
        while (i < current.Length && i < previous.Length && previous[i] == current[i]) i++;
        int start = i == 0 ? 0 : current.LastIndexOf('\n', i - 1) + 1;
        int tail = 0;
        while (tail < current.Length - i && tail < previous.Length - i
            && current[^(tail + 1)] == previous[^(tail + 1)]) tail++;
        int end = current.IndexOf('\n', current.Length - tail);
        return (start, end < 0 ? current.Length : end);
    }
}
