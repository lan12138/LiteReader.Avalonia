// LiteReader · Avalonia 跨平台版 —— 入口
// 作者：hujie  创建：2026-09-18  修改：2026-12-29
//
// 修订说明（2026-12-29 · 搬入 MD 核心）：
//   新增 --md-check 无窗口自检分支（Diagnostics/MdCoreCheck），验证 MD 解析核心在 AOT 下可用；
//   主题色仍采用 LiteReader 的 ThemeService / ThemeDictionaries。
//
// 修订说明（2026-12-24 · Windows Server 兼容与启动失败可见化）：
//   1) 新增 Diagnostics/StartupGuard：
//      · Main 全程 try/catch + 未处理异常钩子 → 启动异常落盘 startup.log，交互式会话弹窗说明
//        （WinExe 没有控制台，原来任何启动期异常都是「什么都不发生、也不报错」）。
//      · 检测到 Windows Server / 虚拟机 / 远程桌面时自动改用软件渲染 + RedirectionSurface，
//        避免 ANGLE(D3D11) / WinUIComposition 在无 GPU 直通的环境里初始化失败或黑屏；
//        可用 --software-render / --gpu-render 或环境变量 LITEREADER_RENDERING 覆盖。
//      · 启动前检查 Native AOT 的 3 个原生库是否与 exe 同目录，缺文件时明确提示。
//      · 新增 --diag：不开窗口，把系统环境 / 渲染决策 / 原生库探针写进 diag.txt，便于远程排障。
//   2) 单实例 + 文件转发的逻辑未变，只是挪进了 Run()，好让 Main 的外层 try/catch 覆盖到它。
//
// 修订说明（2026-09-18）：
//   1) 新增 --fuzz 模式 —— 不需要窗口，在 Avalonia 起来之前就跑完退出，
//      这样挂到 CI 上做「编辑内核差分对拍」不会因为无显示环境而失败（headless 也能跑）。
//   2) 新增单实例转发：已在运行时不另开进程，把命令行文件发过去后自己退出。
//      **这一段必须放在 Avalonia 之前** —— 它要在「建窗口」这件事发生之前就决定
//      「这次到底要不要建窗口」，放进 App 里已经晚了（窗口已经建出来了）。

using System;
using Avalonia;
using LiteReader.Diagnostics;
using LiteReader.Services;

namespace LiteReader;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
#if FNOS
        // 统一网关通过 Unix Socket 连接，无需桌面会话或 X11。
        if (args is ["--fnos"]) return FnOS.Gateway.RunAsync().GetAwaiter().GetResult();
#endif
        // 最先初始化启动守卫：环境探测 / 渲染决策 / 日志 / 未处理异常钩子。
        // ★ Begin 也必须在 try 里 —— 它自己抛异常同样会变成无窗口、无报错的静默退出。
        StartupGuard.BeginSession();
        StartupGuard.Mark("M1 main enter");
        try
        {
            StartupGuard.Begin(args);
            return Run(args);
        }
        catch (Exception ex)
        {
            // WinExe 没有控制台：不接住的话就是「双击没反应、也不报错」
            StartupGuard.Fatal("启动失败", ex);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        // 纯逻辑自检：不创建窗口、不需要显示环境
        if (EditFuzz.Requested(args)) return EditFuzz.Run(args);
        if (EditFuzz.BenchRequested(args)) return EditFuzz.RunBench();
        if (args.Contains("--bench-search")) return SearchBench.RunAsync().GetAwaiter().GetResult();
        if (MdCoreCheck.Requested(args)) return MdCoreCheck.Run(MdCoreCheck.FileArg(args));

        // 诊断模式（--diag）：不开窗口，只输出环境与依赖报告
        if (StartupGuard.DiagRequested(args)) return StartupGuard.RunDiag(args);

        // Native AOT 产物缺原生库时给出明确提示（托管构建自动放行）
        if (!StartupGuard.EnsureNativeDependencies()) return 2;

        // ---- 单实例 + 文件转发（机制见 Services/SingleInstance.cs）----
        // 诊断模式跳过：见 Services/StartupFiles.cs 的说明。
        if (!StartupFiles.IsDiagnostic(args) && !SingleInstance.IsFirstInstance())
        {
            // 已有实例：把文件递过去（空列表 = 只把它的窗口叫到前面来），然后自己退出。
            if (SingleInstance.TrySend(StartupFiles.ExistingFiles(args))) return 0;

            // 递不过去 —— 名字还挂着但对端已经不响应（进程被杀、管道名字残留）。
            // 这时**继续按新实例启动**，而不是静默退出：双击图标却什么都没发生，
            // 比多开一个窗口糟糕得多。代价是这种情况不再有单实例保护，可以接受。
            // （对照 LiteReader.cpp：FindWindow 轮询拿不到窗口时也是继续往下建自己的窗口。）
        }

        StartupGuard.Write("开始初始化 Avalonia 界面…");
        int code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        StartupGuard.Write($"Avalonia 生命周期结束，退出码 {code}");
        return code;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()      // Windows / Linux(X11,Wayland) / macOS 自动选择后端
            .WithInterFont();         // 自带一套西文字体，避免各平台默认字体差异

        // Windows 专属平台选项：按环境决定软件渲染 / GPU 渲染（见 Diagnostics/StartupGuard.cs）
        if (OperatingSystem.IsWindows())
            builder = builder.With(StartupGuard.Win32Options());
        else if (OperatingSystem.IsLinux() && StartupGuard.UseSoftwareRendering)
            builder = builder.With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] });

        return builder.LogToTrace();
    }
}
