using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.VisualTree;
using LiteReader.ViewModels;
using LiteReader.Views;

namespace LiteReader.Diagnostics;

public static partial class SelfTest
{
    private static async Task<int> MarkdownSmokeAsync(MainWindow window, MainWindowViewModel vm, string outDir)
    {
        var original = vm.SelectedTab;
        int failures = 0;
        MarkdownSurface? Active() => window.GetVisualDescendants().OfType<MarkdownSurface>()
            .FirstOrDefault(x => x.IsVisible && x.Document == vm.SelectedTab?.Document);
        if (original?.IsMarkdownDocument == true)
        {
            failures += Check("实文件默认进入 Markdown 视图", original.MarkdownPreview && Active()?.ParsedDocument != null);
            failures += Check("Markdown 打开时隐藏源码编辑器",
                !window.GetVisualDescendants().OfType<EditorSurface>().Any(x => x.IsVisible && x.Document == original.Document));
        }

        const string sample = """
            # Markdown 原位编辑

            选中文字后使用 **粗体**、*斜体*、~~删除线~~、==高亮==、++下划线++ 或 `行内代码`。
            测试 H~2~O、x^2^、[同页标题](#markdown-原位编辑) 和中文输入。

            > 引用可以包含 **强调**，也能在这里编辑。

            3. 第三个条目
            4. 第四个条目

            - [x] 已完成
            - [ ] 待处理

            | 左对齐 | 居中 | 右对齐 |
            | :--- | :---: | ---: |
            | 文字与 `code` | 甲<br>乙 | 123.45 |
            | a\|b | 这是很长的一段文字，缩窄窗口后仍会完整显示内容，支持多行换行。 | 6 |

            ```csharp
            var message = "Hello, Markdown";
            Console.WriteLine(message);
            ```
            """;
        string temp = Directory.CreateTempSubdirectory("LiteReader-MD-").FullName;
        string path = Path.Combine(temp, "Markdown 示例.md");
        File.WriteAllText(path, sample);
        vm.OpenFile(path);
        await PumpAsync();
        var tab = vm.SelectedTab;
        if (tab?.Document.FilePath != Path.GetFullPath(path) || Active() is not { } md)
        {
            File.Delete(path);
            Directory.Delete(temp);
            return failures + Check("临时 Markdown 视图创建成功", false);
        }
        try
        {
            var doc = tab.Document;
            md.Focus();
            await PumpAsync();
            Capture(window, Path.Combine(outDir, "markdown.png"));
            failures += Check("解析标题与表格", md.ParsedDocument?.Outline.Count == 1
                && md.ParsedDocument.Blocks.OfType<MD.Models.TableBlock>().Any());
            failures += Check("侧栏大纲已接入当前文档", tab.MarkdownOutline.Count == 1
                && tab.MarkdownOutline[0].Text == "Markdown 原位编辑");
            md.Click(new Point(md.Bounds.Width / 2, 32), KeyModifiers.None, 1);
            failures += Check("点击标题末尾定位", md.CaretOffset == doc.LineEndOffset(0));
            var request = new TextInputMethodClientRequestedEventArgs
            {
                RoutedEvent = InputElement.TextInputMethodClientRequestedEvent
            };
            md.RaiseEvent(request);
            var ime = request.Client;
            ime?.SetPreeditText("ce", 2);
            ime?.SetPreeditText("ce'shi", 6);
            await PumpAsync();
            failures += Check("中文输入法组字不修改源文件和历史", ime is { SupportsPreedit: true }
                && ime.CursorRectangle.Height > 0 && doc.Text == sample && !doc.IsDirty);
            ime?.SetPreeditText(null, null);
            md.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "测试" });
            await PumpAsync();
            failures += Check("控件输入回写真实文档与标题星号", doc.Text.StartsWith("# Markdown 原位编辑测试", StringComparison.Ordinal)
                && tab.Title.EndsWith(" *", StringComparison.Ordinal) && tab.CaretOffset == doc.LineEndOffset(0));
            md.HandleKey(Key.Z, KeyModifiers.Control);
            failures += Check("Markdown 撤销恢复原文", doc.Text == sample && !doc.IsDirty);
            int p = doc.Text.IndexOf("选中文字", StringComparison.Ordinal);
            md.Select(p, p + 4);
            md.HandleKey(Key.B, KeyModifiers.Control);
            failures += Check("Ctrl+B 回写 Markdown", doc.Text.Contains("**选中文字**"));
            md.HandleKey(Key.B, KeyModifiers.Control);
            failures += Check("再次 Ctrl+B 取消", doc.Text == sample);
            p = doc.Text.IndexOf("123.45", StringComparison.Ordinal);
            md.Select(p, p + 6);
            md.Insert("A|B");
            failures += Check("单元格保留分隔符", doc.Text.Contains("| A\\|B |"));
            md.HandleKey(Key.Z, KeyModifiers.Control);
            vm.FindQuery = "待处理";
            await PumpAsync();
            failures += Check("查找选区传入 Markdown", md.CaretOffset > md.AnchorOffset
                && doc.Text[md.AnchorOffset..md.CaretOffset] == "待处理");
            vm.FindQuery = string.Empty;
            md.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = Key.E, KeyModifiers = KeyModifiers.Control
            });
            await PumpAsync();
            var source = window.GetVisualDescendants().OfType<EditorSurface>().FirstOrDefault(x => x.Document == doc && x.IsVisible);
            failures += Check("切到源码后同步选区", !tab.MarkdownPreview && source != null
                && source.CaretOffset == md.CaretOffset && source.AnchorOffset == md.AnchorOffset);
            source?.HandleText("下一项");
            window.ToggleMarkdown();
            await PumpAsync();
            failures += Check("切回后重新解析源码编辑", Active() != null && doc.Text.Contains("下一项") && md.ParsedDocument != null);
            md.HandleKey(Key.Z, KeyModifiers.Control);
            failures += Check("两种模式共用撤销栈", doc.Text == sample);
            md.Select(doc.CharCount, doc.CharCount);
            md.HandleKey(Key.Home, KeyModifiers.Control);
            md.HandleKey(Key.Right);
            await PumpAsync();
            failures += Check("跳回第一屏", md.PreviewOffset < 1);
            md.Select(0, doc.CharCount);
            md.Insert("");
            md.Insert("```cs");
            md.HandleKey(Key.Enter);
            md.Insert("int x = 1;");
            await PumpAsync();
            vm.SaveCommand.Execute(null);
            failures += Check("直接保存围栏和中文输入", File.ReadAllText(path).Replace("\r\n", "\n") == "```cs\nint x = 1;\n```" && !doc.IsDirty);
            md.HandleKey(Key.Enter, KeyModifiers.Control);
            md.Insert("继续正文");
            failures += Check("Ctrl+Enter 离开代码区", doc.Text.EndsWith("```" + doc.NewLine + doc.NewLine + "继续正文", StringComparison.Ordinal));
            var confirm = vm.AskSaveAsync;
            int requests = 0;
            vm.AskSaveAsync = (unsaved, prompt) =>
            {
                if (unsaved == doc && prompt == SavePrompt.UnsavedChanges) requests++;
                return Task.FromResult(SaveChoice.Cancel);
            };
            try { await vm.CloseTabCommand.ExecuteAsync(tab); }
            finally { vm.AskSaveAsync = confirm; }
            failures += Check("取消关闭保留未保存的 Markdown", requests == 1 && vm.Tabs.Contains(tab) && doc.IsDirty);

            doc.SetText("- [ ] 待办\n- [x] 已完成", dirty: false);
            md.Select(0, 0);
            await PumpAsync();
            double left = Math.Max(24, (md.Bounds.Width - 13 - Math.Max(920, 64 * (Services.EditorSettings.FontSize + 2))) / 2);
            md.Click(new Point(left + 6, 30), KeyModifiers.None, 1);
            failures += Check("点击任务框只改动一处", doc.Text == "- [x] 待办\n- [x] 已完成");
            md.HandleKey(Key.Z, KeyModifiers.Control);
            failures += Check("撤销勾选", !doc.IsDirty && doc.Text.StartsWith("- [ ]", StringComparison.Ordinal));

            doc.SetText(string.Join("\n\n", Enumerable.Range(1, 1200).Select(n => $"## 小节 {n}\n\n**正文** {n}")), dirty: false);
            md.Select(0, 0);
            await PumpAsync();
            md.ScrollToBlock(2300);
            await PumpAsync();
            failures += Check("长文档大纲跳转", md.PreviewOffset > md.Bounds.Height
                && doc.LineIndexOf(tab.CaretOffset) == 4600 && tab.MarkdownOutline.Count == 1200);
            if (original != null)
            {
                double saved = md.PreviewOffset;
                vm.SelectedTab = original;
                await PumpAsync();
                vm.SelectedTab = tab;
                await PumpAsync();
                failures += Check("切换标签保持 Markdown 位置", Active() is { } restored
                    && Math.Abs(restored.PreviewOffset - saved) < 1 && restored.CaretOffset == tab.CaretOffset);
            }
        }
        finally
        {
            tab.Document.SetText("", dirty: false);
            LeaveTempTab(vm, tab, original);
            File.Delete(path);
            Directory.Delete(temp);
            await PumpAsync();
        }
        return failures;
    }
}
