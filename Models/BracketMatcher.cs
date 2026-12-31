// LiteReader · Avalonia 跨平台版 —— 括号配对
// 作者：hujie  创建：2026-09-18
//
// 对照 LiteReader.cpp:1819 的 findMatch()。规则：
//   1) 光标落在 `(` `[` `{` 上 → 向右按栈找**同类型**的闭括号；
//      落在 `)` `]` `}` 上 → 向左找**同类型**的开括号。
//      ⚠️「同类型」是必须的：只用「括号总数」配对的朴素写法在大中小括号混合嵌套时会把
//      `[` 与 `)` 配成一对（C++ 注释里就记了这个修正）。
//   2) SQL：光标落在 BEGIN / END / CASE 整词上时，按词栈配对，比 ()[]{} 是同一套语义 ——
//      这样 CASE...END、BEGIN...END 能被当成一对高亮，而不是「找不到匹配」。
//
// 纯函数、不依赖任何视图状态，便于自检直接断言（见 Diagnostics/SelfTest.cs）。

namespace LiteReader.Models;

/// <summary>一对匹配的括号。A 是较靠前的那个，B 是较靠后的那个。</summary>
/// <param name="AStart">A 的起始偏移。</param>
/// <param name="ALength">A 的长度（字符括号=1，SQL 的 BEGIN/END=词长）。</param>
/// <param name="BStart">B 的起始偏移。</param>
/// <param name="BLength">B 的长度。</param>
public readonly record struct BracketPair(int AStart, int ALength, int BStart, int BLength);

public static class BracketMatcher
{
    private const string OpenChars = "([{";
    private const string CloseChars = ")]}";

    /// <summary>
    /// 在 caretOffset 处尝试配一对括号。找到返回 true，并给出两端的偏移与长度。
    /// </summary>
    /// <param name="doc">文档。</param>
    /// <param name="caretOffset">光标偏移。可以正好落在括号字符上（这是唯一的判定条件）。</param>
    public static bool TryFind(DocumentModel doc, int caretOffset, out BracketPair pair)
    {
        pair = default;
        string text = doc.Text;
        if (caretOffset < 0 || caretOffset >= text.Length) return false;

        if (doc.Language == LanguageMode.Sql) return TryFindSql(doc, caretOffset, out pair);
        char c = text[caretOffset];

        int openIdx = OpenChars.IndexOf(c);
        if (openIdx >= 0)
        {
            int hit = ScanForward(text, caretOffset, OpenChars[openIdx], CloseChars[openIdx]);
            if (hit < 0) return false;
            pair = new BracketPair(caretOffset, 1, hit, 1);
            return true;
        }

        int closeIdx = CloseChars.IndexOf(c);
        if (closeIdx >= 0)
        {
            int hit = ScanBackward(text, caretOffset, OpenChars[closeIdx], CloseChars[closeIdx]);
            if (hit < 0) return false;
            pair = new BracketPair(hit, 1, caretOffset, 1);
            return true;
        }

        return false;
    }

    // SQL 两个方向都只看着色器产出的括号，复用其字符串、行注释和跨行注释状态。
    private static bool TryFindSql(DocumentModel doc, int caret, out BracketPair pair)
    {
        pair = default;
        char c = doc.Text[caret];
        int type = OpenChars.IndexOf(c);
        bool opening = type >= 0;
        if (!opening) type = CloseChars.IndexOf(c);
        int start = caret, length = 1, direction = opening ? 1 : -1;
        if (type < 0)
        {
            if (!WordMarker.IsWordChar(c)) return false;
            var (a, b) = WordMarker.WordBoundsAt(doc.Text, caret);
            start = a;
            length = b - a;
            direction = SyntaxHighlighter.SqlBlockDirection(doc.Text.AsSpan(start, length));
            if (direction == 0) return false;
        }

        int line = doc.LineIndexOf(caret);
        LineState state = doc.GetLineStartState(line);
        var tokens = new List<Token>();
        int depth = 0;
        while ((uint)line < (uint)doc.LineCount)
        {
            tokens.Clear();
            var text = doc.GetLine(line);
            state = SyntaxHighlighter.ScanLine(text, state, tokens, LanguageMode.Sql);
            for (int i = direction > 0 ? 0 : tokens.Count - 1; (uint)i < (uint)tokens.Count; i += direction)
            {
                Token token = tokens[i];
                if (token.Kind != TokenKind.Bracket) continue;
                int offset = doc.LineStartOffset(line) + token.Start;
                if (depth == 0 && offset != start) continue;
                int sign;
                if (type < 0)
                    sign = SyntaxHighlighter.SqlBlockDirection(text.Slice(token.Start, token.Length));
                else
                    sign = text[token.Start] == OpenChars[type] ? 1 : text[token.Start] == CloseChars[type] ? -1 : 0;
                if (sign == 0) continue;
                depth += sign * direction;
                if (depth != 0) continue;
                pair = direction > 0 ? new(start, length, offset, token.Length) : new(offset, token.Length, start, length);
                return true;
            }
            if (depth == 0) return false; // 光标处的词实际位于字符串或注释内。
            line += direction;
            if (direction < 0 && line >= 0) state = doc.GetLineStartState(line);
        }
        return false;
    }

    /// <summary>从 pos 起向右找配对的闭括号（同类型，按栈计数）。找不到返回 -1。</summary>
    private static int ScanForward(string text, int pos, char open, char close)
    {
        int stack = 1;
        for (int i = pos + 1; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == open) stack++;
            else if (ch == close && --stack == 0) return i;
        }
        return -1;
    }

    /// <summary>从 pos 起向左找配对的开括号（同类型，按栈计数）。找不到返回 -1。</summary>
    private static int ScanBackward(string text, int pos, char open, char close)
    {
        int stack = 1;
        for (int i = pos - 1; i >= 0; i--)
        {
            char ch = text[i];
            if (ch == close) stack++;
            else if (ch == open && --stack == 0) return i;
        }
        return -1;
    }
}
