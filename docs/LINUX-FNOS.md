# Linux 桌面版与飞牛版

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

- **Debian / Ubuntu** 在输出目录执行 `sudo apt install ./litereader_1.1.1_amd64.deb`，通过应用菜单或 `litereader` 启动。
- **免安装桌面版** 解压 `LiteReader-linux-x64-1.1.1.tar.gz`，在解压出的目录中执行 `./LiteReader`。系统库依赖见[打包脚本](../Packaging/linux.py)。
- **飞牛 fnOS 1.2.1202 及以上** 在「应用中心 → 手动安装」选定存储空间，从电脑上传或从 NAS 添加自己构建并核验过的 FPK。安装后在飞牛桌面打开 LiteReader。测试包未签名，请自行核对来源，保留系统签名检查。

以上文件名以 1.1.1 为例，构建其他版本时请替换文件名中的版本号。

## 飞牛文件权限与双击打开

1. 在 LiteReader 的「NAS 目录 → 授权文件夹」选择需要访问的子目录。管理员也可在应用设置中指定共享目录。完成后刷新文件列表。
2. 在飞牛文件管理中右键一个文件，选择「打开方式 → 管理默认打开方式」。将需要的扩展名（如 `.sql`）设为 LiteReader。支持的类型见[文件入口配置](../FnOS/package/app/ui/config)。
3. 双击文件即可打开。只有单文件授权时默认只读。写回原件需要账号和应用都具备写入权限，并从授权目录打开。授权撤销或文件已被外部修改时，可将当前内容另存到私有文档。单文件上限为 8 MiB。
4. 打开至少两个标签后，右键代码或标签，选择「对比差异」和目标文件。对比使用当前内容，包括未保存的修改。

## 验证

以下命令在 Linux 项目目录执行。桌面自检需要图形会话。飞牛测试需要 Python 3.12+，会启动包内程序并使用临时数据。只对自己构建的可信包运行。最后一项使用隔离环境模拟文件授权和权限变化，需要支持用户命名空间。

```bash
run=$(mktemp -d)
dpkg-deb -x dist-linux-x64/litereader_1.1.1_amd64.deb "$run"
app="$run/opt/litereader/LiteReader"
"$app" --md-check README.md
"$app" --fuzz 3000
"$app" --selftest README.md --selftest-out "$run/check"
pkg=dist-linux-x64/LiteReader-fnOS-1.1.1-x86_64.fpk
python3 FnOS/verify.py "$pkg"
bash FnOS/verify_permissions.sh "$pkg"
```
