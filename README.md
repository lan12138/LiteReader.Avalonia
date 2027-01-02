# LiteReader

LiteReader 是一款轻量的代码和 Markdown 编辑器。可以在 Windows、Linux 桌面上打开本机文件，也可以在飞牛 fnOS 的浏览器窗口里编辑 NAS 文件。两端都支持多标签、查找和双列差异对比。

[下载桌面版](https://github.com/lan12138/LiteReader.Avalonia/releases/latest) · [桌面使用指南](docs/DESKTOP.md) · [Linux 与飞牛](docs/LINUX-FNOS.md) · [构建与自检](docs/BUILDING.md) · [项目架构](docs/ARCHITECTURE.md)

**1.2.1** 修复了通过 Markdown 链接打开文件后，关闭新标签可能导致的闪退。Windows 文件列表使用多尺寸图标，窗口图标跟随[五套主题](docs/DESKTOP.md#主题与设置)切换。

## 选择版本

在 [GitHub Releases](https://github.com/lan12138/LiteReader.Avalonia/releases) 的 **Assets** 中，Windows 选择 `LiteReader-win-x64-*.zip`，Linux 选择 `.deb` 或 `.tar.gz`。下载同一版本的 `SHA256SUMS` 核对文件。飞牛测试包需要按[打包指南](docs/LINUX-FNOS.md#构建)自行构建。

| 使用环境 | 安装或启动方式 | 适合的场景 |
| --- | --- | --- |
| Windows x64 | 解压完整的 Native AOT 发布目录，运行 `LiteReader.exe` | 阅读代码、跳转定义、编辑 Markdown |
| Debian / Ubuntu x64 | 安装 `.deb`，在应用菜单中打开 LiteReader | 需要桌面菜单和命令行入口 |
| 其他兼容的 Linux x64 桌面 | 解压 `.tar.gz`，在解压目录执行 `./LiteReader` | 在有 X11 或 XWayland 的环境中直接运行 |
| 飞牛 fnOS 1.2.1202 及以上，x86-64 | 在应用中心手动安装 `.fpk`，从飞牛桌面打开 | 编辑私有文档、浏览授权目录、双击打开 NAS 文件 |

本页介绍 `main` 分支的功能。已有安装包的内容取决于构建时的代码。Markdown 所见即所得编辑适用于桌面版，飞牛版提供带语法高亮的源码编辑。macOS 尚未完成实机验证。

## 快速开始

在有图形界面的电脑上安装 .NET 10 SDK，执行以下命令。首次构建需要下载依赖。

```sh
git clone https://github.com/lan12138/LiteReader.Avalonia.git
cd LiteReader.Avalonia
dotnet run -c Release -- docs/examples/before.sql docs/examples/after.sql
```

如果已经有桌面版，按 `Ctrl+O` 打开 [before.sql](docs/examples/before.sql) 和 [after.sql](docs/examples/after.sql) 即可。两个示例都只用虚构数据，查看差异无需连接数据库。

### 对比两份代码

1. 右键 `before.sql` 标签或代码正文，选择 **对比差异 → after.sql**。只有一个文件时，这个菜单项自动隐藏。
2. 左列显示右键选中的文件，右列显示对比目标。新版增加了 `WHERE state = 'paid'`，排除了 30 元退款，华东合计由 150 元变为 120 元。
3. 按 `F7` 或 `Shift+F7` 在修改处之间跳转。可点 **交换左右** 调换方向，按 `Esc` 回到编辑器。

![LiteReader 双列显示两份订单查询，右列只统计已付款订单](docs/screenshots/sql-diff.png)

对比视图只读。它会保留开始对比时的两份文本快照，包含未保存的修改。退出对比后可继续编辑。

### 编辑 Markdown

用桌面版打开本页的 [README.md](README.md)，直接点击标题、列表、代码块或表格单元格即可编辑。按 `Ctrl+E` 查看源码，再按一次返回排版视图。两个视图共用选区和撤销历史，按 `Ctrl+S` 保存到原文件。

![Markdown 编辑器中的文档大纲、任务列表、表格与代码块](docs/screenshots/markdown.png)

### 浏览代码

按 `Ctrl+Shift+O` 打开文件夹。双击标识符高亮同词，按 `F12` 在当前文件内寻找定义。`Ctrl+F` 打开查找条，`F3` 和 `Shift+F3` 循环查找。桌面端提供五套主题，支持 SQL 块级配对、括号补全和按原编码保存。

[查看桌面截图、快捷键、支持的扩展名和保存规则](docs/DESKTOP.md)

### 在飞牛上打开文件

在 **NAS 目录 → 授权文件夹** 中选择需要访问的子目录。要让 `.sql` 双击后直接打开 LiteReader，可在飞牛文件管理里右键 SQL 文件，选择 **打开方式 → 管理默认打开方式**，再为 `.sql` 指定 LiteReader。

仅有单文件授权时按只读方式打开。写回原件还需相应目录授权和写权限。用 **另存为** 可以在“我的文档”保存 UTF-8 副本。飞牛版的单文件上限为 8 MiB。

[查看飞牛安装、文件权限与排障步骤](docs/LINUX-FNOS.md)

## 使用限制

- 桌面版将完整文件读入内存。超大日志可以使用后台查找，编辑时仍可能出现延迟。
- 跳转定义只在当前文件中查找。双列对比用于查看差异，修改请回到原标签完成。
- 飞牛版依赖系统账号和目录权限。若原文件已被其他程序修改，请先把当前内容另存为副本，再与原件对比。

## 参与开发

桌面端基于 .NET 10、Avalonia 和 Markdig。飞牛版使用 ASP.NET Core 与 CodeMirror 6，通过飞牛统一网关访问。两个入口共用文本编码和文件处理逻辑。

- [构建与自检](docs/BUILDING.md) 包含 Windows Native AOT、Linux 打包、Markdown 检查、随机编辑测试和桌面界面自检。
- [项目架构](docs/ARCHITECTURE.md) 介绍启动流程、文档模型、查找与对比算法以及飞牛文件权限边界。
- [反馈问题](https://github.com/lan12138/LiteReader.Avalonia/issues) 时，请附上系统、版本或提交号、复现步骤、预期和实际结果。涉及文件时请使用去除个人信息的最小样本。

## 许可

LiteReader 的原创代码和文档采用 [MIT + No Capture License 1.1（MITNC-1.1）](LICENSE)，标识为 `LicenseRef-MITNC-1.1`。这是一份源码可用许可。符合条款的用户可以使用、修改、分发和销售本软件。第 2 条对特定主体和用途设有限制，涉及 AI 训练、数据挖掘或再分发时请先阅读完整条款。

分发软件副本或实质性部分时，请保留版权声明、完整许可、许可标识及相关署名。依赖库和字体沿用[各自的许可](THIRD-PARTY-NOTICES.txt)。发布包中也附有这些声明。

作者 · lanjue12138　创建于 2026-09-18　文档更新于 2027-01-02
