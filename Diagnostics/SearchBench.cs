using System.Diagnostics;
using LiteReader.Models;
using LiteReader.Services;
using LiteReader.ViewModels;

namespace LiteReader.Diagnostics;

/// <summary>测量完整的查询和计数，区分首次查找与复用索引的 F3。无需显示器。</summary>
internal static class SearchBench
{
    internal static async Task<int> RunAsync()
    {
        const string line = "2026-12-24 18:00:00 [INFO] completed read job status=ok count=30 abcdef\r\n";
        AppConfigStore.SuppressWrites = true;
        var vm = new MainWindowViewModel(new ThemeService()) { FindMatchCase = false };
        var doc = new DocumentModel();
        var tab = new DocumentTabViewModel(doc);
        vm.SelectedTab = tab;
        foreach (int lines in new[] { 100_000, 400_000 })
        {
            doc.SetText(string.Concat(Enumerable.Repeat(line, lines)), dirty: false);
            foreach (string query in new[] { "INFO", "e", "notthere" })
            {
                foreach (bool repeat in new[] { false, true })
                {
                    var samples = new double[15];
                    for (int i = -3; i < samples.Length; i++)
                    {
                        if (!repeat) vm.FindQuery = string.Empty;
                        tab.AnchorOffset = tab.CaretOffset = doc.CharCount / 2;
                        long start = Stopwatch.GetTimestamp();
                        if (repeat) await vm.DoFindAsync(true);
                        else
                        {
                            vm.FindQuery = query;
                            await vm.PendingFind;
                        }
                        if (i >= 0) samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        if ((vm.FindStatus == "未找到") != (query == "notthere")) return 1;
                    }
                    Array.Sort(samples);
                    Console.WriteLine($"[bench-search] lines={lines} query={query} repeat={repeat} " +
                                      $"p50={samples[7]:F4} ms p90={samples[13]:F4} ms");
                }
            }
        }
        return 0;
    }
}
