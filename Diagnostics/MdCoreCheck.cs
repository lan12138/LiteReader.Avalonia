// LiteReader · Avalonia 跨平台版 —— MD 核心接入自检
// 作者：hujie  创建：2026-12-29  修改：2026-12-29
//
// 修订说明（2026-12-29 · 搬入 MD 的 Markdown/ + Models/ 纯逻辑核心）：
//   提供 --md-check 无窗口自检，验证 MarkdownParser / SourceMap / SyntaxHighlighter
//   在 Native AOT 产物中可正常调用（这些类型是后续 Markdown 阅读视图的底座）。
//   主题色仍采用 LiteReader 的 ThemeService / ThemeDictionaries，
//   不启用 MD 的 ThemeDefinition / ThemeJson，也不加载任何 MD 主题文件。

using System;
using System.IO;
using System.Linq;
using MD.Markdown;
using MD.Models;
using LiteReader.Models;
using SyntaxHighlighter = MD.Markdown.SyntaxHighlighter;

namespace LiteReader.Diagnostics;

public static class MdCoreCheck
{
    public static bool Requested(string[] args) =>
        args.Any(a => string.Equals(a, "--md-check", StringComparison.OrdinalIgnoreCase));

    /// <summary>可选：--md-check "&lt;文件路径&gt;" 时额外解析真实文件并输出块数诊断。</summary>
    public static string? FileArg(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--md-check", StringComparison.OrdinalIgnoreCase)
                && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return args[i + 1];
        }
        return null;
    }

    public static int Run(string? filePath = null)
    {
        const string sample = """
            # 标题一

            这是一段带 **粗体** 与 `行内代码` 的正文。

            ## 标题二

            - 列表项 A
            - 列表项 B

            > 引用内容

            ```csharp
            int x = 42; // 注释
            ```

            | 列一 | 列二 |
            | --- | --- |
            | a | b |
            """;

        var failures = new System.Collections.Generic.List<string>();
        MdDocument doc;
        try
        {
            doc = new MarkdownParser().Parse(sample, "mdcore-check.md");
        }
        catch (Exception ex)
        {
            failures.Add("MarkdownParser 抛出异常: " + ex);
            WriteReport(failures, 0, 0, 0, 0);
            return 1;
        }

        int lineStarts = SourceMap.BuildLineStarts(sample).Length;
        int spans = SyntaxHighlighter.Highlight("int x = 42; // 注释", "csharp").Count;
        string firstBlockSource = doc.Blocks.Count > 0 ? SourceMap.GetBlockSource(sample, doc.Blocks[0]) : "";
        int tables = doc.Blocks.Count(b => b is TableBlock);
        int codeBlocks = doc.Blocks.Count(b => b is CodeBlock);

        if (doc.Blocks.Count < 6) failures.Add($"块数偏少: {doc.Blocks.Count}");
        if (doc.Outline.Count != 2) failures.Add($"大纲数应为 2，实际 {doc.Outline.Count}");
        if (tables != 1) failures.Add($"表格块应为 1，实际 {tables}");
        if (codeBlocks != 1) failures.Add($"代码块应为 1，实际 {codeBlocks}");
        if (lineStarts < 18) failures.Add($"源码行数偏少: {lineStarts}");
        if (spans < 2) failures.Add($"语法着色分段偏少: {spans}");
        if (string.IsNullOrWhiteSpace(firstBlockSource)) failures.Add("SourceMap 首块取源失败");

        try { MarkdownChecks.Run(failures); }
        catch (Exception ex) { failures.Add("编辑回归测试异常 " + ex); }

        string? fileReport = null;
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            try
            {
                var tab = new ViewModels.DocumentTabViewModel(new DocumentModel());
                tab.Load(filePath);
                var buffer = new MarkdownBuffer(tab.Document.Text, filePath);
                string text = buffer.Text;
                MdDocument real = buffer.Parsed;
                if (!tab.MarkdownPreview) failures.Add("未自动启用 Markdown 编辑");
                if (buffer.Warning is { } warning) failures.Add(warning);
                fileReport = $"preview={tab.MarkdownPreview} encoding={tab.Document.EncodingName} blocks={real.Blocks.Count} headings={real.Outline.Count} code={real.Blocks.OfType<CodeBlock>().Count()} fields={buffer.Fields.Count}";
                string diag = $"FILE: {filePath} chars={text.Length} blocks={real.Blocks.Count} outline={real.Outline.Count}";
                Console.WriteLine(diag);
                for (int i = 0; i < Math.Min(real.Blocks.Count, 8); i++)
                    Console.WriteLine($"  block[{i}] {real.Blocks[i].GetType().Name} line={real.Blocks[i].SourceLine}");
            }
            catch (Exception ex)
            {
                failures.Add("FILE 解析失败: " + ex);
            }
        }

        WriteReport(failures, doc.Blocks.Count, doc.Outline.Count, lineStarts, spans, fileReport);
        return failures.Count == 0 ? 0 : 1;
    }

    private static void WriteReport(
        System.Collections.Generic.List<string> failures,
        int blocks, int outline, int lineStarts, int spans, string? fileReport = null)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "mdcore-check.txt");
        var lines = new System.Collections.Generic.List<string>
        {
            $"MD 核心接入自检: {(failures.Count == 0 ? "PASS" : "FAIL")}",
            $"blocks={blocks} outline={outline} lineStarts={lineStarts} syntaxSpans={spans}",
            "theme=LiteReader (MD 主题未启用)"
        };
        if (fileReport != null) lines.Add(fileReport);
        lines.AddRange(failures.Select(f => "FAIL: " + f));
        File.WriteAllLines(path, lines);
        StartupGuard.Write("md-check " + lines[0] + " -> " + path);
    }
}
