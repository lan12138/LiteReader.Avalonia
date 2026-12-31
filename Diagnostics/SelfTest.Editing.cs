using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiteReader.Models;
using LiteReader.Services;
using LiteReader.ViewModels;
using LiteReader.Views;

namespace LiteReader.Diagnostics;

public static partial class SelfTest
{
    private static int LayoutCacheSmoke(Window owner)
    {
        int failures = 0;
        var doc = new DocumentModel { Language = LanguageMode.CLike };
        doc.SetText("value\nint a;\n*/\nint tail;", false);
        var ed = new EditorSurface { Document = doc };
        var host = new Window { Content = ed, Width = 400, Height = 200, ShowInTaskbar = false };
        host.Show(owner);
        try
        {
            object first = ed.LayoutForTest(0), middle = ed.LayoutForTest(1), tail = ed.LayoutForTest(3);
            doc.Insert(0, "x");
            failures += Check("编辑单行复用其他行的布局", first != ed.LayoutForTest(0) &&
                middle == ed.LayoutForTest(1) && tail == ed.LayoutForTest(3));
            doc.Insert(0, "/*");
            failures += Check("跨行注释改变时刷新受影响行，注释结束后复用布局",
                middle != ed.LayoutForTest(1) && tail == ed.LayoutForTest(3));
            doc.Language = LanguageMode.Markup;
            failures += Check("切换语言使行布局失效", tail != ed.LayoutForTest(3));
            var other = new DocumentModel();
            other.SetText("other text");
            ed.Document = other;
            object current = ed.LayoutForTest(0);
            doc.Insert(0, "\n");
            failures += Check("旧文档改动不影响新文档布局", current == ed.LayoutForTest(0));
            other.Insert(0, "x");
            failures += Check("新文档编辑更新布局", current != ed.LayoutForTest(0));

            var log = new DocumentModel();
            log.SetText("INFO ready\n");
            _ = log.FunctionNames();
            log.Insert(0, "Calculate(");
            failures += Check("空的函数名索引也会节流", log.FunctionNames().Count == 0);
            log.Language = LanguageMode.CLike;
            failures += Check("切换语言后重新建立函数名索引", log.FunctionNames().Contains("Calculate"));
        }
        finally { host.Close(); }
        return failures;
    }

    private static async Task<int> CloseSmokeAsync(Window owner, string outDir)
    {
        int failures = 0;
        var dir = Directory.CreateTempSubdirectory("LiteReader-close-");
        var vm = new MainWindowViewModel(ThemeService.Current!);
        var window = new MainWindow { DataContext = vm };
        DocumentTabViewModel Open(string name, Encoding? encoding = null)
        {
            string path = Path.Combine(dir.FullName, name);
            File.WriteAllText(path, "测试", encoding ?? new UTF8Encoding(false));
            vm.OpenFile(path);
            vm.SelectedTab!.Document.Insert(0, "😀");
            return vm.SelectedTab;
        }
        async Task AnswerAsync(string? button, string? capture = null)
        {
            await PumpAsync();
            var dialog = window.OwnedWindows.OfType<SaveDialog>().Single();
            if (capture is not null) Capture(dialog, Path.Combine(outDir, capture));
            if (button is null) dialog.Close();
            else dialog.GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsVisible && (string?)b.Content == button)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await PumpAsync();
        }

        try
        {
            window.Show(owner);
            await PumpAsync();
            var first = Open("first.txt");
            Task close = first.CloseCommand!.ExecuteAsync(null);
            await AnswerAsync(null, "save-prompt.png");
            await close;
            failures += Check("关闭提示框相当于取消关闭标签", vm.Tabs.Contains(first) && first.Document.IsDirty);

            var second = Open("second.txt", Encoding.GetEncoding(936));
            await PumpAsync();
            var header = window.GetVisualDescendants().OfType<TabItem>().Single(t => t.IsSelected);
            var menu = header.ContextMenu!;
            menu.Open(header);
            await PumpAsync();
            var commands = menu.Items.OfType<MenuItem>().Where(item => item.Command != null).ToArray();
            failures += Check("右键菜单的四个关闭入口都接入保存确认", commands.Length == 4 &&
                commands[0].Command == vm.CloseTabCommand && commands[1].Command == vm.CloseTabsToRightCommand &&
                commands[2].Command == vm.CloseTabsToLeftCommand && commands[3].Command == vm.CloseAllTabsCommand &&
                commands.Take(3).All(c => c.CommandParameter == second));
            menu.Close();
            failures += Check("Ctrl+W 绑定到统一关闭命令", window.KeyBindings.Any(k =>
                k.Gesture is { Key: Key.W, KeyModifiers: KeyModifiers.Control } && k.Command == vm.CloseTabCommand));
            byte[] original = File.ReadAllBytes(second.Document.FilePath);
            Task save = vm.SaveCommand.ExecuteAsync(null);
            await AnswerAsync("取消", "encoding-prompt.png");
            await save;
            failures += Check("取消转存保留 GBK 原文件和修改标记",
                second.Document.IsDirty && original.SequenceEqual(File.ReadAllBytes(second.Document.FilePath)));
            Task all = vm.CloseAllTabsCommand.ExecuteAsync(null);
            await AnswerAsync("放弃更改");
            await AnswerAsync("保存");
            await AnswerAsync("取消");
            await all;
            failures += Check("批量关闭途中取消不会移除先前选过放弃的标签",
                vm.Tabs.Count == 2 && first.Document.IsDirty && second.Document.IsDirty);
            Task right = vm.CloseTabsToRightCommand.ExecuteAsync(first);
            await AnswerAsync("保存");
            await AnswerAsync("转存为 UTF-8");
            await right;
            failures += Check("关闭右侧时转存 UTF-8 并保留基准标签",
                vm.Tabs.Count == 1 && vm.SelectedTab == first && !second.Document.IsDirty &&
                File.ReadAllText(second.Document.FilePath) == second.Document.Text);

            var third = Open("third.txt");
            File.SetAttributes(first.Document.FilePath, FileAttributes.ReadOnly);
            try
            {
                Task left = vm.CloseTabsToLeftCommand.ExecuteAsync(third);
                await AnswerAsync("保存");
                await left;
                failures += Check("只读文件保存失败不会关闭标签", vm.Tabs.Count == 2 && first.Document.IsDirty &&
                    File.ReadAllText(first.Document.FilePath) == "测试");
            }
            finally { File.SetAttributes(first.Document.FilePath, FileAttributes.Normal); }

            Task current = vm.CloseTabCommand.ExecuteAsync(null);
            await AnswerAsync("放弃更改");
            await current;
            failures += Check("关闭当前标签时放弃更改不写原文件",
                vm.Tabs.Count == 1 && vm.SelectedTab == first && File.ReadAllText(third.Document.FilePath) == "测试");

            window.Close();
            await AnswerAsync("取消");
            failures += Check("取消退出时原窗口继续可用", window.IsVisible && first.Document.IsDirty);
            window.Close();
            await AnswerAsync("保存");
            failures += Check("退出窗口前成功保存", !window.IsVisible &&
                File.ReadAllText(first.Document.FilePath) == first.Document.Text);
        }
        finally
        {
            if (window.IsVisible)
            {
                foreach (var dialog in window.OwnedWindows.OfType<SaveDialog>().ToArray()) dialog.Close();
                vm.Tabs.Clear();
                window.Close();
            }
            dir.Delete(recursive: true);
        }
        return failures;
    }

    private static int SaveSmoke()
    {
        int failures = 0;
        var dir = Directory.CreateTempSubdirectory("LiteReader-save-");
        string path = Path.Combine(dir.FullName, "sample.txt");
        try
        {
            var doc = new DocumentModel();
            doc.Insert(0, "A");
            doc.Save(path);
            doc.Insert(1, "B");
            failures += Check("保存后立即继续输入会显示未保存", doc.IsDirty && File.ReadAllText(path) == "A");
            doc.Undo();
            failures += Check("撤销输入不会越过保存点", doc.Text == "A" && !doc.IsDirty);
            doc.Redo();
            failures += Check("重做恢复保存后的改动", doc.Text == "AB" && doc.IsDirty);

            doc.SetText("", false);
            doc.Insert(0, "A");
            doc.Save(path);
            doc.Undo();
            doc.Insert(0, "C");
            failures += Check("同深度的新历史分支有独立的修改标记", doc.IsDirty && !doc.CanRedo);

            doc.SetText("", false);
            for (int i = 0; i < 2000; i++) { doc.Insert(0, "x"); doc.BreakUndoCoalescing(); }
            doc.Save(path);
            doc.Insert(0, "y");
            failures += Check("撤销栈裁剪后仍能发现新改动", doc.IsDirty);
            doc.Undo();
            failures += Check("裁剪后仍可撤回保存点", !doc.IsDirty && doc.Text == File.ReadAllText(path));

            Encoding[] encodings = [new UTF8Encoding(false), new UTF8Encoding(true),
                Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.GetEncoding(936)];
            foreach (Encoding encoding in encodings)
            {
                File.WriteAllText(path, "中文测试\r\nline\n", encoding);
                byte[] before = File.ReadAllBytes(path);
                doc.Load(path);
                doc.Save();
                failures += Check($"{encoding.WebName}（BOM={encoding.Preamble.Length}）原样写回",
                    before.SequenceEqual(File.ReadAllBytes(path)));
            }

            byte[] gbk = File.ReadAllBytes(path);
            doc.Insert(0, "😀");
            bool rejected = false;
            try { doc.Save(); }
            catch (EncoderFallbackException) { rejected = true; }
            failures += Check("GBK 无法表示的字符不会覆盖原文件",
                rejected && doc.IsDirty && gbk.SequenceEqual(File.ReadAllBytes(path)));
            doc.Save(convertToUtf8: true);
            failures += Check("同意转存 UTF-8 后保留全部字符并更新编码",
                !doc.IsDirty && doc.EncodingName == "UTF-8" && !doc.HasBom &&
                File.ReadAllText(path) == doc.Text && doc.Text.StartsWith("😀", StringComparison.Ordinal));

            File.WriteAllText(path, "original");
            doc.Load(path);
            doc.Insert(0, "new ");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (OperatingSystem.IsWindows())
                {
                    bool failed = false;
                    try { doc.Save(); }
                    catch (IOException) { failed = true; }
                    failures += Check("目标文件被锁定时原文和未保存状态均保留",
                        failed && doc.IsDirty && File.ReadAllText(path) == "original");
                }
            }
            failures += Check("保存结束后不遗留临时文件", dir.EnumerateFiles().Count() == 1);
        }
        finally { dir.Delete(recursive: true); }
        return failures;
    }

    private static async Task<int> EditingBoundarySmokeAsync()
    {
        int failures = 0;
        var doc = new DocumentModel();
        var ed = new EditorSurface { Document = doc };
        foreach (string unit in new[] { "\r\n", "😀", "e\u0301", "👨‍👩‍👧" })
        {
            string source = "a" + unit + "b";
            string name = unit == "\r\n" ? "CRLF" : unit;
            doc.SetText(source, false);
            ed.SelectRange(1, 1);
            ed.HandleKey(Key.Right, KeyModifiers.None);
            failures += Check($"右移跨过完整 {name}", ed.CaretOffset == source.Length - 1);
            ed.SelectRange(source.Length - 1, source.Length - 1);
            ed.HandleKey(Key.Back, KeyModifiers.None);
            failures += Check($"退格删除完整 {name}", doc.Text == "ab" && ed.CaretOffset == 1);
            ed.Undo();
            failures += Check($"撤销完整恢复 {name}", doc.Text == source && !doc.IsDirty);
            ed.SelectRange(1, 1);
            ed.HandleKey(Key.Delete, KeyModifiers.None);
            failures += Check($"Delete 删除完整 {name}", doc.Text == "ab" && doc.LineCount == 1);
        }
        doc.SetText("abc", false);
        ed.SelectRange(0, 2);
        ed.Cut(); // 未挂载到窗口，无法取得系统剪贴板。
        failures += Check("剪贴板不可用时保留选区和文本", doc.Text == "abc" && ed.HasSelectionNow && !doc.IsDirty);
        await ed.CopyAsync(true, _ => Task.FromException(new IOException("测试写入失败")));
        failures += Check("剪贴板写入失败不删除文本", doc.Text == "abc" && ed.HasSelectionNow);
        var saved = new TaskCompletionSource();
        Task cut = ed.CopyAsync(true, _ => saved.Task);
        ed.SelectRange(1, 3);
        saved.SetResult();
        await cut;
        failures += Check("异步剪切不会误删新选区", doc.Text == "abc" && ed.AnchorOffset == 1);
        string clipboard = "";
        await ed.CopyAsync(true, s => { clipboard = s; return Task.CompletedTask; });
        failures += Check("剪切成功时只删除复制的文字", clipboard == "bc" && doc.Text == "a");
        return failures;
    }
}
