# 构建与自检

[项目首页](../README.md) · [项目架构](ARCHITECTURE.md) · [Linux 与飞牛打包](LINUX-FNOS.md#构建)

以下命令从包含 [LiteReader.Avalonia.csproj](../LiteReader.Avalonia.csproj) 的目录执行。桌面开发需要能构建 `net10.0` 的 .NET SDK 和图形会话。普通桌面编译不需要 Node.js 或飞牛开发环境。

## 本地运行

```sh
dotnet build LiteReader.Avalonia.csproj -c Release
dotnet run -c Release --no-build -- README.md
```

也可以传入多份现有文件。下面的命令会打开两个 SQL 标签，右键第一个标签并选择「对比差异」即可复现[首页示例](../README.md#对比两份代码)。

```sh
dotnet run -c Release --no-build -- docs/examples/before.sql docs/examples/after.sql
```

程序会把相对路径解析为绝对路径后再转发给已有实例。路径有空格时请加引号。使用诊断参数会跳过单实例转发。

## 自检

先完成一次 Release 构建。无窗口检查可以在终端运行。

```sh
dotnet run -c Release --no-build -- --md-check README.md
dotnet run -c Release --no-build -- --fuzz 3000
dotnet run -c Release --no-build -- --diag
```

| 参数 | 检查内容 | 查看结果 |
| --- | --- | --- |
| `--md-check [文件]` | Markdown 解析、编辑、撤销、源码位置映射和编码往返。额外传入的文件用作只读样本 | 程序目录中的 `mdcore-check.txt`，首行应为 PASS。请选择有写权限的构建目录 |
| `--fuzz 3000` | 将 3000 步随机编辑的行索引和着色状态与全文重建结果比较，再校验 400 步撤销及重做 | 终端输出与退出码 |
| `--diag` | 系统信息、渲染模式和依赖库检查 | 日志目录的 `diag.txt` |
| `--bench-edit` / `--bench-search` | 分别测量编辑内核和大文本查找，后者区分首次索引与重复导航 | 在相同设备、构建和负载条件下比较终端输出 |

在有图形会话的机器上运行桌面自检。两条命令分别覆盖以代码和 Markdown 作为初始文档的情况。Linux 需要 X11 或 XWayland。

```sh
dotnet run -c Release --no-build -- --selftest Models/LanguageMode.cs --selftest-out obj/check-code
dotnet run -c Release --no-build -- --selftest README.md --software-render --selftest-out obj/check-md
```

自检会打开测试窗口，检查主题、查找、关闭确认、Markdown 模式切换、差异对比等交互，并将截图写到指定目录。成功时退出码为 0。自检不会注册系统文件关联。截图和日志可能含本机路径，反馈问题前请先检查内容。

## 校验发布包

从 [Releases](https://github.com/lan12138/LiteReader.Avalonia/releases) 下载桌面安装包和同一版本的 `SHA256SUMS`，放在同一个目录。下面以 1.2.1 为例。

Windows 用户可在 PowerShell 执行以下命令，将输出的 SHA-256 与清单中同名文件的值核对。大小写不影响比较。

```powershell
Get-FileHash -Algorithm SHA256 .\LiteReader-win-x64-1.2.1.zip
```

Linux 用户可只校验已下载的文件。命令应至少显示一个匹配文件并返回成功。

```sh
sha256sum --ignore-missing -c SHA256SUMS
```

## Windows x64 原生发布

安装包含 x64 C++ 工具链的 Visual Studio 或 Build Tools 和 Windows SDK。使用能找到 `cl.exe`、`link.exe` 及 SDK 库的 **x64 开发者 PowerShell**，在干净的输出目录执行以下命令。

```powershell
dotnet publish .\LiteReader.Avalonia.csproj -c Release -r win-x64 `
  -p:PublishAot=true -p:IlcUseEnvironmentalTools=true `
  --artifacts-path .\obj\aot-build -o .\dist-win-x64
```

保留四个运行文件及同目录的许可声明，按以下结构压缩发布目录。

```text
dist-win-x64/
├── LiteReader.exe
├── av_libglesv2.dll
├── libHarfBuzzSharp.dll
├── libSkiaSharp.dll
├── LICENSE
├── THIRD-PARTY-NOTICES.txt
└── notices/
    ├── dotnet.txt
    └── skiasharp.txt
```

`.pdb` 可单独留作调试。运行时使用发布目录中的程序，编译中间目录可能缺少原生库。Native AOT 要求启用裁剪，请勿为它设置 `PublishTrimmed=false`。若链接阶段提示缺少 `advapi32.lib`，检查 Windows SDK 的 x64 库和开发者终端中的 `LIB`。

### Windows 图标检查

项目已附打包所需的图标。修改 [LR 轮廓或主题配色](../Packaging/Icons.cs) 后，在项目目录用 .NET 10 或更高版本执行第一条命令，再重新发布。第二条命令在 Windows PowerShell 7 中检查[最终 EXE 的图标](../Packaging/verify-icons.ps1)，无需注册应用。

```powershell
dotnet run --file Packaging/Icons.cs -- Assets
./Packaging/verify-icons.ps1 -Exe ./dist-win-x64/LiteReader.exe
```

检查覆盖 16 至 256 像素的 17 个独立尺寸，以及透明边距、字母的可见度和不透明度。桌面界面自检还会逐个切换主题，核对主窗口和对比窗口的图标。

## Linux x64 与飞牛

在 Windows 上可用 PowerShell 7.3+ 和 WSL 交叉发布。桌面版使用 `Packaging/build.ps1`，飞牛包使用 `FnOS/build.ps1`。二者采用独立的自包含发布目录，飞牛包额外包含网关、网页和离线依赖。工具要求、在 Linux 上直接构建的命令以及 FPK 隔离测试见 [Linux 与飞牛指南](LINUX-FNOS.md)。

## 随包许可

发布时保留 [MITNC-1.1 全文](../LICENSE)、[第三方声明](../THIRD-PARTY-NOTICES.txt) 和 `notices/`。构建时会从还原的运行时和图形库中复制补充声明。升级依赖时，请同步核对第三方声明和字体许可。飞牛版还会从前端依赖生成网页许可清单。

## 启动排障

| 现象 | 排查方法 |
| --- | --- |
| 启动后窗口未出现 | 运行 `--diag`，检查 `diag.txt`、`startup.log` 和发生异常时的 `fatal.log`。日志优先写到当前用户本地应用数据目录下的 `LiteReader/logs`，失败时尝试临时目录 |
| 远程桌面或旧显卡显示异常 | 用 `--software-render` 单独启动，或将 `LITEREADER_RENDERING` 设为 `software`。需要比较 GPU 模式时可用 `--gpu-render` |
| 打开 Markdown 后没有源码切换按钮 | 确认使用当前代码构建的桌面程序，检查扩展名和系统关联的可执行文件路径。旧版窗口和新版使用不同的转发通道 |
| Linux 看不到中文或图形界面 | 确认当前会话有可用的 DISPLAY，并安装 Fontconfig、中文字体和所需的 X11 库。依赖清单见 [linux.py](../Packaging/linux.py) |

## 验证范围

2026-12-31 对合并后的代码进行了下列验证。测试环境与正式部署分开。

| 构建 | 已检查的范围 |
| --- | --- |
| Windows x64 托管版和 Native AOT | Markdown 内核、随机编辑、撤销重做、代码样本和 Markdown 样本的桌面自检。原生发布时 MicroCom.Runtime 仍有 IL3053 分析警告 |
| Linux x64，WSLg | 比对 `.deb` 与 `.tar.gz` 中的应用文件，分别从两个包运行内核和桌面自检。完整桌面环境的菜单与默认应用关联还需单独验证 |
| 飞牛 FPK | 在隔离环境中运行包内程序，验证启动、重启、编码、账号隔离、授权变更、只读文件和过期保存请求。此前 1.1.1 已在 fnOS 1.2.1202 实机验证，本次合并未在设备上重新安装 |
