// LiteReader · Avalonia 跨平台版 —— 启动守卫（环境探测 / 渲染降级 / 启动日志 / 致命错误可见化）
// 作者：hujie  创建：2026-12-24
//
// 为什么需要这个文件（2026-12-24 新增）：
//   背景：发布形态是 WinExe + Native AOT —— 没有控制台，启动阶段抛出的异常默认**彻底静默**
//   （进程退出、桌面什么也没有、也不弹窗），在 Windows Server 虚拟机 / 远程桌面上尤其难查。
//   本文件只做四件事，每一件都是「把静默失败变成可定位的失败」：
//
//   1) 启动全程落盘：Main 里的 try/catch + AppDomain.UnhandledException + 未观察任务异常
//      → 写入 %LOCALAPPDATA%\LiteReader\logs\startup.log；交互式会话再弹 MessageBox
//      （异常类型、消息、栈、当前渲染模式、系统环境、日志路径）。诊断模式（任何 '-' 开头的参数）
//      不弹窗，免得挂 CI 时卡住。
//
//   2) Windows Server / 虚拟机 / 远程桌面自动降级为「软件渲染 + RedirectionSurface」：
//      这类环境的显卡往往没有 GPU 直通（或只有基础显示适配器 / RDP 虚拟显示），
//      ANGLE(D3D11) 与 WinUIComposition 很容易初始化失败或黑屏。软件渲染（Skia CPU 光栅）
//      对这个文本编辑器完全够用，稳定性优先。
//      可用环境变量 LITEREADER_RENDERING = software | gpu 或命令行 --software-render / --gpu-render 覆盖。
//
//   3) 原生依赖检查：Native AOT 产物是 4 个文件（exe + 3 个原生 dll），必须同目录。
//      缺文件时提前给出明确提示，而不是等 SkiaSharp 在加载时抛 DllNotFoundException 静默退出。
//      托管构建（目录里有 LiteReader.dll）不做这项检查。
//
//   4) `--diag`：不开窗口，只把系统环境、渲染决策、原生库存在性/可加载性探针写进 diag.txt。
//      远程排障时让对方跑一次、把文件发回来即可。
//
// ⚠️ 所有入口都不能抛异常：日志 / 弹窗失败都必须吞掉，否则会把真正的启动错误盖住。

using System.Runtime.InteropServices;
using System.Text;
using Avalonia;

namespace LiteReader.Diagnostics;

internal static class StartupGuard
{
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    private const int SmRemoteSession = 0x1000;

    private const uint MbIconError = 0x00000010;
    private const uint MbIconInformation = 0x00000040;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopmost = 0x00040000;

    /// <summary>虚拟机识别关键字（BIOS 的 SystemManufacturer + SystemProductName，小写匹配）。</summary>
    private static readonly string[] VmMarkers =
    [
        "vmware", "virtualbox", "innotek", "qemu", "xen", "bochs", "parallels",
        "kvm", "virtual machine", "hyper-v", "openstack", "alibaba cloud",
        "tencent cloud", "hvm domu",
    ];

    private static readonly object Gate = new();
    private static bool _begun;
    private static bool _interactive = true;
    private static bool _allowDialogs;
    private static bool _dialogShown;

    public static string LogDirectory { get; private set; } = string.Empty;
    public static string LogPath => string.IsNullOrEmpty(LogDirectory) ? "startup.log" : Path.Combine(LogDirectory, "startup.log");
    public static string DiagPath => string.IsNullOrEmpty(LogDirectory) ? "diag.txt" : Path.Combine(LogDirectory, "diag.txt");
    public static string TracePath => string.IsNullOrEmpty(LogDirectory) ? "startup.trace" : Path.Combine(LogDirectory, "startup.trace");
    public static string FatalPath => string.IsNullOrEmpty(LogDirectory) ? "fatal.log" : Path.Combine(LogDirectory, "fatal.log");

    public static bool IsWindowsServer { get; private set; }
    public static bool IsVirtualMachine { get; private set; }
    public static bool IsRemoteSession { get; private set; }
    public static bool UseSoftwareRendering { get; private set; }
    public static string RenderReason { get; private set; } = "尚未判定";

    // ---------------- 生命周期入口 ----------------

    /// <summary>
    /// 最早期跟踪：写 startup.trace（纯字符串拼接 + File.AppendAllText，不碰 DateTime / 区域设置 /
    /// 复杂格式化 —— 这些本身可能就是崩溃点）。用于定位「Main 进来了但没走到日志」的极早期失败
    /// （Windows Server 2016 / 14393 实测出现 0xc0000409 ucrtbase abort 时用得上）。
    /// </summary>
    public static void Mark(string message)
    {
        try
        {
            if (string.IsNullOrEmpty(LogDirectory)) LogDirectory = ResolveLogDirectory();
            Directory.CreateDirectory(LogDirectory);
            File.AppendAllText(TracePath, message + "\n");
        }
        catch { /* 跟踪本身绝不能抛 */ }
    }

    /// <summary>每次进程启动的第一件事：重置跟踪与日志文件。</summary>
    public static void BeginSession()
    {
        try
        {
            LogDirectory = ResolveLogDirectory();
            Directory.CreateDirectory(LogDirectory);
            File.WriteAllText(TracePath, string.Empty);
            File.WriteAllText(LogPath, string.Empty);
            File.WriteAllText(FatalPath, string.Empty);
        }
        catch { }
    }

    /// <summary>在 Main 最开始调用一次：重置日志、探测环境、决定渲染模式、挂未处理异常钩子。</summary>
    public static void Begin(string[] args)
    {
        if (_begun) return;
        _begun = true;

        Mark("B1 begin");
        if (string.IsNullOrEmpty(LogDirectory)) LogDirectory = ResolveLogDirectory();

        _interactive = SafeUserInteractive();
        Mark("B2 interactive=" + _interactive);
        _allowDialogs = _interactive && !args.Any(a => a.StartsWith('-'));
        Mark("B3 allowDialogs=" + _allowDialogs);

        ProbeHost();
        Mark("B4 host server=" + IsWindowsServer + " vm=" + IsVirtualMachine + " rdp=" + IsRemoteSession);

        DecideRendering(args);
        Mark("B5 render software=" + UseSoftwareRendering + " reason=" + RenderReason);

        InstallHandlers();
        Mark("B6 handlers installed");

        Mark("B6b before DateTime");
        string header = "===== LiteReader 启动 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " =====";
        Mark("B6c DateTime ok");
        Write(header);
        Mark("B7 header written");
        Write($"参数: {(args.Length == 0 ? "(无)" : string.Join(" ", args))}");
        Write($"进程: {(Environment.ProcessPath ?? "?")} ({RuntimeInformation.ProcessArchitecture})");
        Write($"系统: {RuntimeInformation.OSDescription} | 版本={Environment.OSVersion.Version} | 交互式={_interactive}");
        if (OperatingSystem.IsWindows())
            Write($"环境: WindowsServer={IsWindowsServer} 虚拟机={IsVirtualMachine} 远程桌面={IsRemoteSession}");
        Write($"渲染: {RenderPlan} | 原因: {RenderReason}");
        Write($"日志目录: {LogDirectory}");
        Mark("B8 begin done");
    }

    /// <summary>写一行启动日志（带时间戳）。任何失败都静默忽略，绝不向外抛。</summary>
    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                if (string.IsNullOrEmpty(LogDirectory)) LogDirectory = ResolveLogDirectory();
                Directory.CreateDirectory(LogDirectory);
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch
            {
                // 日志只是排障辅助，不能影响主流程
            }
        }
    }

    /// <summary>致命错误：落盘 + （交互式且非诊断模式下）弹窗说明。弹窗只会出现一次，避免连环弹。</summary>
    public static void Fatal(string context, Exception exception)
    {
        Mark("F fatal " + context);
        // 最小依赖的落盘：这里绝不能依赖 DateTime / 区域设置 / 字符串格式化（它们可能就是崩溃原因）
        try
        {
            string dir = !string.IsNullOrEmpty(LogDirectory) ? LogDirectory : ResolveLogDirectory();
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "fatal.log"), context + "\n" + exception + "\n\n");
        }
        catch { }
        Write($"[FATAL] {context}: {exception}");
        if (!OperatingSystem.IsWindows())
        {
            try { Console.Error.WriteLine($"{context}：{exception.Message}（详见 {LogPath}）"); }
            catch { /* 控制台已关闭 */ }
        }
        ShowFatalBox("LiteReader 启动失败", BuildFatalText(context, exception));
    }

    // ---------------- 渲染策略 ----------------

    private static string RenderPlan => OperatingSystem.IsWindows()
        ? UseSoftwareRendering ? "Software + RedirectionSurface" : "AngleEgl(可回退 Software)"
        : OperatingSystem.IsLinux() ? UseSoftwareRendering ? "X11 Software" : "X11 GLX(可回退 Software)"
        : "平台默认";

    /// <summary>Win32 平台选项：软件渲染 / GPU 两条固定组合（见文件头第 2 条）。</summary>
    public static Win32PlatformOptions Win32Options()
    {
        if (UseSoftwareRendering)
        {
            return new Win32PlatformOptions
            {
                RenderingMode = new[] { Win32RenderingMode.Software },
                CompositionMode = new[] { Win32CompositionMode.RedirectionSurface },
            };
        }

        return new Win32PlatformOptions
        {
            RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
            CompositionMode = new[]
            {
                Win32CompositionMode.WinUIComposition,
                Win32CompositionMode.DirectComposition,
                Win32CompositionMode.RedirectionSurface,
            },
        };
    }

    // ---------------- 原生依赖检查 ----------------

    /// <summary>
    /// 检查 Native AOT 产物同目录的 3 个原生库是否齐全；缺了就给明确提示并返回 false。
    /// 托管构建 / dotnet run（目录里有 LiteReader.dll）直接放行。
    /// </summary>
    public static bool EnsureNativeDependencies()
    {
        List<string> missing = FindMissingNativeDlls();
        if (missing.Count == 0)
        {
            Write("原生依赖: 齐全");
            return true;
        }

        Write("原生依赖: 缺失 " + string.Join(", ", missing));
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("缺少原生库，请完整解压发布包：" + string.Join(", ", missing));
            return false;
        }
        ShowFatalBox("缺少运行库文件",
            "缺少以下原生库文件：" + string.Join("、", missing) + "\n\n" +
            "请确认 LiteReader.exe 与 libSkiaSharp.dll、libHarfBuzzSharp.dll、av_libglesv2.dll " +
            "四个文件放在同一个目录（Native AOT 发布产物，缺一不可）。\n\n" +
            "当前目录：" + AppContext.BaseDirectory);
        return false;
    }

    internal static List<string> FindMissingNativeDlls()
    {
        var missing = new List<string>();
        string dir = AppContext.BaseDirectory;

        // 托管 / 框架依赖构建：目录里有 LiteReader.dll（原生库按 deps.json 从 runtimes 目录解析），
        // 这里的同目录检查不适用。
        if (File.Exists(Path.Combine(dir, "LiteReader.dll"))) return missing;

        foreach (string name in NativeLibraries())
            if (!File.Exists(Path.Combine(dir, name))) missing.Add(name);

        return missing;
    }

    private static string[] NativeLibraries()
    {
        if (OperatingSystem.IsLinux()) return ["libSkiaSharp.so", "libHarfBuzzSharp.so"];
        if (OperatingSystem.IsMacOS()) return ["libSkiaSharp.dylib", "libHarfBuzzSharp.dylib"];
        return UseSoftwareRendering
            ? ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]
            : ["libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll"];
    }

    // ---------------- --diag 诊断报告 ----------------

    public static bool DiagRequested(string[] args)
        => args.Any(a => string.Equals(a, "--diag", StringComparison.OrdinalIgnoreCase));

    /// <summary>不开窗口，只输出诊断报告（文件 + 控制台 + 交互式提示框），返回进程退出码。</summary>
    public static int RunDiag(string[] args)
    {
        var sb = new StringBuilder();
        sb.AppendLine("LiteReader 诊断报告 - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("系统: " + RuntimeInformation.OSDescription + " / " + Environment.OSVersion.Version);
        sb.AppendLine("架构: " + RuntimeInformation.ProcessArchitecture + " / OS " + RuntimeInformation.OSArchitecture);
        sb.AppendLine("交互式会话: " + _interactive);
        sb.AppendLine("进程路径: " + (Environment.ProcessPath ?? "?"));
        sb.AppendLine("工作目录: " + AppContext.BaseDirectory);
        if (OperatingSystem.IsWindows())
        {
            sb.AppendLine("Windows Server: " + IsWindowsServer + " / 虚拟机: " + IsVirtualMachine + " / 远程桌面: " + IsRemoteSession);
            sb.AppendLine("ProductName: " + (ReadRegistryString(CurrentVersionKey, "ProductName") ?? "(读不到)"));
            sb.AppendLine("SMBIOS 长度: " + ReadSmbiosInfo().Length + " / 识别为虚拟机: " + IsVirtualMachine);
        }
        if (OperatingSystem.IsLinux())
            sb.AppendLine("X11 DISPLAY: " + (Environment.GetEnvironmentVariable("DISPLAY") ?? "未设置"));
        sb.AppendLine($"渲染决策: {RenderPlan} —— {RenderReason}");
        sb.AppendLine();
        sb.AppendLine("同目录文件与可加载性探测:");

        string dir = AppContext.BaseDirectory;
        foreach (string name in NativeLibraries())
        {
            string path = Path.Combine(dir, name);
            bool exists = File.Exists(path);
            string probe = "-";
            if (exists)
            {
                try
                {
                    bool ok = NativeLibrary.TryLoad(path, out nint handle);
                    probe = ok ? "可加载" : "加载失败";
                    if (handle != 0) NativeLibrary.Free(handle);
                }
                catch (Exception ex)
                {
                    probe = "加载异常: " + ex.GetType().Name + ": " + ex.Message;
                }
            }
            sb.AppendLine($"  {name,-22} 存在={exists} 探测={probe}");
        }
        string executable = OperatingSystem.IsWindows() ? "LiteReader.exe" : "LiteReader";
        sb.AppendLine($"  {executable,-22} 存在={File.Exists(Path.Combine(dir, executable))}");
        sb.AppendLine($"  LiteReader.dll         存在={File.Exists(Path.Combine(dir, "LiteReader.dll"))}（托管版需要，AOT 版没有）");

        string text = sb.ToString();
        Write("---- diag ----" + Environment.NewLine + text);
        try
        {
            Directory.CreateDirectory(LogDirectory);
            File.WriteAllText(DiagPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch { /* 写不了就靠控制台/提示框 */ }

        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine(text);
        }
        catch { /* WinExe 没有控制台时忽略 */ }

        if (_interactive && OperatingSystem.IsWindows())
        {
            try
            {
                MessageBoxW(0,
                    "诊断报告已写入：\n" + DiagPath + "\n\n" + text,
                    "LiteReader 诊断完成",
                    MbIconInformation | MbSetForeground | MbTopmost);
            }
            catch { }
        }

        return 0;
    }

    // ---------------- 环境探测 ----------------

    private static void ProbeHost()
    {
        Mark("B4a probe-enter");
        if (!OperatingSystem.IsWindows()) return;

        Mark("B4b before GetSystemMetrics");
        IsRemoteSession = SafeGetSystemMetrics(SmRemoteSession) != 0;
        Mark("B4c after GetSystemMetrics rdp=" + IsRemoteSession);

        // ★ 2026-12-24：这里原用 Microsoft.Win32.Registry（托管封装）→ 换直接 P/Invoke
        //   advapi32!RegGetValueW（Server 2016 实测托管 Registry 层会触发 ucrtbase abort）。
        string productName = ReadRegistryString(CurrentVersionKey, "ProductName") ?? string.Empty;
        Mark("B4d productName=" + productName);

        // ★★ 2026-12-24：不要在这里用 StringComparison.OrdinalIgnoreCase / ToLowerInvariant！
        //   Server 2016 实测：进程在 B4d 之后、B4e 之前以 ucrtbase!abort (0xC0000409 子码 7) 中止，
        //   中间只剩 Contains(..., OrdinalIgnoreCase)（NativeAOT 下会走全球化/大小写折叠层）。
        //   启动探测阶段一律改用纯 ASCII 手写比较（不初始化全球化），见 ContainsAsciiIgnoreCase。
        IsWindowsServer = ContainsAsciiIgnoreCase(productName, "server");
        Mark("B4e server=" + IsWindowsServer);

        // BIOS 注册表项（HARDWARE\DESCRIPTION\System\BIOS）同样不再读：改从 SMBIOS 固件表拿厂商标识
        // （kernel32!GetSystemFirmwareTable），避开任何注册表/全球化层依赖。
        string bios = ReadSmbiosInfo();
        Mark("B4f smbiosLen=" + bios.Length);
        foreach (string marker in VmMarkers)
        {
            if (!ContainsAsciiIgnoreCase(bios, marker)) continue;
            IsVirtualMachine = true;
            break;
        }
        Mark("B4g probe-done server=" + IsWindowsServer + " vm=" + IsVirtualMachine + " rdp=" + IsRemoteSession);
    }

    /// <summary>
    /// 启动期专用的大小写不敏感查找：只折叠 ASCII A-Z（不碰 CultureInfo / NLS / ICU）。
    /// <paramref name="lowerNeedle"/> 必须是已小写的字面量（本文件里的调用点都满足）。
    /// </summary>
    private static bool ContainsAsciiIgnoreCase(string text, string lowerNeedle)
    {
        int n = lowerNeedle.Length;
        if (n == 0) return true;
        int limit = text.Length - n;
        for (int i = 0; i <= limit; i++)
        {
            int j = 0;
            for (; j < n; j++)
            {
                char c = text[i + j];
                if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                if (c != lowerNeedle[j]) break;
            }
            if (j == n) return true;
        }
        return false;
    }

    /// <summary>仅 ASCII 的转小写（不碰 CultureInfo / 全球化层）。</summary>
    private static string ToAsciiLower(string s)
    {
        char[]? copy = null;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < 'A' || c > 'Z') continue;
            copy ??= s.ToCharArray();
            copy[i] = (char)(c + 32);
        }
        return copy is null ? s : new string(copy);
    }

    /// <summary>
    /// 读 SMBIOS 原始表（GetSystemFirmwareTable('RSMB')），把可打印 ASCII 拼成字符串，
    /// 用于识别 VMware / VirtualBox / Hyper-V / QEMU 等虚拟机厂商字符串。
    /// 失败/无权限返回空串（不影响主流程；Windows Server 本身已强制软件渲染）。
    /// </summary>
    private static string ReadSmbiosInfo()
    {
        try
        {
            const uint rsmb = 0x52534D42; // 'RSMB' little-endian
            uint size = GetSystemFirmwareTable(rsmb, 0, null, 0);
            if (size == 0 || size > 1024 * 1024) return string.Empty;
            byte[] buffer = new byte[size];
            uint got = GetSystemFirmwareTable(rsmb, 0, buffer, size);
            if (got == 0 || got > size) return string.Empty;
            char[] chars = new char[got];
            for (int i = 0; i < got; i++)
            {
                byte b = buffer[i];
                chars[i] = b >= 32 && b < 127 ? (char)b : ' ';
            }
            return new string(chars);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void DecideRendering(string[] args)
    {
        string env = string.Empty;
        try
        {
            string raw = Environment.GetEnvironmentVariable("LITEREADER_RENDERING") ?? string.Empty;
            env = ToAsciiLower(raw.Trim());
        }
        catch { /* 读环境变量失败按未设置处理 */ }

        bool forceSoft = args.Any(a => ToAsciiLower(a) == "--software-render");
        bool forceGpu = args.Any(a => ToAsciiLower(a) == "--gpu-render");

        if (forceSoft || env is "software" or "soft" or "sw" or "cpu" or "1")
        {
            UseSoftwareRendering = true;
            RenderReason = "显式指定软件渲染（--software-render 或 LITEREADER_RENDERING）";
            return;
        }
        if (forceGpu || env is "gpu" or "hardware" or "angle" or "0")
        {
            UseSoftwareRendering = false;
            RenderReason = "显式指定 GPU 渲染（--gpu-render 或 LITEREADER_RENDERING）";
            return;
        }
        if (!OperatingSystem.IsWindows())
        {
            UseSoftwareRendering = false;
            RenderReason = "非 Windows 平台，保持平台默认";
            return;
        }

        // ★ 关键判断：Server / 虚拟机 / 远程桌面 → 软件渲染 + RedirectionSurface。
        //   这些环境的显示适配器通常没有 GPU 直通，ANGLE(D3D11) 与 WinUIComposition 容易初始化失败或黑屏；
        //   对本编辑器而言 Skia CPU 光栅完全够用，稳定性优先。
        if (IsWindowsServer)
        {
            UseSoftwareRendering = true;
            RenderReason = "Windows Server：优先兼容（自动切换软件渲染）";
            return;
        }
        if (IsVirtualMachine)
        {
            UseSoftwareRendering = true;
            RenderReason = "虚拟机：通常没有 GPU 直通（自动切换软件渲染）";
            return;
        }
        if (IsRemoteSession)
        {
            UseSoftwareRendering = true;
            RenderReason = "远程桌面会话（自动切换软件渲染）";
            return;
        }

        UseSoftwareRendering = false;
        RenderReason = "物理桌面：ANGLE 优先，失败自动回退 Software";
    }

    private static void InstallHandlers()
    {
        try
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex) Fatal("未处理的异常", ex);
                else Write("[FATAL] 未处理的异常: " + e.ExceptionObject);
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                Write("[WARN] 未观察到的任务异常: " + e.Exception);
                e.SetObserved();
            };
        }
        catch { /* 极端情况下事件订阅失败也不能拦住启动 */ }
    }

    // ---------------- 弹窗与文案 ----------------

    private static string BuildFatalText(string context, Exception exception)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"LiteReader 启动失败：{context}");
        sb.AppendLine();
        sb.AppendLine($"异常：{exception.GetType().FullName}");
        sb.AppendLine($"消息：{exception.Message}");
        string stack = exception.StackTrace ?? string.Empty;
        if (stack.Length > 900) stack = stack.Substring(0, 900) + "…";
        if (stack.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine(stack);
        }
        sb.AppendLine();
        sb.AppendLine($"渲染模式：{RenderPlan} —— {RenderReason}");
        sb.AppendLine($"系统：{RuntimeInformation.OSDescription} / Server={IsWindowsServer} VM={IsVirtualMachine} RDP={IsRemoteSession}");
        sb.AppendLine($"详细日志：{LogPath}");
        return sb.ToString();
    }

    private static void ShowFatalBox(string caption, string text)
    {
        if (!_allowDialogs || !OperatingSystem.IsWindows()) return;
        lock (Gate)
        {
            if (_dialogShown) return;
            _dialogShown = true;
        }
        try
        {
            MessageBoxW(0, text, caption, MbIconError | MbSetForeground | MbTopmost);
        }
        catch
        {
            // 连弹窗都失败时就只能靠 startup.log 了
        }
    }

    // ---------------- 平台小工具（全部吞异常） ----------------

    private static string ResolveLogDirectory()
    {
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local)) return Path.Combine(local, "LiteReader", "logs");
        }
        catch { }

        try
        {
            string temp = Path.GetTempPath();
            if (!string.IsNullOrWhiteSpace(temp)) return Path.Combine(temp, "LiteReader-logs");
        }
        catch { }

        return AppContext.BaseDirectory;
    }

    private static bool SafeUserInteractive()
    {
        try { return Environment.UserInteractive; }
        catch { return false; }
    }

    private static string? ReadRegistryString(string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            char[] buffer = new char[512];
            uint bytes = (uint)(buffer.Length * 2);
            int rc = RegGetValueW(HkeyLocalMachine, subKey, valueName,
                RrfRtRegSz | RrfZeroOnFailure, out _, buffer, ref bytes);
            if (rc != 0 || bytes < 2) return null;
            int len = (int)(bytes / 2);
            while (len > 0 && buffer[len - 1] == '\0') len--;
            return len == 0 ? null : new string(buffer, 0, len);
        }
        catch
        {
            return null;
        }
    }

    private static int SafeGetSystemMetrics(int index)
    {
        try { return GetSystemMetrics(index); }
        catch { return 0; }
    }

    // HKEY_LOCAL_MACHINE = (HKEY)(LONG)0x80000002（64 位下是符号扩展的 0xFFFFFFFF80000002）
    private static readonly nint HkeyLocalMachine = unchecked((nint)(int)0x80000002);

    private const uint RrfRtRegSz = 0x00000002;
    private const uint RrfZeroOnFailure = 0x20000000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId, [Out] byte[]? pFirmwareTableBuffer, uint bufferSize);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(
        nint hkey, string lpSubKey, string? lpValue, uint dwFlags,
        out uint pdwType, [Out] char[]? pvData, ref uint pcbData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hwnd, string text, string caption, uint type);
}
