# Linux 桌面版与飞牛版

[项目首页](../README.md) · [桌面操作](DESKTOP.md) · [安装和打开](#安装和打开) · [授权文件夹](#飞牛文件权限与双击打开) · [排障](#常见问题)

Linux 桌面版需要 X11 或 XWayland，支持 Markdown 所见即所得编辑。飞牛版通过浏览器打开，以源码方式编辑 Markdown。两个版本都能对比已打开的文件。构建目标为 x86-64，安装包自带 .NET 运行时。

## 构建

在 [LiteReader.Avalonia.csproj](../LiteReader.Avalonia.csproj) 所在目录运行以下命令。默认输出目录为 `dist-linux-x64/`。

### 在 Windows 上打包

准备 .NET 10 SDK、PowerShell 7.3+ 和 x86-64 WSL。WSL 中需要 Python 3、GNU tar 和 dpkg-deb。构建飞牛包还需要 Windows 端的 Node.js 和 npm。

```powershell
./Packaging/build.ps1
./FnOS/build.ps1
```

可用 `-Distro` 指定 WSL 发行版，或用 `-OutDir` 指定单独的输出目录。飞牛脚本校验 fnpack，按锁文件安装前端依赖，使用 [应用清单](../FnOS/package/manifest) 中的版本号生成未签名测试包。升级时需提高版本号。

### 在 Linux 上打包桌面版

```bash
work=$(mktemp -d)
dotnet publish LiteReader.Avalonia.csproj -c Release -r linux-x64 --self-contained true \
  -p:EnableFnOS=false -p:PublishAot=false -p:PublishTrimmed=false -p:DebugType=None \
  --artifacts-path "$work/build" -o "$work/publish"
python3 Packaging/linux.py "$work/publish"
```

## 安装和打开

- **Debian / Ubuntu** 在输出目录执行 `sudo apt install ./litereader_1.2.0_amd64.deb`，通过应用菜单或 `litereader` 启动。
- **免安装桌面版** 解压 `LiteReader-linux-x64-1.2.0.tar.gz`，在解压出的目录中执行 `./LiteReader`。系统库依赖见[打包脚本](../Packaging/linux.py)。
- **飞牛 fnOS 1.2.1202 及以上** 在「应用中心 → 手动安装」选定存储空间，从电脑上传或从 NAS 添加自己构建并核验过的 FPK。安装后在飞牛桌面打开 LiteReader。测试包未签名，请自行核对来源，保留系统签名检查。

以上文件名以 1.2.0 为例，构建其他版本时请替换文件名中的版本号。

桌面版在可执行文件旁附有 [MITNC-1.1 许可](../LICENSE) 和第三方声明。安装 DEB 后也可查看 `/usr/share/doc/litereader/copyright`。登录飞牛后可在同一台 NAS 上访问 `/app/litereader/licenses.txt` 查看应用和前端依赖的许可。

## 飞牛文件权限与双击打开

1. 在 LiteReader 的「NAS 目录 → 授权文件夹」选择需要访问的子目录。管理员也可在应用设置中指定共享目录。完成后刷新文件列表。
2. 在飞牛文件管理中右键一个文件，选择「打开方式 → 管理默认打开方式」。将需要的扩展名（如 `.sql`）设为 LiteReader。当前共注册 49 种扩展名，完整清单见[文件入口配置](../FnOS/package/app/ui/config)。恢复默认行为时，在同一位置把对应类型选回「自动」或原应用。
3. 双击文件即可打开。只有单文件授权时默认只读。写回原件需要授权所在目录，且账号和应用都具备写权限。若已打开的标签仍为只读，从 NAS 目录重新点选该文件。首次写回会提示确认原路径。授权撤销或文件已被外部修改时，可将当前内容另存到私有文档。单文件上限为 8 MiB。
4. 打开至少两个标签后，右键代码或标签，选择「对比差异」和目标文件。对比使用当前内容，包括未保存的修改。

## 飞牛文档保存位置

| 打开方式 | 修改保存在哪里 |
| --- | --- |
| 在「我的文档」中新建或从电脑导入 | 当前飞牛账号的私有文档。导入会复制一份，电脑上的原文件不受影响 |
| 从「NAS 目录」选择可写的普通文件 | 首次确认路径后写回 NAS 原件，保留文件所有者和权限。重要文件请保留备份 |
| 双击仅有单文件授权的文件 | 以只读方式打开，可下载、对比或另存为私有副本 |
| 点击「另存为」或按 `Ctrl+Shift+S` | 将当前内容作为 UTF-8 副本保存到“我的文档” |

`Ctrl+O` 从电脑导入，`Ctrl+F` 查找和替换，`Ctrl+S` 保存。保存含混合换行的文件时会提示统一换行。GBK 无法表示新增字符时，可确认转存 UTF-8 或取消。下载已编辑的内容前会提示先保存。

## 常见问题

| 现象 | 处理方式 |
| --- | --- |
| 应用入口不可见 | 确认应用正在运行，当前账号有启动权限。该包的桌面入口默认面向管理员。登录飞牛后也可从同一站点的 `/app/litereader` 打开 |
| 点授权后没有弹出目录选择器 | 在同一浏览器登录飞牛。若浏览器拦截弹窗，点击「打开授权页面」，授权完成后刷新列表 |
| 授权后看不到文件 | 核对当前账号的读取权限和所选子目录。只支持本地存储卷中的普通文件，隐藏路径、系统目录、链接和设备文件会被过滤或拒绝 |
| 提示原件已改变、权限已撤销或无法写入 | 保留当前标签，先另存为私有副本。重新打开原件后可用「对比差异」确认需要保留的内容 |
| 双击没有使用 LiteReader | 核对扩展名是否已注册，检查当前账号的默认打开方式。默认关联和目录授权各自生效 |

## 验证

以下命令在 Linux 项目目录执行。桌面自检需要图形会话。飞牛测试需要 Python 3.12+，会启动包内程序并使用临时数据。只对自己构建的可信包运行。最后一项使用隔离环境模拟文件授权和权限变化，需要支持用户命名空间。

```bash
run=$(mktemp -d)
dpkg-deb -x dist-linux-x64/litereader_1.2.0_amd64.deb "$run"
app="$run/opt/litereader/LiteReader"
"$app" --md-check README.md
"$app" --fuzz 3000
"$app" --selftest README.md --selftest-out "$run/check"
pkg=dist-linux-x64/LiteReader-fnOS-1.2.0-x86_64.fpk
python3 FnOS/verify.py "$pkg"
bash FnOS/verify_permissions.sh "$pkg"
```
