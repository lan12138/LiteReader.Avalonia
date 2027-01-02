# LiteReader 项目架构

[项目首页](../README.md) · [构建与自检](BUILDING.md) · [飞牛文件权限](LINUX-FNOS.md#飞牛文件权限与双击打开)

[同一个 .NET 10 工程](../LiteReader.Avalonia.csproj) 提供两个入口。桌面版在本机运行 Avalonia 窗口。飞牛版在浏览器中运行 CodeMirror 6，通过飞牛统一网关连接 NAS 上的 ASP.NET Core 服务。两个入口复用文本处理逻辑，分别维护自己的编辑状态和界面。

```text
桌面    Program.Main → App → MainWindow → DocumentTabViewModel
                                              ├─ EditorSurface     代码与源码
                                              └─ MarkdownSurface   Markdown 排版

飞牛    浏览器 → 飞牛统一网关 → app.sock → Gateway
                                              ├─ Workspace         账号私有文档
                                              └─ FnApi + NasFiles  授权目录与文件

共用    DocumentModel 处理文本编码与保存，LanguageDetect 按扩展名识别语言
```

## 启动与构建边界

- [Program.cs](../Program.cs) 先区分飞牛入口和桌面入口。桌面程序初始化启动诊断，处理无需窗口的检查，然后进入单实例转发或启动 Avalonia。
- [StartupFiles](../Services/StartupFiles.cs) 过滤不存在的路径，展开相对路径并按平台规则去重。[SingleInstance](../Services/SingleInstance.cs) 使用命名互斥体与命名管道。新版使用 v2 通道，避免旧窗口接收需要 Markdown 视图的请求。
- [App.axaml.cs](../App.axaml.cs) 加载配置、创建主题和主窗口，接收后续文件请求。控件采用编译期绑定，视图模型通过 CommunityToolkit.Mvvm 提供属性和命令。
- 构建时指定 `EnableFnOS=true` 才会编译飞牛后台并引入 ASP.NET Core。[飞牛启动脚本](../FnOS/package/cmd/main) 以 `--fnos` 启动服务，无需启动桌面会话。网页依赖在打包阶段生成，安装后不需要 Node.js。

## 桌面文档与编辑

[DocumentModel](../Models/DocumentModel.cs) 持有文本、行索引、原始编码、换行风格和操作历史。[DocumentTabViewModel](../ViewModels/DocumentTabViewModel.cs) 保存每个标签的光标、选区、滚动位置和 Markdown 模式。切换标签后可恢复视图状态。

### 一次编辑如何更新界面

1. [EditorSurface](../Views/EditorSurface.cs) 处理键盘、鼠标、剪贴板和补全。插入、删除和替换最终进入 `DocumentModel.Replace`。
2. 文档记录本次修改的原文与新文，重建受影响区间的行索引，平移后续行的偏移量。跨行着色状态按需向后计算。仍需在内存中生成新的完整字符串，因此超大文件的编辑成本会随长度增加。
3. 文档变更事件刷新标签标题和状态栏。单行修改可以局部更新布局缓存，语言或全文变化会扩大失效范围。
4. [查找逻辑](../ViewModels/MainWindowViewModel.Find.cs) 缓存当前文档的命中索引。文本长度达到 65,536 个 UTF-16 代码单元时，在后台扫描快照。返回时核对文档版本、标签和选区，避免覆盖用户刚刚移动的光标。

### Markdown 与源码如何共用历史

[MarkdownParser](../MdCore/Markdown/MarkdownParser.cs) 借助 Markdig 提取块结构和行内样式。[MarkdownBuffer](../Models/MarkdownBuffer.cs) 维护展示文本与原文的偏移映射，将格式操作和表格编辑转换成范围替换。[MarkdownSurface](../Views/MarkdownSurface.cs) 负责布局与交互，源码视图仍使用 EditorSurface。两种模式修改同一份 DocumentModel，切换时无需复制或重新保存文件。

### 保存点与退出确认

文档用独立的历史节点标识判断是否已保存。撤销后输入新内容，即使撤销栈深度恰好相同，也会显示未保存状态。用于缓存判断的文档版本会随文本变更递增。

[保存和关闭命令](../ViewModels/MainWindowViewModel.Saving.cs) 共享确认流程。批量关闭先确认全部目标，再移除标签。等待用户选择时若文档发生变化，会中止关闭。写盘前保留原编码与 BOM，Markdown 额外记录文件的原始换行格式。桌面保存与飞牛私有文档使用同目录临时文件替换，授权目录的原件另有写回流程。

预览滚动位置保存在各标签的 `MarkdownPreviewOffset` 中。绘制和鼠标命中共用当前可显示的偏移，绘制完成后再把必要的调整写回标签。返回含图文档时，等待本地图片解码完成后再收回越界偏移。切换文档时丢弃旧文档的待处理滚动和图片结果。

[ThemeService](../Services/ThemeService.cs) 将窗口图标作为动态资源提供给所有窗口。Windows 外壳从 EXE 中读取多尺寸 ICO，Linux 和飞牛使用通用 PNG。它们由[同一份轮廓](../Packaging/Icons.cs)生成。

## 差异对比

| 环节 | 桌面 | 飞牛网页 |
| --- | --- | --- |
| 选择文件 | [MainWindow](../Views/MainWindow.axaml.cs) 在打开菜单时按现有标签生成目标列表 | [compare.js](../FnOS/web/compare.js) 按当前标签集合生成菜单 |
| 读取内容 | [DiffWindow](../Views/DiffWindow.axaml.cs) 取得两个文档的不可变文本快照 | 从活动编辑器和后台标签读取 CodeMirror 文档 |
| 计算和绘制 | [LineDiff](../Models/LineDiff.cs) 在后台对齐行，[DiffSurface](../Views/DiffSurface.cs) 只绘制可见区 | CodeMirror MergeView 在浏览器内计算，关闭时销毁 |

桌面端先跳过相同的前后缀，小区间使用最长公共子序列。大区间按有序公共行继续分段，限制矩阵规模和递归深度。网页端也限制扫描量和比较时间。大量重复内容可能导致两端的差异分组不同。两端都只读当前快照，不因比较操作写回源文件。

## 飞牛的文件与权限

[Gateway](../FnOS/Gateway.cs) 通过 Unix Socket 为 `/app/litereader` 提供页面和接口。文件入口支持的扩展名从[应用配置](../FnOS/package/app/ui/config)读取。

| 访问方式 | 处理方式 |
| --- | --- |
| 新建、导入、另存为 | [Workspace](../FnOS/Workspace.cs) 将私有文档按账号分开，检查文件名、大小、编码和内容版本 |
| 授权文件夹 | [FnApi](../FnOS/FnApi.cs) 查询个人授权、管理员共享授权和当前用户的文件权限。[NasFiles](../FnOS/NasFiles.cs) 逐级校验路径，拒绝符号链接、硬链接和特殊文件 |
| 文件管理双击 | 通过文件入口检查扩展名和读取权限。仅有单文件授权时不能顺带浏览同目录，也不能直接写回 |

写回授权原件时，后台重新检查写权限，读取原件并核对内容版本。若磁盘内容已经变化，会拒绝旧版本保存。为保留所有者和访问控制信息，写入使用已打开的文件句柄。发生 I/O 错误时会尝试恢复旧内容。原位写入无法保证断电时的原子性，重要文件应保留备份。

## 修改后优先运行哪些检查

| 修改范围 | 检查入口 |
| --- | --- |
| 编辑、索引、保存和查找 | [EditFuzz](../Diagnostics/EditFuzz.cs)、[编辑自检](../Diagnostics/SelfTest.Editing.cs)、[查找自检](../Diagnostics/SelfTest.Search.cs) |
| Markdown 解析与界面 | [MarkdownChecks](../Diagnostics/MarkdownChecks.cs)、[Markdown 界面自检](../Diagnostics/SelfTest.Markdown.cs) |
| 主题图标和 Windows 资源 | [窗口自检](../Diagnostics/SelfTest.cs)、[EXE 图标检查](BUILDING.md#windows-图标检查) |
| 对比视图与菜单 | [差异自检](../Diagnostics/SelfTest.Diff.cs) 和[两份 SQL 示例](../README.md#对比两份代码) |
| 飞牛包、权限与保存 | [安装包验证](../FnOS/verify.py)、[隔离授权验证](../FnOS/verify_permissions.sh) |

具体运行方式见[构建与自检](BUILDING.md#自检)和[飞牛验证](LINUX-FNOS.md#验证)。
