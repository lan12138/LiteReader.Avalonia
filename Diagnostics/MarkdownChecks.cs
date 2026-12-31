using System.Text;
using LiteReader.Models;
using MD.Markdown;
using MD.Models;

namespace LiteReader.Diagnostics;

internal static class MarkdownChecks
{
    internal static void Run(List<string> failures)
    {
        void Check(bool ok, string description)
        {
            if (!ok) failures.Add(description);
        }

        var doc = new DocumentModel();
        string eol = Environment.NewLine; // 无路径的内存文档使用系统换行，已有换行不变。
        MarkdownBuffer Load(string input)
        {
            doc.SetText(input, dirty: false);
            var buffer = new MarkdownBuffer(doc.Text, "sample.MD");
            Check(buffer.Warning == null, buffer.Warning ?? "");
            return buffer;
        }
        int Apply(MarkdownBuffer buffer, MarkdownChange? change, string expected, string description)
        {
            int result = change == null ? -1 : buffer.Apply(doc, change.Value);
            Check(doc.Text == expected, $"{description}：{doc.Text.Replace("\r", "␍").Replace("\n", "↵")}");
            doc.BreakUndoCoalescing();
            return result;
        }

        Check(DocumentModel.IsMarkdownPath("示例.MARKDOWN") && DocumentModel.IsMarkdownPath("x.mkd")
            && !DocumentModel.IsMarkdownPath("x.md.cs"), "文件扩展名");
        var m = Load("---\r\ntitle: demo\r\n---\r\n\r\n## **多字** 标题 ###\r\n\r\n> - [X] [项目](doc.md \"地址\")\r\n>   续行");
        var h = m.Fields.First(f => f.Block is HeadingBlock);
        Check(h.Text == "多字 标题" && h.Fragment.View.Runs[0].Style.HasFlag(Ink.Bold), "标题显示文字与粗体");
        Check(m.ToSource(m.ToRaw(h.Start)) == h.Start, "CRLF 偏移还原");
        var item = m.Fields.First(f => f.Item != null);
        Check(item.Text == "项目\n续行" && item.Item is { IsTask: true, IsChecked: true }, $"嵌套任务 + 链接：{item.Text}");
        Apply(m, m.Insert(item.Source(1), item.Source(1), "子"), m.Raw.Replace("项目", "项子目"), "不改链接地址和引用前缀");
        doc.Undo();
        Check(doc.Text == m.Raw && !doc.IsDirty, "撤销后恢复干净");
        doc.Redo();
        Check(doc.IsDirty && doc.Text == m.Raw.Replace("项目", "项子目"), "重做并恢复修改标记");
        m = Load(m.Raw);
        Apply(m, m.ToggleTask(m.Fields.First(f => f.Item != null)), m.Raw.Replace("[X]", "[ ]"), "切换任务框");
        m = Load("3. 三\n4. 四\n\n- [x] 完成");
        Check(m.Parsed.Blocks.First() is ListBlock { Start: 3 }, "有序列表起始编号");
        Apply(m, m.Enter(4, 4, false), m.Raw.Replace("三", $"三{eol}4. "), "有序列表续写");
        m = Load("> - [x] 完成");
        Apply(m, m.Enter(m.Text.Length, m.Text.Length, false), $"> - [x] 完成{eol}> - [ ] ", "引用任务续写");
        m = Load("- [ ] ");
        Apply(m, m.Enter(m.Text.Length, m.Text.Length, false), "", "空任务退出");
        m = Load("**aa**aa");
        Apply(m, m.Delete(3, 3, true), "**a**aa", "从重复文字中准确删除首字符");
        m = Load("先 **甲乙** 后");
        Apply(m, m.Insert(4, 6, ""), "先  后", "删除完整粗体时清理配对标记");
        m = Load("先 **甲乙** 后");
        Apply(m, m.Insert(5, 9, ""), "先 **甲**后", "跨样式删选区");
        m = Load("前 **加粗**\n\n[链接](page.md) 后");
        var first = m.Fields[0];
        var last = m.Fields[^1];
        Apply(m, m.Insert(first.Source(3), last.Source(1), ""), "前 **加**[接](page.md) 后", "跨段删除保留两侧配对标记");
        m = Load("前文\n\n[ref]: doc.md\n\n[后文][ref]");
        Check(m.Insert(1, m.Fields[^1].Source(1), "") == null, "跨段编辑保护中间的引用定义");
        m = Load("脚注[^long]正文\n\n[^long]: 说明");
        var foot = m.Fields[0];
        int note = foot.Text.IndexOf('[');
        Check(note >= 0 && foot.Step(note, false) == note + 3, "脚注替代文本只占一个光标停靠点");
        Apply(m, m.Delete(foot.Source(note), foot.Source(note), false), "脚注正文\n\n[^long]: 说明", "向前删除整个脚注引用");
        m = Load("文本");
        Apply(m, m.Format(0, 2, "**"), "**文本**", "加粗");
        m = Load(doc.Text);
        Apply(m, m.Format(2, 6, "**"), "文本", "取消加粗");
        m = Load("A👩‍💻e\u0301");
        Apply(m, m.Delete(m.Text.Length, m.Text.Length, true), "A👩‍💻", "按组合字符退格");
        m = Load(doc.Text);
        Apply(m, m.Delete(m.Text.Length, m.Text.Length, true), "A", "按完整 emoji 退格");
        m = Load("| A | B | C |\n| :-- | :-: | --: |\n| a\\|b | `x|y` | **甲**<br>乙 |");
        var fields = m.Fields.Where(f => f.Row == 1).ToList();
        Check(fields.Count == 3 && fields[0].Block is TableBlock { Columns.Count: 3 } && fields[0].Text == "a|b" && fields[1].Text == "x|y" && fields[2].Text == "甲\n乙",
            "表格转义、行内代码和换行：" + string.Join(",", fields.Select(x => x.Text)));
        if (fields.Count == 3)
        {
            int p = fields[2].End;
            Apply(m, m.Insert(p, p, "|\n值"), m.Raw.Replace("乙", "乙\\|<br>值"), "单元格粘贴保留列结构");
        }
        m = Load("| A | B | C |\n|---|---|---|\n|a||b|\n||||");
        Check(m.Fields.Count(f => f.IsCell) == 9, "连续管道符表示的空格也可编辑");
        var empty = m.Fields.FirstOrDefault(f => f.Row == 1 && f.Column == 1);
        if (empty != null) Apply(m, m.Insert(empty.Start, empty.End, "空"), m.Raw.Replace("a||b", "a|空|b"), "空单元格输入");

        m = Load("```cs");
        int caret = Apply(m, m.Enter(5, 5, false), $"```cs{eol}{eol}```", "自动补全围栏");
        m = Load(doc.Text);
        Check(m.Fields.First().IsCode && m.Fields.First().Text == "", "空代码区");
        int at = m.ToSource(caret);
        Apply(m, m.Insert(at, at, "if (ok) {"), $"```cs{eol}if (ok) {{{eol}```", "进入空代码区");
        m = Load(doc.Text);
        int end = m.Fields.First().End;
        Apply(m, m.Enter(end, end, false), $"```cs{eol}if (ok) {{{eol}    {eol}```", "代码自动缩进");
        m = Load("```\n```");
        Apply(m, m.Insert(4, 4, "test"), $"```\ntest{eol}```", "直接相邻的围栏之间输入");
        m = Load("```text\nx\n```");
        Apply(m, m.Insert(9, 9, "\n```"), $"````text{eol}x{eol}```{eol}````", "粘贴含闭栏的代码");
        m = Load("缩写 JSON，脚注[^test]，$x$ 与 &amp;、<kbd>Ctrl</kbd>。\n\n[^test]: 注解\n\n*[JSON]: 定义");
        Check(m.Fields[0].Text.Contains("JSON") && m.Fields[0].Text.Contains("[1]") && m.Fields[0].Text.Contains("x 与 &、Ctrl"),
            "缩写、脚注、数学、HTML 实体与键帽：" + m.Fields[0].Text);
        Check(m.Fields.Any(f => f.Block?.FootnoteLabel != null), "脚注定义");
        m = Load("");
        Apply(m, m.Insert(0, 0, "# 新文档"), "# 新文档", "空文件直接输入");

        void TypeSequence(string initial, int position, string keys, string expected)
        {
            doc.SetText(initial, dirty: false);
            foreach (char c in keys)
            {
                var buffer = new MarkdownBuffer(doc.Text, "test.md");
                int source = buffer.ToSource(position);
                MarkdownChange? change = c switch
                {
                    '\n' => buffer.Enter(source, source, false),
                    '\b' => buffer.Delete(source, source, true),
                    _ => buffer.Insert(source, source, c.ToString())
                };
                if (change is not { } edit) { failures.Add("未处理连续按键：" + keys); break; }
                position = buffer.Apply(doc, edit);
            }
            Check(TextFileFormat.ToLf(doc.Text) == expected, "逐键输入：" + keys.Replace("\n", "↵")
                + " 结果：" + TextFileFormat.ToLf(doc.Text).Replace("\n", "↵"));
        }
        TypeSequence("", 0, "## 测试\n段落 **加粗** 和 `代码`。", "## 测试\n\n段落 **加粗** 和 `代码`。");
        TypeSequence("", 0, "- [ ] 第一项\n第二项\n\n结束", "- [ ] 第一项\n- [ ] 第二项\n\n结束");
        TypeSequence("", 0, "```js\nlet a = 1;\nabc\b", "```js\nlet a = 1;\nab\n```");
        TypeSequence("前文\n\n后文", 2, "\n段落", "前文\n\n段落\n\n后文");
        TypeSequence("前文\n\n后文", 2, "\n```js\nabc", "前文\n\n```js\nabc\n```\n\n后文");
        TypeSequence("> 引用", 4, "\n一行", "> 引用\n> 一行");
        TypeSequence("**粗体**", 3, "\n", "**粗**\n\n**体**");
        TypeSequence("## 标题 ###", 5, "\n正文", "## 标题 ###\n\n正文");
        TypeSequence("标题\n====", 2, "\n正文", "标题\n====\n\n正文");
        TypeSequence("开头\n\n- 项目\n\n结束", 8, "\n第二", "开头\n\n- 项目\n- 第二\n\n结束");
        TypeSequence("", 0, "a\n\nb", "a\n\n\nb");
        TypeSequence("```cs\n```", 6, "x", "```cs\nx\n```");

        string folder = Path.Combine(Path.GetTempPath(), "LiteReader-md-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "中文样本.md");
        try
        {
            foreach (var enc in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true),
                       Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.GetEncoding("GB18030"), Encoding.GetEncoding(936), Encoding.GetEncoding(950) })
            foreach (string nl in new[] { "\r\n", "\n", "\r" })
            {
                const string title = "# Markdown";
                File.WriteAllText(file, title + nl + "中文" + nl, enc);
                var original = File.ReadAllBytes(file);
                doc.Load(file);
                doc.Save();
                Check(original.AsSpan().SequenceEqual(File.ReadAllBytes(file)), enc.WebName + " 空保存字节一致");
                doc.Insert(title.Length, "!");
                doc.Save();
                Check(File.ReadAllText(file, enc) == title + "!" + nl + "中文" + nl
                    && File.ReadAllBytes(file).AsSpan().StartsWith(enc.GetPreamble()), enc.WebName + " 编辑回写保真");
                doc.Insert(title.Length + 1, "!");
                Check(doc.IsDirty, "保存后继续输入应置脏");
                doc.Undo();
                Check(!doc.IsDirty, "撤销到保存点");
                doc.Undo();
                doc.Insert(0, "X");
                Check(doc.IsDirty, "撤销后分叉不能误判为保存点");
            }

            // 单字节 Latin-1 文档无法写入中文。失败不能改动原件，确认转存后继续保存也应保持 UTF-8。
            File.WriteAllText(file, "# é\r", Encoding.Latin1);
            doc.Load(file);
            Check(doc.EncodingName == "ISO-8859-1" && doc.Text == "# é\n", "正确载入 Latin-1 和 CR 换行");
            doc.Insert(2, "中文");
            bool rejected = false;
            try { doc.Save(); }
            catch (EncoderFallbackException) { rejected = true; }
            Check(rejected && doc.IsDirty && File.ReadAllText(file, Encoding.Latin1) == "# é\r",
                "不支持的字符不会覆盖 Markdown 原件");
            doc.Save(convertToUtf8: true);
            doc.Insert(4, "!");
            doc.Save();
            Check(!doc.IsDirty && doc.EncodingName == "UTF-8" && !doc.HasBom
                && File.ReadAllBytes(file).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes("# 中文!é\r")),
                "转存 Markdown 后继续保存，保留 CR 和 UTF-8 无 BOM");
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(folder);
        }
    }
}
