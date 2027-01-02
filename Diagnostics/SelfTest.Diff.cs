using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiteReader.Models;
using LiteReader.Services;
using LiteReader.ViewModels;
using LiteReader.Views;

namespace LiteReader.Diagnostics;

public static partial class SelfTest
{
    private static async Task<int> DiffSmokeAsync(Window owner, string output)
    {
        int failures = 0;
        var diff = new LineDiff("A\r\nB\r\nC\r\nD", "A\nnew\nB\nC\nother");
        failures += Check("双列行号在插入后重新对齐，分开两段差异",
            diff.Changes.SequenceEqual([1, 4]) && diff.Rows[1] == new DiffRow(-1, 1, true) &&
            diff.Rows[2] == new DiffRow(1, 2, false) && diff.Added == 2 && diff.Removed == 1);
        failures += Check("双列对比忽略 LF 与 CRLF 的差别，保留末尾空行",
            new LineDiff("a\r\nb", "a\nb").Changes.Count == 0 &&
            new LineDiff("a\nb\n", "a\nb").Removed == 1);
        failures += Check("空文档对比与纯删除",
            new LineDiff("", "").Rows.Count == 0 && new LineDiff("a\nb", "").Removed == 2);
        failures += Check("文本中的换页符与换行符保持区别", new LineDiff("a\fb", "a\nb").Changes.Count == 1);
        failures += Check("行内差异按文本元素分割",
            LineDiff.CommonEdges("x😀!", "x😃!") == (1, 1) &&
            LineDiff.CommonEdges("xe\u0301", "xe") == (1, 0));
        var many = Enumerable.Range(0, 10000).Select(i => $"var x{i} = {i};").ToArray();
        string original = string.Join('\n', many);
        many[2] = "var first = 0;";
        many[^2] = "var last = 1;";
        var large = new LineDiff(original, string.Join('\n', many));
        failures += Check("万行文件保留中间相同行", large.Changes.SequenceEqual([2, 9998]));
        var repeated = string.Join('\n', Enumerable.Repeat("return;", 4000));
        var repeatedDiff = new LineDiff("old\n" + repeated + "\nA", "new\n" + repeated + "\nB");
        failures += Check("大量重复行保留顺序和边界", repeatedDiff.Changes.SequenceEqual([0, 4001]));
        bool cancelled = false;
        try { _ = new LineDiff(original, repeated, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        failures += Check("比较任务可取消", cancelled);
        var random = new Random(321);
        bool valid = true;
        for (int i = 0; i < 200 && valid; i++)
        {
            string Input() => string.Join('\n', Enumerable.Range(0, random.Next(48)).Select(_ => random.Next(7)));
            var d = new LineDiff(Input(), Input());
            valid = d.Rows.Where(r => r.Left >= 0).Select(r => r.Left).SequenceEqual(Enumerable.Range(0, d.Left.Length))
                && d.Rows.Where(r => r.Right >= 0).Select(r => r.Right).SequenceEqual(Enumerable.Range(0, d.Right.Length))
                && d.Rows.All(r => r.Changed || d.Left[r.Left] == d.Right[r.Right]);
        }
        failures += Check("200 组重复行、插入和删除均可重建输入", valid);

        var directory = Directory.CreateTempSubdirectory("LiteReader-compare-");
        var vm = new MainWindowViewModel(ThemeService.Current!);
        var window = new MainWindow { DataContext = vm };
        DocumentTabViewModel Open(string name, string content)
        {
            string path = Path.Combine(directory.FullName, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            vm.OpenFile(path);
            return vm.SelectedTab!;
        }
        async Task<MenuItem?> CompareItem(Control element)
        {
            ContextMenu menu = element.ContextMenu!;
            menu.Open(element);
            await PumpAsync();
            var item = menu.Items.OfType<MenuItem>().SingleOrDefault(m => (string?)m.Header == "对比差异");
            menu.Close();
            await PumpAsync();
            return item;
        }
        TabItem Header() => window.GetVisualDescendants().OfType<TabItem>().Single(t => t.IsSelected);
        EditorSurface Editor() => window.GetVisualDescendants().OfType<EditorSurface>()
            .First(t => t.Document == vm.SelectedTab!.Document);
        try
        {
            window.Show(owner);
            var left = Open("before.cs", "static string Format(string name)\n{\n    return name.Trim();\n}\n\n" +
                "int count = 2;\nvar city = \"上海\";\nConsole.WriteLine(city);\n");
            await PumpAsync();
            failures += Check("单个标签时正文和标签都没有对比入口",
                await CompareItem(Header()) == null && await CompareItem(Editor()) == null);
            var right = Open("after.cs", "static string Format(string name)\n{\n    if (name is null) return \"\";\n" +
                "    return name.Trim();\n}\n\nint count = 3;\nvar city = \"北京\";\nConsole.WriteLine(city);\n");
            right.Document.Insert(right.Document.CharCount, "// 尚未保存");
            vm.SelectedTab = left;
            await PumpAsync();
            var tabItem = await CompareItem(Header());
            var editorItem = await CompareItem(Editor());
            failures += Check("关闭菜单后释放动态对比项",
                !Header().ContextMenu!.Items.OfType<MenuItem>().Any(m => m.Name == "CompareFiles") &&
                !Editor().ContextMenu!.Items.OfType<MenuItem>().Any(m => m.Name == "CompareFiles"));
            failures += Check("正文和标签只列出另一个打开的文档",
                tabItem?.Items.Count == 1 && editorItem?.Items.Count == 1 &&
                editorItem.Items.OfType<MenuItem>().Single().Tag == right &&
                tabItem.Items.OfType<MenuItem>().Single().Tag == right);
            if (editorItem is not null)
            {
                editorItem.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await PumpAsync();
                var modal = window.OwnedWindows.OfType<DiffWindow>().SingleOrDefault();
                if (modal != null)
                {
                    for (int i = 0; i < 40 && modal.Comparison == null; i++) await PumpAsync();
                    await PumpAsync();
                    failures += Check("双列窗口与主窗口共用当前主题图标",
                        modal.Icon != null && ReferenceEquals(modal.Icon, window.Icon));
                    failures += Check("双列窗口对比的是两个标签的当前快照",
                        modal.Comparison is { } result && result.Right[^1] == "// 尚未保存" &&
                        result.Left[2].Contains("return name.Trim()") && result.Changes.Count == 3);
                    Capture(modal, Path.Combine(output, "diff.png"));
                    modal.FindControl<Button>("Next")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    modal.FindControl<Button>("Swap")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    failures += Check("切换差异与交换左右不丢位置",
                        modal.FindControl<DiffSurface>("Surface") is { Reverse: true, Current: 6 });
                    modal.Close();
                    await PumpAsync();
                }
                else failures += Check("点击另一标签后打开对比窗口", false);
            }
            failures += Check("对比后原文档、修改状态和选中标签保留",
                right.Document.IsDirty && !left.Document.IsDirty && vm.SelectedTab == left &&
                !File.ReadAllText(right.Document.FilePath).Contains("// 尚未保存"));
            var third = Open("another/after.cs", "same name");
            vm.SelectedTab = left;
            await PumpAsync();
            var choices = (await CompareItem(Header()))?.Items.OfType<MenuItem>().ToArray() ?? [];
            failures += Check("三个标签排除自身并区分同名目标", choices.Length == 2 &&
                choices[0].Tag == right && choices[1].Tag == third &&
                ((string?)choices[1].Header)?.Contains("another") == true);
            vm.Tabs.Remove(third);
            vm.Tabs.Remove(right);
            await PumpAsync();
            failures += Check("关闭到仅剩一个文件后不残留旧菜单",
                await CompareItem(Header()) == null && await CompareItem(Editor()) == null);
        }
        finally
        {
            foreach (var modal in window.OwnedWindows.ToArray()) modal.Close();
            vm.Tabs.Clear();
            window.Close();
            directory.Delete(recursive: true);
        }
        return failures;
    }
}
