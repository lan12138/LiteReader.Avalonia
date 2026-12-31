using LiteReader.Models;
using LiteReader.Services;
using LiteReader.ViewModels;

namespace LiteReader.Diagnostics;

public static partial class SelfTest
{
    private static async Task<int> SearchRegressionAsync()
    {
        int failures = 0;
        var vm = new MainWindowViewModel(ThemeService.Current!) { FindMatchCase = false };
        var doc = new DocumentModel();
        var tab = new DocumentTabViewModel(doc);
        vm.SelectedTab = tab;
        doc.SetText("hello world hello there", false);
        bool stable = true;
        foreach (string q in new[] { "h", "he", "hel", "hell", "hello" })
        {
            vm.FindQuery = q;
            stable &= await vm.PendingFind && tab.AnchorOffset == 0 && tab.CaretOffset == q.Length;
        }
        failures += Check("逐字输入查询时不在多个命中之间跳动", stable);
        doc.SetText("aaaa", false);
        tab.CaretOffset = 1;
        vm.FindQuery = "aa";
        failures += Check("重叠文本从下一个非重叠命中开始", tab.AnchorOffset == 2 && vm.FindStatus == "第 2 / 共 2 项");
        failures += Check("向前查找与序号遵循同一匹配规则", await vm.DoFindAsync(false) &&
            tab.AnchorOffset == 0 && vm.FindStatus == "第 1 / 共 2 项");

        string large = new string('x', 16_383) + "Info" + new string('y', 90_000) + "info";
        doc.SetText(large, false);
        tab.CaretOffset = 0;
        vm.FindQuery = "never";
        Task<bool> obsolete = vm.PendingFind;
        vm.FindQuery = "INFO";
        failures += Check("新查询覆盖旧任务，跨块匹配不会遗漏",
            await vm.PendingFind && !await obsolete && tab.AnchorOffset == 16_383 && vm.FindStatus == "第 1 / 共 2 项");
        var next = vm.DoFindAsync(true);
        failures += Check("大文件再次导航复用索引且无需等待扫描",
            next.IsCompletedSuccessfully && await next && tab.AnchorOffset == large.Length - 4);
        vm.FindMatchCase = true;
        failures += Check("大小写选项改变后重建索引", !await vm.PendingFind && vm.FindStatus == "未找到");
        vm.FindQuery = "Info";
        Task<bool> editing = vm.PendingFind;
        doc.Insert(0, "Info");
        failures += Check("编辑会取消旧版本查询", !await editing && vm.FindStatus.Length == 0);
        tab.CaretOffset = 0;
        failures += Check("编辑后按新版本定位", await vm.DoFindAsync(true) && tab.AnchorOffset == 0);
        vm.FindQuery = "yy";
        Task<bool> moved = vm.PendingFind;
        tab.CaretOffset = tab.AnchorOffset = 50;
        failures += Check("后台查找不会覆盖用户移动后的光标",
            !await moved && tab.CaretOffset == 50 && tab.AnchorOffset == 50 && vm.FindStatus.Length == 0);
        tab.CaretOffset = tab.AnchorOffset = 0;
        vm.FindQuery = "xy";
        Task<bool> closing = vm.PendingFind;
        vm.CloseFindCommand.Execute(null);
        failures += Check("关闭查找后旧结果不会回写状态", !await closing && vm.FindStatus.Length == 0);
        vm.FindQuery = "yy";
        Task<bool> switching = vm.PendingFind;
        vm.SelectedTab = null;
        failures += Check("切换文档后旧结果不会回写选区", !await switching && tab.AnchorOffset == 0);

        // 用朴素非重叠扫描核对稀疏索引在块边界、Unicode 和大量命中时的双向定位。
        string text = string.Concat(Enumerable.Repeat("aaAA αΒÄa 中文aAa😀\r\n", 4500));
        var random = new Random(713);
        foreach (string query in new[] { "aa", "a", "Αβ", "ä", "中文", "😀", "\r\naa", "missing" })
        {
            var expected = new List<int>();
            int pos = 0;
            while ((pos = text.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                expected.Add(pos);
                pos += query.Length;
            }
            var index = new MatchIndex(text, query, false);
            bool correct = index.Count == expected.Count;
            for (int i = 0; correct && i < 50; i++)
            {
                int caret = random.Next(text.Length + 1);
                if (expected.Count == 0)
                {
                    correct = index.Find(caret, true).Offset < 0 && index.Find(caret, false).Offset < 0;
                    continue;
                }
                int a = expected.FindIndex(p => p >= caret);
                int b = expected.FindLastIndex(p => p + query.Length < caret);
                if (a < 0) a = 0;
                if (b < 0) b = expected.Count - 1;
                correct = index.Find(caret, true) == (expected[a], a + 1) &&
                          index.Find(caret, false) == (expected[b], b + 1);
            }
            failures += Check($"非重叠双向查找与逐项基准一致（{query.Trim()}）", correct);
        }
        return failures;
    }
}
